namespace RedisResp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// The incremental RESP parser behind <see cref="RespListener"/> and <see cref="RespRequestReader"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The parser reads a window: the bytes of the receive buffer not yet consumed, starting at the message being
    /// parsed. It keeps its state between calls, so a message is never parsed again from its start, and it consumes
    /// the window only when a message is complete, except that a bulk string of <see cref="RespListenerSettings.OwnedBulkThreshold"/>
    /// bytes or more is received into its own array (allocated at its declared length) and its bytes, with everything
    /// before them, are consumed as they arrive. Shorter arguments of a request stay in the window and are handed out
    /// as slices (<see cref="RespRequest"/>).
    /// </para>
    /// <para>
    /// In copy-out mode (<see cref="RespRequestReader.TryRead"/>) every argument gets its own array and the parser
    /// consumes everything except a partly received line before returning, so the caller only keeps that line.
    /// </para>
    /// <para>
    /// In view-only mode (<see cref="RespRequestReader.TryParse(ReadOnlySpan{byte}, out int, out RespProtocolErrorEnum, Span{Range}, out int)"/>)
    /// no argument gets its own array, whatever its length: nothing is consumed until the request is complete, and every
    /// argument is a slice of the window (or, for an inline argument with quotes, of the target's scratch buffer).
    /// </para>
    /// <para>The line, integer, and error rules are Redis 8.12.1's; see <see cref="RespWire"/>.</para>
    /// </remarks>
    internal sealed class RespFrameParser
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the request the parser fills with arguments. Must be set before <see cref="TryRead"/>.
        /// </summary>
        internal RespRequest Target { get; set; }

        /// <summary>
        /// Gets or sets whether completed messages carry a copy of their wire bytes in <see cref="ResultMessageBytes"/>.
        /// </summary>
        internal bool RetainWire { get; set; } = false;

        /// <summary>
        /// Gets whether the last completed message is a request (its arguments are in <see cref="Target"/>).
        /// </summary>
        internal bool ResultIsRequest { get; private set; }

        /// <summary>
        /// Gets whether the last completed message is to be ignored (<c>*0</c>, <c>*-1</c>, or a blank inline line in
        /// Redis framing).
        /// </summary>
        internal bool ResultIsEmpty { get; private set; }

        /// <summary>
        /// Gets whether the last completed request was an inline command.
        /// </summary>
        internal bool ResultIsInline { get; private set; }

        /// <summary>
        /// Gets the type prefix of the last completed value (Typed framing).
        /// </summary>
        internal byte ResultPrefix { get; private set; }

        /// <summary>
        /// Gets the last completed value (Typed framing): a string, long, double, bool, object array, blob error, or null.
        /// </summary>
        internal object ResultValue { get; private set; }

        /// <summary>
        /// Gets the payload of the last completed top-level bulk string, blob error, or verbatim string.
        /// </summary>
        internal byte[] ResultRawBytes { get; private set; }

        /// <summary>
        /// Gets the wire size of the last completed message.
        /// </summary>
        internal long ResultSize { get; private set; }

        /// <summary>
        /// Gets the length of the last completed message's wire bytes at the start of its window when they are all
        /// there, or -1 when part of them was consumed earlier.
        /// </summary>
        internal int ResultWireLength { get; private set; } = -1;

        /// <summary>
        /// Gets the offset, in the window passed to the last <see cref="TryRead"/>, at which the completed message's
        /// remaining window (the one the request's slices refer to) starts.
        /// </summary>
        internal int ResultWindowOffset { get; private set; }

        /// <summary>
        /// Gets a copy of the last completed message's wire bytes when <see cref="RetainWire"/> is true; otherwise null.
        /// </summary>
        internal byte[] ResultMessageBytes { get; private set; }

        /// <summary>
        /// Gets the protocol error of the last call that returned <see cref="RespParseStatusEnum.Error"/>.
        /// </summary>
        internal RespProtocolErrorEnum ErrorKind { get; private set; } = RespProtocolErrorEnum.None;

        /// <summary>
        /// Gets the byte found instead of <c>$</c> for <see cref="RespProtocolErrorEnum.ExpectedBulk"/>.
        /// </summary>
        internal byte ErrorByte { get; private set; }

        /// <summary>
        /// Gets whether a message is partly parsed.
        /// </summary>
        internal bool InMessage
        {
            get { return _Mode != ModeIdle; }
        }

        /// <summary>
        /// Gets whether a bulk string being received into its own array is missing bytes.
        /// </summary>
        internal bool HasPendingBulk
        {
            get { return _Bulk != null && _BulkFilled < _Bulk.Length; }
        }

        /// <summary>
        /// Gets the part of the pending bulk string's array not yet received, or empty.
        /// </summary>
        internal Memory<byte> PendingBulk
        {
            get
            {
                if (_Bulk == null || _BulkFilled >= _Bulk.Length) return Memory<byte>.Empty;
                return new Memory<byte>(_Bulk, _BulkFilled, _Bulk.Length - _BulkFilled);
            }
        }

        /// <summary>
        /// Gets the bytes of the current message taken so far, including those consumed and received directly.
        /// </summary>
        internal long MessageBytesTaken
        {
            get { return _Taken; }
        }

        #endregion


        #region Private-Members

        private const int ModeIdle = 0;
        private const int ModeInline = 1;
        private const int ModeRequest = 2;
        private const int ModeGeneric = 3;

        private static readonly byte[] _CrLf = new byte[] { (byte)'\r', (byte)'\n' };

        private readonly RespListenerSettings _Settings;
        private readonly RespFramingEnum _Framing;
        private readonly bool _Validate;
        private readonly bool _CopyOut;
        private readonly bool _ViewOnly;
        private readonly Guid _Client;

        private int _Mode = ModeIdle;
        private int _Pos = 0;
        private int _ScanFrom = -1;
        private bool _LineBlocked = false;
        private RespProtocolErrorEnum _LineKind = RespProtocolErrorEnum.None;
        private int _LineStart = 0;
        private long _Count = -1;
        private int _ElemLen = -1;
        private int _ElemPayload = 0;
        private byte _ElemPrefix = 0;
        private byte[] _Bulk = null;
        private int _BulkFilled = 0;
        private byte _BulkPrefix = 0;
        private byte _TopPrefix = 0;
        private long _Taken = 0;
        private bool _Flushed = false;
        private int _CallFlushed = 0;
        private readonly List<RespValueFrame> _Stack = new List<RespValueFrame>();
        private readonly Stack<RespValueFrame> _FreeFrames = new Stack<RespValueFrame>();
        private readonly List<byte[]> _WireParts = new List<byte[]>();

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new parser for one connection.
        /// </summary>
        /// <param name="settings">The listener settings; limits are read from it on every header.</param>
        /// <param name="framing">The framing mode.</param>
        /// <param name="validateTerminator">Whether bulk terminators and header line ends must be CRLF.</param>
        /// <param name="client">The connection's GUID, passed to <see cref="RespListenerSettings.AuthenticationRequired"/>.</param>
        /// <param name="copyOut">Whether every argument gets its own array and the window is consumed on every call.</param>
        /// <param name="viewOnly">Whether no argument gets its own array and nothing is consumed before a request is
        /// complete. Only with <see cref="RespFramingEnum.Redis"/> and without copy-out.</param>
        internal RespFrameParser(RespListenerSettings settings, RespFramingEnum framing, bool validateTerminator, Guid client, bool copyOut, bool viewOnly = false)
        {
            if (viewOnly && (copyOut || framing != RespFramingEnum.Redis)) throw new ArgumentException("View-only parsing needs Redis framing without copy-out.", nameof(viewOnly));
            _ViewOnly = viewOnly;
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Framing = framing;
            _Validate = validateTerminator;
            _Client = client;
            _CopyOut = copyOut;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Parses from the window until one message is complete, more bytes are needed, or the bytes are invalid.
        /// </summary>
        /// <param name="window">The unconsumed bytes, starting at the message being parsed (the same start as the
        /// previous call, minus what that call consumed).</param>
        /// <param name="consumed">The bytes of the window consumed by this call, whatever the result.</param>
        /// <returns>The status. After <see cref="RespParseStatusEnum.Error"/> the parser must not be used again.</returns>
        internal RespParseStatusEnum TryRead(ReadOnlySpan<byte> window, out int consumed)
        {
            consumed = 0;
            _CallFlushed = 0;

            if (_Mode == ModeIdle)
            {
                if (window.Length == 0) return RespParseStatusEnum.Incomplete;
                BeginMessage(window[0]);
            }

            RespParseStatusEnum status;
            switch (_Mode)
            {
                case ModeInline:
                    status = ParseInline(ref window, ref consumed);
                    break;
                case ModeRequest:
                    status = ParseRequest(ref window, ref consumed);
                    break;
                default:
                    status = ParseGeneric(ref window, ref consumed);
                    break;
            }

            if (status == RespParseStatusEnum.Incomplete && _CopyOut && _Pos > 0 && _Mode == ModeRequest)
            {
                // Copy-out: keep nothing but a partly received line.
                Flush(ref window, ref consumed, _Pos, true);
            }

            return status;
        }

        /// <summary>
        /// Reports bytes written into the start of <see cref="PendingBulk"/>.
        /// </summary>
        /// <param name="count">The bytes written.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the count is negative or more than is pending.</exception>
        internal void AdvanceBulk(int count)
        {
            int remaining = _Bulk == null ? 0 : _Bulk.Length - _BulkFilled;
            if (count < 0 || count > remaining) throw new ArgumentOutOfRangeException(nameof(count));
            _BulkFilled += count;
            _Taken += count;
        }

        /// <summary>
        /// Checks Redis's 64 KiB line limit: called once after each read, after every complete message was taken.
        /// </summary>
        /// <param name="windowLength">The unconsumed bytes in the receive buffer.</param>
        /// <param name="kind">The error when the limit is exceeded.</param>
        /// <returns>True when a line is longer than <see cref="RespListener.InlineMaxBytes"/> without its end.</returns>
        internal bool TryGetLineLimitError(int windowLength, out RespProtocolErrorEnum kind)
        {
            kind = RespProtocolErrorEnum.None;
            if (_Mode == ModeIdle || _LineKind == RespProtocolErrorEnum.None) return false;
            if (windowLength - _LineStart <= RespListener.InlineMaxBytes) return false;
            kind = _LineKind;
            ErrorKind = kind;
            return true;
        }

        /// <summary>
        /// Gets how many more bytes the request in progress needs at least, when a bulk header has been read and its
        /// payload and CRLF are not all in the window yet (view-only mode); otherwise 0.
        /// </summary>
        /// <param name="windowLength">The length of the window passed to the last <see cref="TryRead"/>.</param>
        /// <returns>The bytes needed, or 0 when not known.</returns>
        internal long BytesNeeded(int windowLength)
        {
            if (_Mode != ModeRequest || _Bulk != null || _ElemLen < 0) return 0;
            long needed = (long)_ElemPayload + _ElemLen + 2 - windowLength;
            return needed > 0 ? needed : 0;
        }

        /// <summary>
        /// Drops a partly parsed message.
        /// </summary>
        internal void Reset()
        {
            _Mode = ModeIdle;
            _Pos = 0;
            _ScanFrom = -1;
            _LineBlocked = false;
            _LineKind = RespProtocolErrorEnum.None;
            _LineStart = 0;
            _Count = -1;
            _ElemLen = -1;
            _Bulk = null;
            _BulkFilled = 0;
            _Taken = 0;
            _Flushed = false;
            while (_Stack.Count > 0) PopFrame();
            _WireParts.Clear();
            Target?.Reset();
        }

        #endregion


        #region Private-Methods

        private void BeginMessage(byte first)
        {
            ResultIsRequest = false;
            ResultIsEmpty = false;
            ResultIsInline = false;
            ResultPrefix = 0;
            ResultValue = null;
            ResultRawBytes = null;
            ResultSize = 0;
            ResultWireLength = -1;
            ResultWindowOffset = 0;
            ResultMessageBytes = null;

            _Pos = 0;
            _ScanFrom = -1;
            _LineBlocked = false;
            _LineKind = RespProtocolErrorEnum.None;
            _LineStart = 0;
            _Count = -1;
            _ElemLen = -1;
            _Taken = 0;
            _Flushed = false;
            _TopPrefix = 0;
            _WireParts.Clear();
            Target.Reset();

            if (first == (byte)'*') _Mode = ModeRequest;
            else if (_Framing == RespFramingEnum.Typed && RespWire.IsRespPrefix(first)) _Mode = ModeGeneric;
            else _Mode = ModeInline;
        }

        private RespParseStatusEnum ParseInline(ref ReadOnlySpan<byte> w, ref int consumed)
        {
            int lf = FindLf(w, 0);
            if (lf < 0)
            {
                _LineKind = RespProtocolErrorEnum.InlineTooBig;
                _LineStart = 0;
                return RespParseStatusEnum.Incomplete;
            }

            _LineKind = RespProtocolErrorEnum.None;
            int lineEnd = lf;
            if (lf > 0 && w[lf - 1] == (byte)'\r') lineEnd = lf - 1;

            if (!SplitInline(w, lineEnd)) return Fail(RespProtocolErrorEnum.UnbalancedQuotes, 0);

            _Pos = lf + 1;
            if (Target.ArgumentCount == 0) return CompleteEmpty(w, ref consumed);
            return CompleteRequest(w, ref consumed, true);
        }

        private RespParseStatusEnum ParseRequest(ref ReadOnlySpan<byte> w, ref int consumed)
        {
            if (_Count < 0)
            {
                int r = ReadHeader(w, 0, RespProtocolErrorEnum.MultibulkCountTooBig, out long count);
                if (r == 0) return RespParseStatusEnum.Incomplete;
                if (r < 0) return Fail(RespProtocolErrorEnum.InvalidMultibulkLength, 0);
                if (count > Int32.MaxValue || count > _Settings.MaxMultibulkLength) return Fail(RespProtocolErrorEnum.InvalidMultibulkLength, 0);
                if (count > RespWire.UnauthenticatedMultibulkMax && AuthenticationRequired()) return Fail(RespProtocolErrorEnum.UnauthenticatedMultibulkLength, 0);

                if (count <= 0)
                {
                    // Redis ignores *0 and negative counts. Typed framing keeps the earlier behavior: *-1 is the null
                    // array and other counts below 1 are an empty array.
                    if (_Framing == RespFramingEnum.Redis) return CompleteEmpty(w, ref consumed);
                    _TopPrefix = (byte)'*';
                    return CompleteValue(w, ref consumed, (byte)'*', count == -1 ? null : (object)Array.Empty<object>(), null);
                }

                _Count = count;
                Target.EnsureCapacity((int)Math.Min(count, 1024));
            }

            while (true)
            {
                if (_Bulk != null)
                {
                    int s = ContinueOwnedBulk(ref w, ref consumed, out byte[] done);
                    if (s == 0) return RespParseStatusEnum.Incomplete;
                    if (s < 0) return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);
                    Target.AddOwned(done);
                }
                else if (_ElemLen >= 0)
                {
                    // In long arithmetic: in view-only mode the length may be close to Int32.MaxValue.
                    if ((long)_ElemPayload + _ElemLen + 2 > w.Length) return RespParseStatusEnum.Incomplete;
                    if (_Validate && (w[_ElemPayload + _ElemLen] != (byte)'\r' || w[_ElemPayload + _ElemLen + 1] != (byte)'\n'))
                        return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);
                    Target.AddWindow(_ElemPayload, _ElemLen);
                    _Pos = _ElemPayload + _ElemLen + 2;
                    _ElemLen = -1;
                }

                if (Target.ArgumentCount == _Count) return CompleteRequest(w, ref consumed, false);

                if (_Pos >= w.Length)
                {
                    _LineKind = RespProtocolErrorEnum.BulkCountTooBig;
                    _LineStart = _Pos;
                    return RespParseStatusEnum.Incomplete;
                }

                int headerStart = _Pos;
                byte p = w[headerStart];
                if (p != (byte)'$')
                {
                    if (_Framing == RespFramingEnum.Typed && RespWire.IsRespPrefix(p))
                    {
                        SwitchToGeneric(w);
                        return ParseGeneric(ref w, ref consumed);
                    }

                    // As Redis: the line must be complete before its first byte is checked.
                    int cr = FindCr(w, headerStart, out bool malformed);
                    if (cr < 0 && !malformed)
                    {
                        _LineKind = RespProtocolErrorEnum.BulkCountTooBig;
                        _LineStart = headerStart;
                        return RespParseStatusEnum.Incomplete;
                    }

                    return Fail(RespProtocolErrorEnum.ExpectedBulk, p);
                }

                int hr = ReadHeader(w, headerStart, RespProtocolErrorEnum.BulkCountTooBig, out long len);
                if (hr == 0) return RespParseStatusEnum.Incomplete;
                if (hr < 0) return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);

                if (len < 0)
                {
                    if (len == -1 && _Framing == RespFramingEnum.Typed)
                    {
                        // A null element: not a request. Parse the rest as values.
                        _Pos = headerStart;
                        SwitchToGeneric(w);
                        return ParseGeneric(ref w, ref consumed);
                    }

                    return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);
                }

                if (len > _Settings.GetMaxBulkLength()) return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);
                if (len > RespWire.UnauthenticatedBulkMax && AuthenticationRequired()) return Fail(RespProtocolErrorEnum.UnauthenticatedBulkLength, 0);

                if (_CopyOut || (!_ViewOnly && len >= _Settings.OwnedBulkThreshold))
                {
                    StartOwnedBulk(ref w, ref consumed, (int)len, (byte)'$');
                }
                else
                {
                    _ElemLen = (int)len;
                    _ElemPayload = _Pos;
                    _ElemPrefix = (byte)'$';
                }
            }
        }

        private RespParseStatusEnum ParseGeneric(ref ReadOnlySpan<byte> w, ref int consumed)
        {
            while (true)
            {
                object value = null;
                byte[] raw = null;
                bool elementIsBulk = false;
                bool top = _Stack.Count == 0;

                if (_Bulk != null)
                {
                    byte prefix = _BulkPrefix;
                    int s = ContinueOwnedBulk(ref w, ref consumed, out byte[] done);
                    if (s == 0) return RespParseStatusEnum.Incomplete;
                    if (s < 0) return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);
                    value = BlobValue(prefix, done);
                    if (top) raw = done;
                    elementIsBulk = prefix == (byte)'$';
                }
                else if (_ElemLen >= 0)
                {
                    if (_ElemPayload + _ElemLen + 2 > w.Length) return RespParseStatusEnum.Incomplete;
                    if (_Validate && (w[_ElemPayload + _ElemLen] != (byte)'\r' || w[_ElemPayload + _ElemLen + 1] != (byte)'\n'))
                        return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);
                    ReadOnlySpan<byte> payload = w.Slice(_ElemPayload, _ElemLen);
                    value = BlobValue(_ElemPrefix, payload);
                    if (top) raw = payload.ToArray();
                    elementIsBulk = _ElemPrefix == (byte)'$';
                    _Pos = _ElemPayload + _ElemLen + 2;
                    _ElemLen = -1;
                }
                else
                {
                    if (_Pos >= w.Length)
                    {
                        _LineKind = top ? RespProtocolErrorEnum.InlineTooBig : RespProtocolErrorEnum.BulkCountTooBig;
                        _LineStart = _Pos;
                        return RespParseStatusEnum.Incomplete;
                    }

                    int start = _Pos;
                    byte p = w[start];
                    if (top) _TopPrefix = p;

                    if (!RespWire.IsRespPrefix(p))
                    {
                        int cr = FindCr(w, start, out bool malformed);
                        if (cr < 0 && !malformed)
                        {
                            _LineKind = RespProtocolErrorEnum.BulkCountTooBig;
                            _LineStart = start;
                            return RespParseStatusEnum.Incomplete;
                        }

                        return Fail(RespProtocolErrorEnum.ExpectedBulk, p);
                    }

                    if (RespWire.IsBlobPrefix(p))
                    {
                        int hr = ReadHeader(w, start, top ? RespProtocolErrorEnum.InlineTooBig : RespProtocolErrorEnum.BulkCountTooBig, out long len);
                        if (hr == 0) return RespParseStatusEnum.Incomplete;
                        if (hr < 0) return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);
                        if (len == -1)
                        {
                            value = null;
                        }
                        else
                        {
                            if (len < 0 || len > _Settings.GetMaxBulkLength()) return Fail(RespProtocolErrorEnum.InvalidBulkLength, 0);
                            if (len > RespWire.UnauthenticatedBulkMax && AuthenticationRequired()) return Fail(RespProtocolErrorEnum.UnauthenticatedBulkLength, 0);
                            if (len >= _Settings.OwnedBulkThreshold)
                            {
                                StartOwnedBulk(ref w, ref consumed, (int)len, p);
                            }
                            else
                            {
                                _ElemLen = (int)len;
                                _ElemPayload = _Pos;
                                _ElemPrefix = p;
                            }

                            continue;
                        }
                    }
                    else if (RespWire.IsAggregatePrefix(p))
                    {
                        int hr = ReadHeader(w, start, RespProtocolErrorEnum.MultibulkCountTooBig, out long count);
                        if (hr == 0) return RespParseStatusEnum.Incomplete;
                        if (hr < 0) return Fail(RespProtocolErrorEnum.InvalidMultibulkLength, 0);
                        if (count > Int32.MaxValue || count > _Settings.MaxMultibulkLength) return Fail(RespProtocolErrorEnum.InvalidMultibulkLength, 0);
                        if (count > RespWire.UnauthenticatedMultibulkMax && AuthenticationRequired()) return Fail(RespProtocolErrorEnum.UnauthenticatedMultibulkLength, 0);

                        if (count == -1)
                        {
                            value = null;
                        }
                        else if (count <= 0)
                        {
                            value = Array.Empty<object>();
                        }
                        else
                        {
                            long expected = (p == (byte)'%' || p == (byte)'|') ? count * 2 : count;
                            PushFrame(p, expected);
                            continue;
                        }
                    }
                    else
                    {
                        int crlf = FindCrLf(w, start);
                        if (crlf < 0)
                        {
                            _LineKind = top ? RespProtocolErrorEnum.InlineTooBig : RespProtocolErrorEnum.BulkCountTooBig;
                            _LineStart = start;
                            return RespParseStatusEnum.Incomplete;
                        }

                        _LineKind = RespProtocolErrorEnum.None;
                        value = SimpleValue(p, w.Slice(start + 1, crlf - start - 1));
                        _Pos = crlf + 2;
                        _ScanFrom = -1;
                    }
                }

                // Deliver the element to its aggregate, closing every aggregate it completes.
                if (_Stack.Count == 0) return CompleteValue(w, ref consumed, _TopPrefix, value, raw);

                RespValueFrame frame = _Stack[_Stack.Count - 1];
                if (frame.Values.Count == 0) frame.FirstWasBulk = elementIsBulk && value != null;
                frame.Values.Add(value);

                while (frame.Values.Count == frame.Expected)
                {
                    object[] array = frame.Values.ToArray();
                    byte prefix = frame.Prefix;
                    bool firstWasBulk = frame.FirstWasBulk;
                    PopFrame();

                    if (_Stack.Count == 0) return CompleteArray(w, ref consumed, prefix, array, firstWasBulk);

                    frame = _Stack[_Stack.Count - 1];
                    if (frame.Values.Count == 0) frame.FirstWasBulk = false;
                    frame.Values.Add(array);
                }
            }
        }

        private void SwitchToGeneric(ReadOnlySpan<byte> w)
        {
            // The array is not a request after all (an element is not a non-null bulk string): its bulk strings so far
            // become values.
            PushFrame((byte)'*', _Count);
            RespValueFrame frame = _Stack[0];
            int count = Target.ArgumentCount;
            for (int i = 0; i < count; i++)
            {
                frame.Values.Add(Encoding.Latin1.GetString(Target.Resolve(i, w)));
            }

            frame.FirstWasBulk = count > 0;
            Target.Reset();
            _TopPrefix = (byte)'*';
            _Mode = ModeGeneric;
        }

        private void StartOwnedBulk(ref ReadOnlySpan<byte> w, ref int consumed, int length, byte prefix)
        {
            // Everything before the payload is consumed now; earlier arguments that were slices get their own arrays.
            if (Target.ArgumentCount > 0) Target.Materialize(w);
            Flush(ref w, ref consumed, _Pos, true);

            _Bulk = length == 0 ? Array.Empty<byte>() : GC.AllocateUninitializedArray<byte>(length);
            _BulkFilled = 0;
            _BulkPrefix = prefix;
            if (RetainWire) _WireParts.Add(_Bulk);
        }

        private int ContinueOwnedBulk(ref ReadOnlySpan<byte> w, ref int consumed, out byte[] done)
        {
            done = null;
            int want = _Bulk.Length - _BulkFilled;
            if (want > 0)
            {
                int take = Math.Min(want, w.Length - _Pos);
                if (take > 0)
                {
                    w.Slice(_Pos, take).CopyTo(new Span<byte>(_Bulk, _BulkFilled, take));
                    _BulkFilled += take;
                    _Pos += take;
                    Flush(ref w, ref consumed, _Pos, false);
                }

                if (_BulkFilled < _Bulk.Length) return 0;
            }

            if (w.Length - _Pos < 2) return 0;
            if (_Validate && (w[_Pos] != (byte)'\r' || w[_Pos + 1] != (byte)'\n')) return -1;
            _Pos += 2;

            done = _Bulk;
            _Bulk = null;
            _BulkFilled = 0;
            return 1;
        }

        private void Flush(ref ReadOnlySpan<byte> w, ref int consumed, int upTo, bool keepAsWire)
        {
            if (upTo <= 0) return;
            if (RetainWire && keepAsWire) _WireParts.Add(w.Slice(0, upTo).ToArray());

            w = w.Slice(upTo);
            consumed += upTo;
            _CallFlushed += upTo;
            _Taken += upTo;
            _Pos -= upTo;
            if (_ScanFrom >= 0) _ScanFrom = Math.Max(-1, _ScanFrom - upTo);
            _LineStart = Math.Max(0, _LineStart - upTo);
            if (_ElemLen >= 0) _ElemPayload -= upTo;
            _Flushed = true;
        }

        private RespParseStatusEnum CompleteEmpty(ReadOnlySpan<byte> w, ref int consumed)
        {
            ResultIsEmpty = true;
            return Finish(w, ref consumed);
        }

        private RespParseStatusEnum CompleteRequest(ReadOnlySpan<byte> w, ref int consumed, bool isInline)
        {
            if (_Settings.CloseOnCrossProtocolCommands && Target.ArgumentCount > 0 && RespWire.IsSecurityWarning(Target.Resolve(0, w)))
                return Fail(RespProtocolErrorEnum.SecurityWarning, 0);

            ResultIsRequest = true;
            ResultIsInline = isInline;
            ResultPrefix = (byte)'*';
            return Finish(w, ref consumed);
        }

        private RespParseStatusEnum CompleteArray(ReadOnlySpan<byte> w, ref int consumed, byte prefix, object[] array, bool firstWasBulk)
        {
            if (prefix == (byte)'*'
                && firstWasBulk
                && _Settings.CloseOnCrossProtocolCommands
                && array.Length > 0
                && array[0] is string command
                && (String.Equals(command, "POST", StringComparison.OrdinalIgnoreCase) || String.Equals(command, "Host:", StringComparison.OrdinalIgnoreCase)))
            {
                return Fail(RespProtocolErrorEnum.SecurityWarning, 0);
            }

            return CompleteValue(w, ref consumed, prefix, array, null);
        }

        private RespParseStatusEnum CompleteValue(ReadOnlySpan<byte> w, ref int consumed, byte prefix, object value, byte[] raw)
        {
            ResultPrefix = prefix;
            ResultValue = value;
            ResultRawBytes = raw;
            return Finish(w, ref consumed);
        }

        private RespParseStatusEnum Finish(ReadOnlySpan<byte> w, ref int consumed)
        {
            _LineKind = RespProtocolErrorEnum.None;
            ResultWindowOffset = _CallFlushed;
            ResultSize = _Taken + _Pos;
            ResultWireLength = _Flushed ? -1 : _Pos;

            if (RetainWire)
            {
                if (!_Flushed)
                {
                    ResultMessageBytes = w.Slice(0, _Pos).ToArray();
                }
                else
                {
                    byte[] bytes = new byte[ResultSize];
                    int at = 0;
                    for (int i = 0; i < _WireParts.Count; i++)
                    {
                        byte[] part = _WireParts[i];
                        Buffer.BlockCopy(part, 0, bytes, at, part.Length);
                        at += part.Length;
                    }

                    w.Slice(0, _Pos).CopyTo(new Span<byte>(bytes, at, _Pos));
                    ResultMessageBytes = bytes;
                }
            }

            consumed += _Pos;
            _Pos = 0;
            _Mode = ModeIdle;
            _WireParts.Clear();
            return RespParseStatusEnum.Complete;
        }

        private RespParseStatusEnum Fail(RespProtocolErrorEnum kind, byte got)
        {
            ErrorKind = kind;
            ErrorByte = got;
            return RespParseStatusEnum.Error;
        }

        /// <summary>
        /// Reads a header line (<c>*count</c> or <c>$length</c>) at <paramref name="lineStart"/> with Redis's rules: the
        /// line ends at the first CR, the byte after it is skipped unchecked (unless validating), and the number follows
        /// <c>string2ll</c>. On success <see cref="_Pos"/> is after the line.
        /// </summary>
        /// <returns>1 on success, 0 when more bytes are needed, -1 when the line is invalid.</returns>
        private int ReadHeader(ReadOnlySpan<byte> w, int lineStart, RespProtocolErrorEnum tooBigKind, out long value)
        {
            value = 0;
            int cr = FindCr(w, lineStart, out bool malformed);
            if (malformed) return -1;
            if (cr < 0)
            {
                _LineKind = tooBigKind;
                _LineStart = lineStart;
                return 0;
            }

            _LineKind = RespProtocolErrorEnum.None;
            if (!RespWire.TryParseInteger(w.Slice(lineStart + 1, cr - lineStart - 1), out value)) return -1;
            _Pos = cr + 2;
            _ScanFrom = -1;
            return 1;
        }

        /// <summary>
        /// Finds the CR that ends a header line, as Redis's <c>strchr</c>: a NUL before it hides it for good. Returns
        /// -1 when not found or when the CR is the last byte (the byte after it is needed). When validating, a LF before
        /// any CR, or a CR not followed by LF, is malformed.
        /// </summary>
        private int FindCr(ReadOnlySpan<byte> w, int lineStart, out bool malformed)
        {
            malformed = false;
            if (_LineBlocked) return -1;

            int from = Math.Max(_ScanFrom, lineStart);
            if (from >= w.Length) return -1;
            ReadOnlySpan<byte> rest = w.Slice(from);
            int idx = _Validate ? rest.IndexOfAny((byte)'\r', (byte)'\n', (byte)0) : rest.IndexOfAny((byte)'\r', (byte)0);
            if (idx < 0)
            {
                _ScanFrom = w.Length;
                return -1;
            }

            idx += from;
            byte b = w[idx];
            if (b == 0)
            {
                _LineBlocked = true;
                return -1;
            }

            if (b == (byte)'\n')
            {
                malformed = true;
                return idx;
            }

            _ScanFrom = idx;
            if (idx == w.Length - 1) return -1;
            if (_Validate && w[idx + 1] != (byte)'\n')
            {
                malformed = true;
                return idx;
            }

            return idx;
        }

        /// <summary>
        /// Finds the LF that ends an inline line; a NUL before it hides it for good.
        /// </summary>
        private int FindLf(ReadOnlySpan<byte> w, int lineStart)
        {
            if (_LineBlocked) return -1;

            int from = Math.Max(_ScanFrom, lineStart);
            if (from >= w.Length) return -1;
            int idx = w.Slice(from).IndexOfAny((byte)'\n', (byte)0);
            if (idx < 0)
            {
                _ScanFrom = w.Length;
                return -1;
            }

            idx += from;
            if (w[idx] == 0)
            {
                _LineBlocked = true;
                return -1;
            }

            _ScanFrom = -1;
            return idx;
        }

        /// <summary>
        /// Finds the CRLF that ends a simple line (Typed framing). Returns the index of the CR, or -1.
        /// </summary>
        private int FindCrLf(ReadOnlySpan<byte> w, int lineStart)
        {
            int from = Math.Max(_ScanFrom, lineStart + 1);
            if (from >= w.Length) return -1;
            int idx = w.Slice(from).IndexOf(_CrLf);
            if (idx < 0)
            {
                // A CR at the end may be followed by its LF in the next read.
                _ScanFrom = Math.Max(lineStart + 1, w.Length - 1);
                return -1;
            }

            return idx + from;
        }

        /// <summary>
        /// Splits an inline line into the target's arguments with Redis's <c>sdssplitargs</c> rules. Arguments without
        /// quotes are slices of the window; quoted ones are written to the target's scratch buffer.
        /// </summary>
        /// <returns>False when quotes are unbalanced.</returns>
        private bool SplitInline(ReadOnlySpan<byte> w, int lineEnd)
        {
            RespRequest target = Target;
            int p = 0;

            while (true)
            {
                while (p < lineEnd && RespWire.IsSpace(w[p])) p++;
                if (p >= lineEnd) return true;

                bool inDouble = false;
                bool inSingle = false;
                bool scratch = false;
                int argStart = p;
                int scratchStart = 0;
                bool done = false;

                while (!done)
                {
                    if (inDouble)
                    {
                        if (p >= lineEnd) return false;
                        byte c = w[p];
                        if (c == (byte)'\\' && p + 3 < lineEnd && w[p + 1] == (byte)'x' && RespWire.IsHex(w[p + 2]) && RespWire.IsHex(w[p + 3]))
                        {
                            target.ScratchAppend((byte)(RespWire.HexValue(w[p + 2]) * 16 + RespWire.HexValue(w[p + 3])));
                            p += 4;
                        }
                        else if (c == (byte)'\\' && p + 1 < lineEnd)
                        {
                            byte e = w[p + 1];
                            switch (e)
                            {
                                case (byte)'n': target.ScratchAppend((byte)'\n'); break;
                                case (byte)'r': target.ScratchAppend((byte)'\r'); break;
                                case (byte)'t': target.ScratchAppend((byte)'\t'); break;
                                case (byte)'b': target.ScratchAppend((byte)'\b'); break;
                                case (byte)'a': target.ScratchAppend((byte)7); break;
                                default: target.ScratchAppend(e); break;
                            }

                            p += 2;
                        }
                        else if (c == (byte)'"')
                        {
                            // The closing quote must be followed by whitespace or the end of the line.
                            if (p + 1 < lineEnd && !RespWire.IsSpace(w[p + 1])) return false;
                            p++;
                            done = true;
                        }
                        else
                        {
                            target.ScratchAppend(c);
                            p++;
                        }
                    }
                    else if (inSingle)
                    {
                        if (p >= lineEnd) return false;
                        byte c = w[p];
                        if (c == (byte)'\\' && p + 1 < lineEnd && w[p + 1] == (byte)'\'')
                        {
                            target.ScratchAppend((byte)'\'');
                            p += 2;
                        }
                        else if (c == (byte)'\'')
                        {
                            if (p + 1 < lineEnd && !RespWire.IsSpace(w[p + 1])) return false;
                            p++;
                            done = true;
                        }
                        else
                        {
                            target.ScratchAppend(c);
                            p++;
                        }
                    }
                    else
                    {
                        if (p >= lineEnd)
                        {
                            done = true;
                            continue;
                        }

                        byte c = w[p];
                        if (c == (byte)' ' || c == (byte)'\n' || c == (byte)'\r' || c == (byte)'\t')
                        {
                            done = true;
                        }
                        else if (c == (byte)'"' || c == (byte)'\'')
                        {
                            if (!scratch)
                            {
                                // Unquoting rewrites the argument: move what was read so far to the scratch buffer.
                                scratch = true;
                                scratchStart = target.ScratchLength;
                                target.ScratchAppend(w.Slice(argStart, p - argStart));
                            }

                            if (c == (byte)'"') inDouble = true;
                            else inSingle = true;
                            p++;
                        }
                        else
                        {
                            if (scratch) target.ScratchAppend(c);
                            p++;
                        }
                    }

                    if (done && (inDouble || inSingle))
                    {
                        inDouble = false;
                        inSingle = false;
                    }
                }

                if (scratch)
                {
                    target.AddScratch(scratchStart, target.ScratchLength - scratchStart, argStart, p - argStart);
                }
                else
                {
                    target.AddWindow(argStart, p - argStart);
                }
            }
        }

        private bool AuthenticationRequired()
        {
            Func<Guid, bool> check = _Settings.AuthenticationRequired;
            if (check == null) return false;
            try
            {
                return check(_Client);
            }
            catch
            {
                return false;
            }
        }

        private void PushFrame(byte prefix, long expected)
        {
            RespValueFrame frame = _FreeFrames.Count > 0 ? _FreeFrames.Pop() : new RespValueFrame();
            frame.Start(prefix, expected);
            _Stack.Add(frame);
        }

        private void PopFrame()
        {
            RespValueFrame frame = _Stack[_Stack.Count - 1];
            _Stack.RemoveAt(_Stack.Count - 1);
            frame.Values.Clear();
            if (frame.Values.Capacity > 1024) frame.Values.Capacity = 16;
            _FreeFrames.Push(frame);
        }

        private static object BlobValue(byte prefix, ReadOnlySpan<byte> payload)
        {
            string text = Encoding.Latin1.GetString(payload);
            if (prefix == (byte)'!') return new { Type = "BlobError", Message = text };
            return text;
        }

        private static object SimpleValue(byte prefix, ReadOnlySpan<byte> content)
        {
            switch (prefix)
            {
                case (byte)':':
                    {
                        string text = Encoding.Latin1.GetString(content);
                        if (Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return l;
                        return text;
                    }
                case (byte)',':
                    {
                        string text = Encoding.Latin1.GetString(content);
                        if (text == "inf" || text == "+inf") return Double.PositiveInfinity;
                        if (text == "-inf") return Double.NegativeInfinity;
                        if (text == "nan") return Double.NaN;
                        if (Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                        return text;
                    }
                case (byte)'#':
                    if (content.Length == 1 && content[0] == (byte)'t') return true;
                    if (content.Length == 1 && content[0] == (byte)'f') return false;
                    return Encoding.Latin1.GetString(content);
                case (byte)'_':
                    return null;
                default:
                    return Encoding.Latin1.GetString(content);
            }
        }

        #endregion

    }
}
