namespace RedisResp
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;

    /// <summary>
    /// Reads client requests incrementally from a byte stream, with Redis's framing (an array of bulk strings or an
    /// inline command), limits, and protocol errors. For hosts that frame requests without a listener, such as proxies.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The reader keeps a request it has started. Each bulk string is allocated once, at its declared length, when its
    /// length line arrives; the bytes of its payload are copied into it as they arrive, and the part still to come is
    /// exposed as <see cref="PendingBulk"/>, so the caller can receive it from the socket straight into the argument
    /// and report it with <see cref="AdvanceBulk"/>.
    /// </para>
    /// <para>
    /// Every call consumes all the bytes the reader keeps (copied into an argument, or a complete header line); only a
    /// partly received line is left for the caller to pass again with the bytes that follow.
    /// </para>
    /// <para>
    /// <see cref="TryParse(ReadOnlySpan{byte}, out int, out RespProtocolErrorEnum, Span{Range}, out int)"/> is the
    /// non-copying alternative for proxies, gateways, and inspectors: it copies nothing and allocates nothing, consumes
    /// nothing until a request is complete, and returns the request's original bytes and the location of each argument
    /// in them. It keeps its own state, separate from <see cref="TryRead"/>'s; use one or the other on a stream.
    /// </para>
    /// <para>This type is not thread-safe: use one per connection.</para>
    /// </remarks>
    public sealed class RespRequestReader
    {

        #region Public-Members

        /// <summary>
        /// Gets whether a request is partly read.
        /// </summary>
        public bool InRequest
        {
            get { return _Parser.InMessage; }
        }

        /// <summary>
        /// Gets the wire size in bytes of the request the last <see cref="TryRead"/> or <c>TryParse</c> completed,
        /// including the bytes taken by earlier calls and through <see cref="AdvanceBulk"/>.
        /// </summary>
        public long RequestBytes
        {
            get { return _RequestBytes; }
        }

        /// <summary>
        /// Gets whether the request the last <see cref="TryRead"/> or <c>TryParse</c> completed was an inline command.
        /// </summary>
        public bool IsInline
        {
            get { return _IsInline; }
        }

        /// <summary>
        /// Gets whether a bulk string's payload is partly received: <see cref="PendingBulk"/> is where the rest goes.
        /// </summary>
        public bool HasPendingBulk
        {
            get { return _Parser.HasPendingBulk; }
        }

        /// <summary>
        /// Gets the part of the current bulk string's payload not yet received, or empty. Write received bytes into its
        /// start and report them with <see cref="AdvanceBulk"/>.
        /// </summary>
        public Memory<byte> PendingBulk
        {
            get { return _Parser.PendingBulk; }
        }

        /// <summary>
        /// Gets whether <see cref="PendingBulk"/> is part of the argument's final array, which is handed out as is when
        /// the request completes. Always true while <see cref="HasPendingBulk"/> is true.
        /// </summary>
        public bool PendingBulkIsOwned
        {
            get { return _Parser.HasPendingBulk; }
        }

        /// <summary>
        /// Gets, after <c>TryParse</c> returned <see cref="RespParseStatusEnum.Incomplete"/>, how many more bytes the
        /// request needs at least, when a bulk header has been read and its payload is not all there: a proxy can size
        /// its next read with it. 0 when not known (more bytes are still needed).
        /// </summary>
        public long BytesNeeded
        {
            get { return _BytesNeeded; }
        }

        /// <summary>
        /// Gets whether the request the last <c>TryParse</c> completed has an inline argument written with quotes or
        /// escapes, whose bytes differ from its range: read it with <see cref="TryGetUnescaped"/>.
        /// </summary>
        public bool HasUnescapedArguments
        {
            get { return _HasUnescaped; }
        }

        /// <summary>
        /// Gets Redis's error text of the last <see cref="RespParseStatusEnum.Error"/>, for example
        /// <c>Protocol error: invalid bulk length</c>; null when there was none, and for
        /// <see cref="RespProtocolErrorEnum.SecurityWarning"/>.
        /// </summary>
        public string ErrorMessage
        {
            get { return _ErrorMessage; }
        }

        #endregion


        #region Private-Members

        private readonly RespFrameParser _Parser;
        private readonly RespRequest _Request = new RespRequest();
        private long _RequestBytes = 0;
        private bool _IsInline = false;
        private string _ErrorMessage = null;

        private const int RetainedScratchBytes = 65536;

        private RespFrameParser _ViewParser = null;
        private readonly RespRequest _ViewRequest = new RespRequest();
        private readonly RespListenerSettings _Settings;
        private readonly Guid _ClientGuid;
        private int _ViewWindow = 0;
        private int _ParsedCount = -1;
        private bool _HasUnescaped = false;
        private long _BytesNeeded = 0;
        private byte[] _SequenceScratch = null;
        private int _SequenceCopied = 0;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new reader.
        /// </summary>
        /// <param name="settings">The limits, cross-protocol check, and bulk terminator validation to apply. Its
        /// <see cref="RespListenerSettings.Framing"/> is ignored: the reader always frames as Redis does.</param>
        /// <param name="clientGuid">The GUID passed to <see cref="RespListenerSettings.AuthenticationRequired"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public RespRequestReader(RespListenerSettings settings, Guid clientGuid = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Settings = settings;
            _ClientGuid = clientGuid;
            _Parser = new RespFrameParser(settings, RespFramingEnum.Redis, settings.ValidateBulkTerminator, clientGuid, true);
            _Parser.Target = _Request;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Reads from the start of <paramref name="buffer"/> until one request is complete or the buffer is used up.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="arguments">The request's arguments, command first, when the result is
        /// <see cref="RespParseStatusEnum.Complete"/>: empty for a request Redis ignores (<c>*0</c>, <c>*-1</c>, a blank
        /// inline line). Null otherwise.</param>
        /// <param name="consumed">The bytes of <paramref name="buffer"/> the reader took, whatever the result.</param>
        /// <param name="error">The protocol error when the result is <see cref="RespParseStatusEnum.Error"/>;
        /// otherwise <see cref="RespProtocolErrorEnum.None"/>.</param>
        /// <returns>The status. After an error, call <see cref="Reset"/> before using the reader again.</returns>
        public RespParseStatusEnum TryRead(ReadOnlySpan<byte> buffer, out List<byte[]> arguments, out int consumed, out RespProtocolErrorEnum error)
        {
            arguments = null;
            error = RespProtocolErrorEnum.None;
            _ErrorMessage = null;

            RespParseStatusEnum status = _Parser.TryRead(buffer, out consumed);
            if (status == RespParseStatusEnum.Error)
            {
                error = _Parser.ErrorKind;
                _ErrorMessage = RespWire.ErrorText(error, _Parser.ErrorByte);
                return status;
            }

            if (status == RespParseStatusEnum.Incomplete)
            {
                // Redis's 64 KiB line limit: the bytes the caller keeps are one partly received line.
                if (_Parser.TryGetLineLimitError(buffer.Length - consumed, out RespProtocolErrorEnum tooBig))
                {
                    error = tooBig;
                    _ErrorMessage = RespWire.ErrorText(error, 0);
                    return RespParseStatusEnum.Error;
                }

                return status;
            }

            _RequestBytes = _Parser.ResultSize;
            _IsInline = _Parser.ResultIsInline;
            ReadOnlySpan<byte> window = buffer.Slice(_Parser.ResultWindowOffset);
            int count = _Request.ArgumentCount;
            arguments = new List<byte[]>(count);
            for (int i = 0; i < count; i++)
            {
                if (_Request.IsOwned(i))
                {
                    arguments.Add(_Request.PeekOwned(i));
                }
                else
                {
                    ReadOnlySpan<byte> bytes = _Request.Resolve(i, window);
                    byte[] copy = bytes.Length == 0 ? Array.Empty<byte>() : GC.AllocateUninitializedArray<byte>(bytes.Length);
                    bytes.CopyTo(copy);
                    arguments.Add(copy);
                }
            }

            _Request.Reset();
            return status;
        }

        /// <summary>
        /// Parses one request from the start of caller-owned bytes without copying or allocating: on
        /// <see cref="RespParseStatusEnum.Complete"/>, <c>buffer[..consumed]</c> is the request's original bytes, ready to
        /// forward unchanged, and each range locates one argument in it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Framing, limits, and errors are the listener's (<see cref="RespFramingEnum.Redis"/>): inline commands, the
        /// bulk and argument count limits and the unauthenticated limits of the settings, the 64 KiB line limit, and the
        /// <c>POST</c> and <c>Host:</c> guard. The line limit is checked on each call that returns
        /// <see cref="RespParseStatusEnum.Incomplete"/>, against the bytes passed, as the listener checks it after each
        /// read.
        /// </para>
        /// <para>
        /// On <see cref="RespParseStatusEnum.Incomplete"/> nothing is consumed: call again with the same bytes followed
        /// by more. The reader resumes where it stopped, so a request is never scanned twice; <see cref="BytesNeeded"/>
        /// tells how many more bytes a bulk string needs. To start over with other bytes, call <see cref="Reset"/>.
        /// </para>
        /// <para>
        /// A request Redis ignores (<c>*0</c>, <c>*-1</c>, a blank inline line) completes with no arguments: skip its
        /// bytes. An inline argument written with quotes or escapes has a range covering it as written; its bytes are
        /// read with <see cref="TryGetUnescaped"/> (see <see cref="HasUnescapedArguments"/>). Every other range is the
        /// argument's exact bytes.
        /// </para>
        /// </remarks>
        /// <param name="buffer">Received bytes not yet consumed, starting at a request.</param>
        /// <param name="consumed">The request's length when the result is <see cref="RespParseStatusEnum.Complete"/>;
        /// otherwise 0.</param>
        /// <param name="error">The protocol error when the result is <see cref="RespParseStatusEnum.Error"/>; otherwise
        /// <see cref="RespProtocolErrorEnum.None"/>.</param>
        /// <param name="argumentRanges">Where the argument ranges are written, command first.</param>
        /// <param name="argumentCount">The number of arguments when the result is <see cref="RespParseStatusEnum.Complete"/>,
        /// or the number of ranges needed when it is <see cref="RespParseStatusEnum.NeedMoreRanges"/>; otherwise 0.</param>
        /// <returns>The status. After <see cref="RespParseStatusEnum.Error"/>, call <see cref="Reset"/> before using the
        /// reader again.</returns>
        /// <exception cref="ArgumentException">Thrown when a request is in progress and the buffer is shorter than the
        /// one passed before (the bytes were not passed again).</exception>
        public RespParseStatusEnum TryParse(ReadOnlySpan<byte> buffer, out int consumed, out RespProtocolErrorEnum error, Span<Range> argumentRanges, out int argumentCount)
        {
            ReleaseSequenceScratch();
            return ParseView(buffer, true, out consumed, out error, argumentRanges, out argumentCount);
        }

        /// <summary>
        /// Parses one request from the start of a byte sequence, for <c>System.IO.Pipelines</c> hosts, with the same
        /// results as <see cref="TryParse(ReadOnlySpan{byte}, out int, out RespProtocolErrorEnum, Span{Range}, out int)"/>:
        /// on <see cref="RespParseStatusEnum.Complete"/>, <c>buffer.Slice(0, consumed)</c> is the request's original
        /// bytes and each range locates one argument in it (use <c>buffer.Slice(range.Start.Value, length)</c>).
        /// </summary>
        /// <remarks>
        /// A request inside the first segment is parsed in place. A request that crosses segments is parsed from a copy
        /// of its bytes in a buffer the reader keeps and reuses (rented from <see cref="ArrayPool{T}.Shared"/>), grown
        /// geometrically, so no allocation is made once it is large enough; the ranges still refer to
        /// <paramref name="buffer"/>.
        /// </remarks>
        /// <param name="buffer">Received bytes not yet consumed, starting at a request.</param>
        /// <param name="consumed">The request's length when the result is <see cref="RespParseStatusEnum.Complete"/>;
        /// otherwise 0.</param>
        /// <param name="error">The protocol error when the result is <see cref="RespParseStatusEnum.Error"/>; otherwise
        /// <see cref="RespProtocolErrorEnum.None"/>.</param>
        /// <param name="argumentRanges">Where the argument ranges are written, command first.</param>
        /// <param name="argumentCount">The number of arguments when the result is <see cref="RespParseStatusEnum.Complete"/>,
        /// or the number of ranges needed when it is <see cref="RespParseStatusEnum.NeedMoreRanges"/>; otherwise 0.</param>
        /// <returns>The status. After <see cref="RespParseStatusEnum.Error"/>, call <see cref="Reset"/> before using the
        /// reader again.</returns>
        /// <exception cref="ArgumentException">Thrown when a request is in progress and the buffer is shorter than the
        /// one passed before (the bytes were not passed again).</exception>
        public RespParseStatusEnum TryParse(ReadOnlySequence<byte> buffer, out int consumed, out RespProtocolErrorEnum error, Span<Range> argumentRanges, out int argumentCount)
        {
            if (buffer.IsSingleSegment)
            {
                ReleaseSequenceScratch();
                return ParseView(buffer.FirstSpan, true, out consumed, out error, argumentRanges, out argumentCount);
            }

            long total = buffer.Length;
            ReadOnlySpan<byte> first = buffer.FirstSpan;
            RespParseStatusEnum status;

            if (_SequenceCopied == 0 && first.Length >= _ViewWindow && first.Length > 0)
            {
                // Most requests fit in the first segment: parse them in place.
                bool firstIsAll = first.Length == total;
                status = ParseView(first, firstIsAll, out consumed, out error, argumentRanges, out argumentCount);
                if (status != RespParseStatusEnum.Incomplete || firstIsAll) return status;
            }

            if (total < _SequenceCopied) throw new ArgumentException("The bytes of the request in progress must be passed again, followed by more.", nameof(buffer));

            int have = _SequenceCopied;
            while (true)
            {
                // Copy more of the sequence, at least doubling, and enough for a pending bulk string when known.
                long want = Math.Max(4096, Math.Max((long)have * 2, (long)first.Length * 2));
                want = Math.Max(want, (long)_ViewWindow + Math.Max(1, _BytesNeeded));
                if (want > total) want = total;
                if (want > Array.MaxLength) want = Array.MaxLength;
                if (want <= have)
                {
                    // Nothing more can be copied: the request does not fit in one span.
                    _SequenceCopied = have;
                    consumed = 0;
                    error = RespProtocolErrorEnum.None;
                    argumentCount = 0;
                    return RespParseStatusEnum.Incomplete;
                }

                EnsureSequenceScratch((int)want, have);
                buffer.Slice(have, want - have).CopyTo(new Span<byte>(_SequenceScratch, have, (int)want - have));
                have = (int)want;
                _SequenceCopied = have;

                bool all = have == total;
                status = ParseView(new ReadOnlySpan<byte>(_SequenceScratch, 0, have), all, out consumed, out error, argumentRanges, out argumentCount);
                if (status != RespParseStatusEnum.Incomplete)
                {
                    ReleaseSequenceScratch();
                    return status;
                }

                if (all) return status;
            }
        }

        /// <summary>
        /// Gets the bytes of an inline argument written with quotes or escapes, in the request the last <c>TryParse</c>
        /// completed. Its range covers the argument as written; these are its bytes, as Redis unescapes them.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <param name="value">The unescaped bytes, valid until the next call to the reader; empty when the call fails.</param>
        /// <returns>True when the argument was unescaped; false when its range is its exact bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the last <c>TryParse</c> did not complete a request.</exception>
        public bool TryGetUnescaped(int index, out ReadOnlySpan<byte> value)
        {
            value = ReadOnlySpan<byte>.Empty;
            if (_ParsedCount < 0) throw new InvalidOperationException("The last TryParse did not complete a request.");
            if (index < 0 || index >= _ParsedCount) throw new ArgumentOutOfRangeException(nameof(index));
            if (!_ViewRequest.IsScratch(index)) return false;
            value = _ViewRequest.ScratchSpan(index);
            return true;
        }

        /// <summary>
        /// Reports bytes written into the start of <see cref="PendingBulk"/>.
        /// </summary>
        /// <param name="count">The bytes written.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when count is negative or more than <see cref="PendingBulk"/> holds.</exception>
        public void AdvanceBulk(int count)
        {
            _Parser.AdvanceBulk(count);
        }

        /// <summary>
        /// Drops a partly read request and any error, so the reader can be used again.
        /// </summary>
        public void Reset()
        {
            _Parser.Reset();
            _Request.Reset();
            _ErrorMessage = null;
            _ViewParser?.Reset();
            _ViewRequest.Reset();
            _ViewWindow = 0;
            _ParsedCount = -1;
            _HasUnescaped = false;
            _BytesNeeded = 0;
            ReleaseSequenceScratch();
        }

        #endregion


        #region Private-Methods

        private RespParseStatusEnum ParseView(ReadOnlySpan<byte> buffer, bool checkLineLimit, out int consumed, out RespProtocolErrorEnum error, Span<Range> argumentRanges, out int argumentCount)
        {
            consumed = 0;
            error = RespProtocolErrorEnum.None;
            argumentCount = 0;
            _ErrorMessage = null;
            _ParsedCount = -1;
            _HasUnescaped = false;
            _BytesNeeded = 0;

            if (_ViewParser == null)
            {
                _ViewParser = new RespFrameParser(_Settings, RespFramingEnum.Redis, _Settings.ValidateBulkTerminator, _ClientGuid, false, true);
                _ViewParser.Target = _ViewRequest;
            }

            RespFrameParser parser = _ViewParser;
            if (parser.InMessage && buffer.Length < _ViewWindow)
                throw new ArgumentException("The bytes of the request in progress must be passed again, followed by more.", nameof(buffer));

            RespParseStatusEnum status = parser.TryRead(buffer, out int taken);
            if (status == RespParseStatusEnum.Error)
            {
                _ViewWindow = 0;
                error = parser.ErrorKind;
                _ErrorMessage = RespWire.ErrorText(error, parser.ErrorByte);
                return status;
            }

            if (status == RespParseStatusEnum.Incomplete)
            {
                _ViewWindow = buffer.Length;
                if (checkLineLimit && parser.TryGetLineLimitError(buffer.Length, out RespProtocolErrorEnum tooBig))
                {
                    _ViewWindow = 0;
                    error = tooBig;
                    _ErrorMessage = RespWire.ErrorText(error, 0);
                    return RespParseStatusEnum.Error;
                }

                _BytesNeeded = parser.BytesNeeded(buffer.Length);
                return status;
            }

            _ViewWindow = 0;
            int count = _ViewRequest.ArgumentCount;
            if (count > argumentRanges.Length)
            {
                // Parsed again from its start on the next call, with a larger span.
                _ViewRequest.Reset();
                argumentCount = count;
                return RespParseStatusEnum.NeedMoreRanges;
            }

            bool unescaped = false;
            for (int i = 0; i < count; i++)
            {
                argumentRanges[i] = _ViewRequest.WindowRange(i);
                if (_ViewRequest.IsScratch(i)) unescaped = true;
            }

            _RequestBytes = parser.ResultSize;
            _IsInline = parser.ResultIsInline;
            _HasUnescaped = unescaped;
            _ParsedCount = count;
            argumentCount = count;
            consumed = taken;
            return status;
        }

        private void EnsureSequenceScratch(int size, int keep)
        {
            if (_SequenceScratch != null && _SequenceScratch.Length >= size) return;
            byte[] grown = ArrayPool<byte>.Shared.Rent(size);
            if (_SequenceScratch != null)
            {
                if (keep > 0) Buffer.BlockCopy(_SequenceScratch, 0, grown, 0, keep);
                ArrayPool<byte>.Shared.Return(_SequenceScratch);
            }

            _SequenceScratch = grown;
        }

        private void ReleaseSequenceScratch()
        {
            // A small copy buffer is kept for the next request; a large one goes back to the pool.
            _SequenceCopied = 0;
            if (_SequenceScratch == null || _SequenceScratch.Length <= RetainedScratchBytes) return;
            ArrayPool<byte>.Shared.Return(_SequenceScratch);
            _SequenceScratch = null;
        }

        #endregion

    }
}
