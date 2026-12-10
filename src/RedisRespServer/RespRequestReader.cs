namespace RedisResp
{
    using System;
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
        /// Gets the wire size in bytes of the request the last <see cref="TryRead"/> completed, including the bytes
        /// taken by earlier calls and through <see cref="AdvanceBulk"/>.
        /// </summary>
        public long RequestBytes
        {
            get { return _RequestBytes; }
        }

        /// <summary>
        /// Gets whether the request the last <see cref="TryRead"/> completed was an inline command.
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
        }

        #endregion

    }
}
