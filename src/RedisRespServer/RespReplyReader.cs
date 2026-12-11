namespace RedisResp
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Reads RESP2 and RESP3 replies incrementally from caller-owned bytes, for hosts that talk to a Redis-compatible
    /// server as a client: proxies, replication and migration tools, health checkers, test harnesses, and benchmarks.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="TryRead(ReadOnlySpan{byte}, out int)"/> reads one whole reply from the start of the buffer and returns
    /// <see cref="RespReplyStatusEnum.Complete"/> with <c>consumed</c> covering exactly that reply, so the bytes can be
    /// forwarded unchanged; <see cref="RespReplyStatusEnum.Incomplete"/> when more bytes are needed (consumed is 0); or
    /// <see cref="RespReplyStatusEnum.Error"/>, with <see cref="Error"/> saying why. It never throws on malformed input
    /// and never reads past the buffer.
    /// </para>
    /// <para>
    /// After <see cref="RespReplyStatusEnum.Incomplete"/>, call again with the same bytes followed by more: the reader
    /// resumes where it stopped instead of reading the reply again from the start. To pass different bytes, call
    /// <see cref="Reset"/> first.
    /// </para>
    /// <para>
    /// Two outputs: <see cref="Tokens"/>, one <see cref="RespReplyToken"/> per element with its type, depth, and the
    /// offsets of its frame and value in the buffer (no allocation after warm-up); and, from the overloads with a
    /// <see cref="RespReplyValue"/>, a tree with the values copied out.
    /// </para>
    /// <para>
    /// Every RESP2 and RESP3 type is read: simple string, error, integer, bulk string and null bulk string, array and
    /// null array, map, set, push, attribute, double, boolean, big number, verbatim string, blob error, RESP3 null, and
    /// the streamed forms (<c>$?</c> with <c>;</c> chunks; <c>*?</c>, <c>%?</c>, <c>~?</c>, <c>&gt;?</c>, <c>|?</c> ended
    /// by <c>.</c>). A push reply (<c>&gt;</c>) is flagged by <see cref="IsPush"/>, so a client can route out-of-band
    /// messages. Attributes are part of the reply they come before.
    /// </para>
    /// <para>
    /// Limits (<see cref="MaxDepth"/>, <see cref="MaxElements"/>, <see cref="MaxBulkLength"/>,
    /// <see cref="MaxLineLength"/>) protect a client reading an untrusted server; each has its own error.
    /// </para>
    /// <para>Not thread-safe: use one per connection.</para>
    /// </remarks>
    public sealed class RespReplyReader
    {

        #region Public-Members

        /// <summary>
        /// The default <see cref="MaxDepth"/>: 128.
        /// </summary>
        public const int DefaultMaxDepth = 128;

        /// <summary>
        /// The largest <see cref="MaxDepth"/> allowed: 1024.
        /// </summary>
        public const int MaxDepthLimit = 1024;

        /// <summary>
        /// The default <see cref="MaxElements"/>: <see cref="Int32.MaxValue"/>.
        /// </summary>
        public const int DefaultMaxElements = Int32.MaxValue;

        /// <summary>
        /// The default <see cref="MaxBulkLength"/>: 512 MiB, Redis's <c>proto-max-bulk-len</c>.
        /// </summary>
        public const int DefaultMaxBulkLength = 536870912;

        /// <summary>
        /// The default <see cref="MaxLineLength"/>: 64 KiB.
        /// </summary>
        public const int DefaultMaxLineLength = 65536;

        /// <summary>
        /// Gets or sets the deepest nesting of aggregates allowed: 1 allows an array of scalars, 2 an array of arrays,
        /// and 0 no aggregates. Default <see cref="DefaultMaxDepth"/>; at most <see cref="MaxDepthLimit"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is negative or above <see cref="MaxDepthLimit"/>.</exception>
        public int MaxDepth
        {
            get { return _MaxDepth; }
            set
            {
                if (value < 0 || value > MaxDepthLimit) throw new ArgumentOutOfRangeException(nameof(MaxDepth));
                _MaxDepth = value;
            }
        }

        /// <summary>
        /// Gets or sets the most elements one aggregate may have (a map of n pairs has 2n), and the most chunks of a
        /// streamed string. Default <see cref="DefaultMaxElements"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is negative.</exception>
        public int MaxElements
        {
            get { return _MaxElements; }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxElements));
                _MaxElements = value;
            }
        }

        /// <summary>
        /// Gets or sets the longest bulk string, blob error, verbatim string, or streamed string allowed, in bytes.
        /// Default <see cref="DefaultMaxBulkLength"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is negative.</exception>
        public int MaxBulkLength
        {
            get { return _MaxBulkLength; }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxBulkLength));
                _MaxBulkLength = value;
            }
        }

        /// <summary>
        /// Gets or sets the longest line allowed (the text of a simple string, error, double or big number, or a length
        /// line), in bytes without the prefix and CRLF. Default <see cref="DefaultMaxLineLength"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 32.</exception>
        public int MaxLineLength
        {
            get { return _MaxLineLength; }
            set
            {
                if (value < 32) throw new ArgumentOutOfRangeException(nameof(MaxLineLength));
                _MaxLineLength = value;
            }
        }

        /// <summary>
        /// Gets the tokens of the reply the last call completed, in wire order. After
        /// <see cref="RespReplyStatusEnum.Incomplete"/>, the tokens read so far. Valid until the next call.
        /// </summary>
        public ReadOnlySpan<RespReplyToken> Tokens
        {
            get { return new ReadOnlySpan<RespReplyToken>(_Tokens, 0, _TokenCount); }
        }

        /// <summary>
        /// Gets the index in <see cref="Tokens"/> of the reply's own value (after any attributes), or -1 when no reply
        /// is complete.
        /// </summary>
        public int ReplyIndex
        {
            get { return _Root; }
        }

        /// <summary>
        /// Gets the type of the reply the last call completed (after any attributes). Meaningful only when
        /// <see cref="ReplyIndex"/> is not -1.
        /// </summary>
        public RespDataType ReplyType
        {
            get { return _Root >= 0 ? _Tokens[_Root].Type : RespDataType.Null; }
        }

        /// <summary>
        /// Gets whether the reply the last call completed is a push (<c>&gt;</c>): an out-of-band message such as a
        /// pub/sub message or a client-side caching invalidation, not the answer to a command.
        /// </summary>
        public bool IsPush
        {
            get { return _Root >= 0 && _Tokens[_Root].Type == RespDataType.Push; }
        }

        /// <summary>
        /// Gets whether the reply the last call completed has attributes, at any depth.
        /// </summary>
        public bool HasAttributes
        {
            get { return _HasAttributes; }
        }

        /// <summary>
        /// Gets why the last call returned <see cref="RespReplyStatusEnum.Error"/>; otherwise
        /// <see cref="RespReplyErrorEnum.None"/>.
        /// </summary>
        public RespReplyErrorEnum Error
        {
            get { return _Error; }
        }

        /// <summary>
        /// Gets the offset in the buffer where the last error was found, or -1.
        /// </summary>
        public int ErrorOffset
        {
            get { return _ErrorOffset; }
        }

        /// <summary>
        /// Gets whether a reply is partly read: the last call returned <see cref="RespReplyStatusEnum.Incomplete"/>.
        /// </summary>
        public bool InReply
        {
            get { return _InReply; }
        }

        #endregion


        #region Private-Members

        private int _MaxDepth = DefaultMaxDepth;
        private int _MaxElements = DefaultMaxElements;
        private int _MaxBulkLength = DefaultMaxBulkLength;
        private int _MaxLineLength = DefaultMaxLineLength;

        private RespReplyToken[] _Tokens = new RespReplyToken[32];
        private int _TokenCount = 0;
        private RespReplyFrame[] _Frames = new RespReplyFrame[8];
        private int _Depth = 0;
        private int _Pos = 0;
        private int _Root = -1;
        private bool _InReply = false;
        private bool _HasAttributes = false;
        private bool _AttributePending = false;
        private RespReplyErrorEnum _Error = RespReplyErrorEnum.None;
        private int _ErrorOffset = -1;
        private byte[] _Scratch = null;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a reader with the default limits.
        /// </summary>
        public RespReplyReader()
        {
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Reads one reply from the start of the buffer, into <see cref="Tokens"/>.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="consumed">The length of the reply when the result is <see cref="RespReplyStatusEnum.Complete"/>;
        /// otherwise 0.</param>
        /// <returns>The status.</returns>
        public RespReplyStatusEnum TryRead(ReadOnlySpan<byte> buffer, out int consumed)
        {
            RespReplyInput input = new RespReplyInput(buffer);
            return Parse(ref input, out consumed);
        }

        /// <summary>
        /// Reads one reply from the start of the sequence, into <see cref="Tokens"/>. Token offsets are from the start of
        /// the sequence (use <c>buffer.Slice(offset, length)</c>). Replies are limited to 2 GiB.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="consumed">The length of the reply when the result is <see cref="RespReplyStatusEnum.Complete"/>;
        /// otherwise 0.</param>
        /// <returns>The status.</returns>
        public RespReplyStatusEnum TryRead(ReadOnlySequence<byte> buffer, out int consumed)
        {
            RespReplyInput input = new RespReplyInput(buffer);
            return Parse(ref input, out consumed);
        }

        /// <summary>
        /// Reads one reply from the start of the buffer, and returns it as a tree when it is complete.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="value">The reply when the result is <see cref="RespReplyStatusEnum.Complete"/>; otherwise null.</param>
        /// <param name="consumed">The length of the reply when the result is <see cref="RespReplyStatusEnum.Complete"/>;
        /// otherwise 0.</param>
        /// <returns>The status.</returns>
        public RespReplyStatusEnum TryRead(ReadOnlySpan<byte> buffer, out RespReplyValue value, out int consumed)
        {
            RespReplyInput input = new RespReplyInput(buffer);
            RespReplyStatusEnum status = Parse(ref input, out consumed);
            value = status == RespReplyStatusEnum.Complete ? BuildTree(ref input) : null;
            return status;
        }

        /// <summary>
        /// Reads one reply from the start of the sequence, and returns it as a tree when it is complete.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="value">The reply when the result is <see cref="RespReplyStatusEnum.Complete"/>; otherwise null.</param>
        /// <param name="consumed">The length of the reply when the result is <see cref="RespReplyStatusEnum.Complete"/>;
        /// otherwise 0.</param>
        /// <returns>The status.</returns>
        public RespReplyStatusEnum TryRead(ReadOnlySequence<byte> buffer, out RespReplyValue value, out int consumed)
        {
            RespReplyInput input = new RespReplyInput(buffer);
            RespReplyStatusEnum status = Parse(ref input, out consumed);
            value = status == RespReplyStatusEnum.Complete ? BuildTree(ref input) : null;
            return status;
        }

        /// <summary>
        /// Drops a partly read reply and the last error, so the next call starts a new reply.
        /// </summary>
        public void Reset()
        {
            _InReply = false;
            _TokenCount = 0;
            _Depth = 0;
            _Pos = 0;
            _Root = -1;
            _HasAttributes = false;
            _AttributePending = false;
            _Error = RespReplyErrorEnum.None;
            _ErrorOffset = -1;
        }

        #endregion


        #region Private-Methods

        private RespReplyStatusEnum Parse(ref RespReplyInput input, out int consumed)
        {
            consumed = 0;
            if (!_InReply || input.Length < _Pos)
            {
                Reset();
                _InReply = true;
            }

            _Error = RespReplyErrorEnum.None;
            _ErrorOffset = -1;

            while (true)
            {
                int start = _Pos;
                if (start >= input.Length) return RespReplyStatusEnum.Incomplete;

                RespReplyStatusEnum status;
                int completed;
                if (_Depth > 0 && _Frames[_Depth - 1].StreamedString) status = ReadChunk(ref input, start, out completed);
                else status = ReadValue(ref input, start, out completed);
                if (status != RespReplyStatusEnum.Complete) return status;
                if (completed < 0) continue;

                status = Finish(completed, out bool done);
                if (status != RespReplyStatusEnum.Complete) return status;
                if (done)
                {
                    consumed = _Pos;
                    _InReply = false;
                    return RespReplyStatusEnum.Complete;
                }
            }
        }

        private RespReplyStatusEnum ReadValue(ref RespReplyInput input, int start, out int completed)
        {
            completed = -1;
            byte prefix = input.At(start);
            switch (prefix)
            {
                case (byte)'+':
                case (byte)'-':
                case (byte)':':
                case (byte)',':
                case (byte)'#':
                case (byte)'_':
                case (byte)'(':
                    return ReadSimple(ref input, start, prefix, out completed);
                case (byte)'$':
                case (byte)'!':
                case (byte)'=':
                    return ReadBlob(ref input, start, prefix, out completed);
                case (byte)'*':
                case (byte)'%':
                case (byte)'~':
                case (byte)'|':
                case (byte)'>':
                    return ReadAggregate(ref input, start, prefix, out completed);
                case (byte)'.':
                    return ReadEnd(ref input, start, out completed);
                case (byte)';':
                    return Fail(RespReplyErrorEnum.InvalidStream, start);
                default:
                    return Fail(RespReplyErrorEnum.InvalidPrefix, start);
            }
        }

        private RespReplyStatusEnum ReadSimple(ref RespReplyInput input, int start, byte prefix, out int completed)
        {
            completed = -1;
            RespReplyStatusEnum status = ReadLine(ref input, start + 1, out int cr);
            if (status != RespReplyStatusEnum.Complete) return status;

            int length = cr - start - 1;
            long integer = 0;
            RespDataType type;
            switch (prefix)
            {
                case (byte)'+':
                    type = RespDataType.SimpleString;
                    break;
                case (byte)'-':
                    type = RespDataType.Error;
                    break;
                case (byte)':':
                    type = RespDataType.Integer;
                    if (length > 20 || !RespWire.TryParseInteger(input.Slice(start + 1, length, ref _Scratch), out integer)) return Fail(RespReplyErrorEnum.InvalidInteger, start);
                    break;
                case (byte)',':
                    type = RespDataType.Double;
                    if (!TryParseDouble(input.Slice(start + 1, length, ref _Scratch), out double ignored)) return Fail(RespReplyErrorEnum.InvalidDouble, start);
                    break;
                case (byte)'#':
                    type = RespDataType.Boolean;
                    if (length != 1) return Fail(RespReplyErrorEnum.InvalidBoolean, start);
                    byte b = input.At(start + 1);
                    if (b == (byte)'t') integer = 1;
                    else if (b != (byte)'f') return Fail(RespReplyErrorEnum.InvalidBoolean, start);
                    break;
                case (byte)'_':
                    type = RespDataType.Null;
                    if (length != 0) return Fail(RespReplyErrorEnum.InvalidNull, start);
                    break;
                default:
                    type = RespDataType.BigNumber;
                    if (!IsBigNumber(input.Slice(start + 1, length, ref _Scratch))) return Fail(RespReplyErrorEnum.InvalidBigNumber, start);
                    break;
            }

            int index = AddToken(type, prefix, start, cr + 2 - start, start + 1, length);
            _Tokens[index].Integer = integer;
            _Tokens[index].IsNull = prefix == (byte)'_';
            _Pos = cr + 2;
            completed = index;
            return RespReplyStatusEnum.Complete;
        }

        private RespReplyStatusEnum ReadBlob(ref RespReplyInput input, int start, byte prefix, out int completed)
        {
            completed = -1;
            RespReplyStatusEnum status = ReadLine(ref input, start + 1, out int cr);
            if (status != RespReplyStatusEnum.Complete) return status;

            int headerEnd = cr + 2;
            int lineLength = cr - start - 1;
            RespDataType type = prefix == (byte)'$' ? RespDataType.BulkString : prefix == (byte)'!' ? RespDataType.BlobError : RespDataType.VerbatimString;

            if (prefix == (byte)'$' && lineLength == 1 && input.At(start + 1) == (byte)'?')
            {
                int streamed = AddToken(type, prefix, start, headerEnd - start, headerEnd, 0);
                _Tokens[streamed].IsStreamed = true;
                PushFrame(streamed, 0, true, true, false);
                _Pos = headerEnd;
                return RespReplyStatusEnum.Complete;
            }

            if (!TryParseLength(ref input, start + 1, lineLength, out long length)) return Fail(RespReplyErrorEnum.InvalidLength, start);
            if (length == -1 && prefix == (byte)'$')
            {
                int nullIndex = AddToken(type, prefix, start, headerEnd - start, headerEnd, 0);
                _Tokens[nullIndex].IsNull = true;
                _Pos = headerEnd;
                completed = nullIndex;
                return RespReplyStatusEnum.Complete;
            }

            if (length < 0) return Fail(RespReplyErrorEnum.InvalidLength, start);
            if (length > _MaxBulkLength) return Fail(RespReplyErrorEnum.BulkTooLarge, start);
            long end = headerEnd + length + 2;
            if (end > input.Length) return RespReplyStatusEnum.Incomplete;

            int payloadEnd = headerEnd + (int)length;
            if (input.At(payloadEnd) != (byte)'\r' || input.At(payloadEnd + 1) != (byte)'\n') return Fail(RespReplyErrorEnum.MissingTerminator, payloadEnd);

            int valueOffset = headerEnd;
            int valueLength = (int)length;
            if (prefix == (byte)'=')
            {
                if (length < 4 || input.At(headerEnd + 3) != (byte)':') return Fail(RespReplyErrorEnum.InvalidVerbatim, start);
                valueOffset += 4;
                valueLength -= 4;
            }

            int index = AddToken(type, prefix, start, (int)end - start, valueOffset, valueLength);
            _Pos = (int)end;
            completed = index;
            return RespReplyStatusEnum.Complete;
        }

        private RespReplyStatusEnum ReadAggregate(ref RespReplyInput input, int start, byte prefix, out int completed)
        {
            completed = -1;
            RespReplyStatusEnum status = ReadLine(ref input, start + 1, out int cr);
            if (status != RespReplyStatusEnum.Complete) return status;

            int headerEnd = cr + 2;
            int lineLength = cr - start - 1;
            bool streamed = lineLength == 1 && input.At(start + 1) == (byte)'?';
            bool pairs = prefix == (byte)'%' || prefix == (byte)'|';
            long count = 0;
            if (!streamed)
            {
                if (!TryParseLength(ref input, start + 1, lineLength, out count)) return Fail(RespReplyErrorEnum.InvalidLength, start);
                if (count < -1 || (count == -1 && prefix != (byte)'*')) return Fail(RespReplyErrorEnum.InvalidLength, start);
            }

            long elements = pairs ? count * 2 : count;
            if (elements > _MaxElements) return Fail(RespReplyErrorEnum.TooManyElements, start);
            if (_Depth >= _MaxDepth) return Fail(RespReplyErrorEnum.DepthExceeded, start);

            RespDataType type;
            switch (prefix)
            {
                case (byte)'*': type = RespDataType.Array; break;
                case (byte)'%': type = RespDataType.Map; break;
                case (byte)'~': type = RespDataType.Set; break;
                case (byte)'|': type = RespDataType.Attribute; break;
                default: type = RespDataType.Push; break;
            }

            int index = AddToken(type, prefix, start, headerEnd - start, headerEnd, 0);
            _Tokens[index].Count = (int)count;
            _Tokens[index].IsNull = count == -1;
            _Tokens[index].IsStreamed = streamed;
            _Pos = headerEnd;

            if (streamed || count > 0)
            {
                PushFrame(index, elements, streamed, false, pairs);
                return RespReplyStatusEnum.Complete;
            }

            completed = index;
            return RespReplyStatusEnum.Complete;
        }

        private RespReplyStatusEnum ReadEnd(ref RespReplyInput input, int start, out int completed)
        {
            completed = -1;
            if (_Depth == 0 || !_Frames[_Depth - 1].Streamed) return Fail(RespReplyErrorEnum.InvalidStream, start);
            RespReplyStatusEnum status = ReadLine(ref input, start + 1, out int cr);
            if (status != RespReplyStatusEnum.Complete) return status;
            if (cr != start + 1) return Fail(RespReplyErrorEnum.InvalidStream, start);

            RespReplyFrame frame = _Frames[_Depth - 1];
            if (_AttributePending || (frame.Pairs && frame.Elements % 2 != 0)) return Fail(RespReplyErrorEnum.InvalidStream, start);

            int index = frame.Token;
            _Tokens[index].Count = (int)(frame.Pairs ? frame.Elements / 2 : frame.Elements);
            _Tokens[index].FrameLength = cr + 2 - _Tokens[index].FrameOffset;
            _Depth--;
            _Pos = cr + 2;
            completed = index;
            return RespReplyStatusEnum.Complete;
        }

        private RespReplyStatusEnum ReadChunk(ref RespReplyInput input, int start, out int completed)
        {
            completed = -1;
            if (input.At(start) != (byte)';') return Fail(RespReplyErrorEnum.InvalidStream, start);
            RespReplyStatusEnum status = ReadLine(ref input, start + 1, out int cr);
            if (status != RespReplyStatusEnum.Complete) return status;

            int headerEnd = cr + 2;
            if (!TryParseLength(ref input, start + 1, cr - start - 1, out long length) || length < 0) return Fail(RespReplyErrorEnum.InvalidLength, start);

            RespReplyFrame frame = _Frames[_Depth - 1];
            if (length == 0)
            {
                int index = frame.Token;
                _Tokens[index].Count = (int)frame.Elements;
                _Tokens[index].ValueLength = (int)frame.Bytes;
                _Tokens[index].FrameLength = headerEnd - _Tokens[index].FrameOffset;
                _Depth--;
                _Pos = headerEnd;
                completed = index;
                return RespReplyStatusEnum.Complete;
            }

            if (length > _MaxBulkLength || frame.Bytes + length > _MaxBulkLength) return Fail(RespReplyErrorEnum.BulkTooLarge, start);
            if (frame.Elements >= _MaxElements) return Fail(RespReplyErrorEnum.TooManyElements, start);
            long end = headerEnd + length + 2;
            if (end > input.Length) return RespReplyStatusEnum.Incomplete;

            int payloadEnd = headerEnd + (int)length;
            if (input.At(payloadEnd) != (byte)'\r' || input.At(payloadEnd + 1) != (byte)'\n') return Fail(RespReplyErrorEnum.MissingTerminator, payloadEnd);

            int chunk = AddToken(RespDataType.BulkString, (byte)';', start, (int)end - start, headerEnd, (int)length);
            _Tokens[chunk].IsChunk = true;
            _Frames[_Depth - 1].Elements++;
            _Frames[_Depth - 1].Bytes += length;
            _Pos = (int)end;
            return RespReplyStatusEnum.Complete;
        }

        private RespReplyStatusEnum Finish(int index, out bool done)
        {
            done = false;
            int current = index;
            while (true)
            {
                if (_Tokens[current].Type == RespDataType.Attribute)
                {
                    _HasAttributes = true;
                    _AttributePending = true;
                    return RespReplyStatusEnum.Complete;
                }

                if (_Depth == 0)
                {
                    _Root = current;
                    done = true;
                    return RespReplyStatusEnum.Complete;
                }

                int top = _Depth - 1;
                _Frames[top].Elements++;
                if (_Frames[top].Streamed)
                {
                    if (_Frames[top].Elements > _MaxElements) return Fail(RespReplyErrorEnum.TooManyElements, _Tokens[current].FrameOffset);
                    return RespReplyStatusEnum.Complete;
                }

                _Frames[top].Remaining--;
                if (_Frames[top].Remaining > 0) return RespReplyStatusEnum.Complete;

                int aggregate = _Frames[top].Token;
                _Tokens[aggregate].FrameLength = _Pos - _Tokens[aggregate].FrameOffset;
                _Depth--;
                current = aggregate;
            }
        }

        private RespReplyStatusEnum ReadLine(ref RespReplyInput input, int contentStart, out int cr)
        {
            cr = -1;
            int available = input.Length - contentStart;
            if (available <= 0) return RespReplyStatusEnum.Incomplete;

            int scan = available > _MaxLineLength ? _MaxLineLength + 1 : available;
            int found = input.IndexOfLineBreak(contentStart, scan);
            if (found < 0)
            {
                if (available > _MaxLineLength) return Fail(RespReplyErrorEnum.LineTooLong, contentStart - 1);
                return RespReplyStatusEnum.Incomplete;
            }

            if (input.At(found) == (byte)'\n') return Fail(RespReplyErrorEnum.InvalidLine, found);
            if (found + 1 >= input.Length) return RespReplyStatusEnum.Incomplete;
            if (input.At(found + 1) != (byte)'\n') return Fail(RespReplyErrorEnum.InvalidLine, found);
            cr = found;
            return RespReplyStatusEnum.Complete;
        }

        private bool TryParseLength(ref RespReplyInput input, int start, int length, out long value)
        {
            value = 0;
            if (length > 20) return false;
            return RespWire.TryParseInteger(input.Slice(start, length, ref _Scratch), out value);
        }

        private int AddToken(RespDataType type, byte prefix, int frameOffset, int frameLength, int valueOffset, int valueLength)
        {
            if (_TokenCount == _Tokens.Length) Array.Resize(ref _Tokens, _Tokens.Length * 2);
            int index = _TokenCount++;
            RespReplyToken token = new RespReplyToken();
            token.Type = type;
            token.Prefix = prefix;
            token.Depth = _Depth;
            token.FrameOffset = frameOffset;
            token.FrameLength = frameLength;
            token.ValueOffset = valueOffset;
            token.ValueLength = valueLength;
            _Tokens[index] = token;
            if (type != RespDataType.Attribute) _AttributePending = false;
            return index;
        }

        private void PushFrame(int token, long remaining, bool streamed, bool streamedString, bool pairs)
        {
            if (_Depth == _Frames.Length) Array.Resize(ref _Frames, _Frames.Length * 2);
            RespReplyFrame frame = new RespReplyFrame();
            frame.Token = token;
            frame.Remaining = remaining;
            frame.Streamed = streamed && !streamedString;
            frame.StreamedString = streamedString;
            frame.Pairs = pairs;
            _Frames[_Depth++] = frame;
        }

        private RespReplyStatusEnum Fail(RespReplyErrorEnum kind, int offset)
        {
            _Error = kind;
            _ErrorOffset = offset;
            _InReply = false;
            _Root = -1;
            return RespReplyStatusEnum.Error;
        }

        private RespReplyValue BuildTree(ref RespReplyInput input)
        {
            int index = 0;
            return BuildValue(ref input, ref index);
        }

        private RespReplyValue BuildValue(ref RespReplyInput input, ref int index)
        {
            RespReplyValue attributes = null;
            while (index < _TokenCount && _Tokens[index].Type == RespDataType.Attribute)
            {
                RespReplyValue attribute = BuildNode(ref input, ref index);
                if (attributes == null) attributes = attribute;
                else attributes.Elements.AddRange(attribute.Elements);
            }

            RespReplyValue value = BuildNode(ref input, ref index);
            value.Attributes = attributes;
            return value;
        }

        private RespReplyValue BuildNode(ref RespReplyInput input, ref int index)
        {
            RespReplyToken token = _Tokens[index++];
            RespReplyValue value = new RespReplyValue();
            value.Type = token.Type;
            value.IsNull = token.IsNull;
            value.IsStreamed = token.IsStreamed;
            if (token.IsNull) return value;

            if (token.IsAggregate)
            {
                int count = (token.Type == RespDataType.Map || token.Type == RespDataType.Attribute) ? token.Count * 2 : token.Count;
                value.Elements = new List<RespReplyValue>(Math.Min(count, 1024));
                for (int i = 0; i < count; i++) value.Elements.Add(BuildValue(ref input, ref index));
                return value;
            }

            if (token.IsStreamed)
            {
                byte[] joined = token.ValueLength == 0 ? Array.Empty<byte>() : new byte[token.ValueLength];
                int at = 0;
                for (int i = 0; i < token.Count; i++)
                {
                    RespReplyToken chunk = _Tokens[index++];
                    input.CopyTo(chunk.ValueOffset, new Span<byte>(joined, at, chunk.ValueLength));
                    at += chunk.ValueLength;
                }

                value.Bytes = joined;
                return value;
            }

            switch (token.Type)
            {
                case RespDataType.Null:
                    return value;
                case RespDataType.Boolean:
                    value.Integer = token.Integer;
                    value.Boolean = token.Integer == 1;
                    return value;
                case RespDataType.Integer:
                    value.Integer = token.Integer;
                    break;
                case RespDataType.VerbatimString:
                    Span<byte> format = stackalloc byte[3];
                    input.CopyTo(token.ValueOffset - 4, format);
                    value.Format = Encoding.Latin1.GetString(format);
                    break;
            }

            byte[] bytes = token.ValueLength == 0 ? Array.Empty<byte>() : new byte[token.ValueLength];
            input.CopyTo(token.ValueOffset, bytes);
            value.Bytes = bytes;
            if (token.Type == RespDataType.Double)
            {
                TryParseDouble(bytes, out double parsed);
                value.Double = parsed;
            }

            return value;
        }

        private static bool TryParseDouble(ReadOnlySpan<byte> text, out double value)
        {
            value = 0;
            if (text.SequenceEqual("inf"u8) || text.SequenceEqual("+inf"u8))
            {
                value = Double.PositiveInfinity;
                return true;
            }

            if (text.SequenceEqual("-inf"u8))
            {
                value = Double.NegativeInfinity;
                return true;
            }

            if (text.SequenceEqual("nan"u8) || text.SequenceEqual("-nan"u8))
            {
                value = Double.NaN;
                return true;
            }

            if (text.Length == 0) return false;
            for (int i = 0; i < text.Length; i++)
            {
                byte b = text[i];
                bool ok = (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'.' || b == (byte)'-' || b == (byte)'+' || b == (byte)'e' || b == (byte)'E';
                if (!ok) return false;
            }

            return Double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out value);
        }

        private static bool IsBigNumber(ReadOnlySpan<byte> text)
        {
            int i = 0;
            if (text.Length > 0 && (text[0] == (byte)'-' || text[0] == (byte)'+')) i = 1;
            if (i >= text.Length) return false;
            for (; i < text.Length; i++)
            {
                if (text[i] < (byte)'0' || text[i] > (byte)'9') return false;
            }

            return true;
        }

        #endregion

    }
}
