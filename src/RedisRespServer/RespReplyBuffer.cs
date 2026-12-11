namespace RedisResp
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.Buffers.Text;
    using System.IO;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Builds RESP replies for one connection in a pooled buffer and writes them in order, with large bulk values
    /// written straight from the caller's memory.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Typical use: append the replies to a batch of requests, then call <see cref="FlushAsync"/> from
    /// <see cref="RespListener.RequestsParsed"/>, writing to <see cref="ClientInfo.Stream"/>.
    /// </para>
    /// <para>
    /// <see cref="AppendBulk(ReadOnlyMemory{byte})"/> (and the <c>byte[]</c> overload) copies a value shorter than
    /// <see cref="DirectWriteThreshold"/> into the buffer. A longer value is not copied: the buffer keeps a reference and
    /// the flush writes it from the caller's memory, in order with the other replies. Such a value must not change
    /// until the next <see cref="Flush"/>, <see cref="FlushAsync"/>, or <see cref="Clear"/>: store values immutably
    /// (replace the array instead of changing it in place), or append a copy.
    /// </para>
    /// <para>
    /// The buffer is an <see cref="IBufferWriter{T}"/>, so a serializer can write into it directly, and
    /// <see cref="BeginBulk"/> opens a bulk string whose length is written when the scope is disposed, so a serializer
    /// such as <c>Utf8JsonWriter</c> can write a bulk payload with no intermediate array. The bytes written are exposed
    /// as <see cref="WrittenSequence"/> (and, when no value is held by reference, <see cref="WrittenSpan"/> and
    /// <see cref="WrittenMemory"/>), and can be copied out or flushed synchronously.
    /// </para>
    /// <para>
    /// The RESP3 writers (<see cref="AppendMapHeader"/>, <see cref="AppendSetHeader"/>, <see cref="AppendPushHeader"/>,
    /// <see cref="AppendAttributeHeader"/>, <see cref="AppendDouble"/>, <see cref="AppendBoolean"/>,
    /// <see cref="AppendNull"/>, <see cref="AppendNullArray"/>, <see cref="AppendBigNumber"/>,
    /// <see cref="AppendVerbatim"/>) follow <see cref="Protocol"/>: with <see cref="RespVersionEnum.RESP2"/> they write
    /// the RESP2 encoding Redis sends for the same reply. The other methods write the same bytes in both protocols.
    /// </para>
    /// <para>After warm-up, appending and flushing replies allocates nothing.</para>
    /// <para>Not thread-safe: use one per connection.</para>
    /// </remarks>
    public sealed class RespReplyBuffer : IDisposable, IBufferWriter<byte>
    {

        #region Public-Members

        /// <summary>
        /// Bulk values of at least this many bytes, appended as memory or an array, are held by reference and written
        /// straight from the caller's memory at flush. Below it, an extra write costs more than the copy.
        /// </summary>
        public const int DirectWriteThreshold = 65536;

        /// <summary>
        /// Gets the number of bytes appended and not yet flushed, values held by reference included.
        /// </summary>
        public int Length
        {
            get { return _Length + _ReferencedBytes; }
        }

        /// <summary>
        /// Gets whether the buffer holds a value by reference (see <see cref="DirectWriteThreshold"/>), so the written
        /// bytes are not contiguous: read them with <see cref="WrittenSequence"/> or <see cref="CopyTo"/>.
        /// </summary>
        public bool HasReferences
        {
            get { return _References != null && _References.Count > 0; }
        }

        /// <summary>
        /// Gets the bytes appended and not yet flushed as a sequence, values held by reference included; while a bulk
        /// scope from <see cref="BeginBulk"/> is open, the replies completed before it. Valid until the next call that
        /// appends, flushes, clears, or disposes.
        /// </summary>
        public ReadOnlySequence<byte> WrittenSequence
        {
            get
            {
                if (_Buffer == null) return ReadOnlySequence<byte>.Empty;
                int end = _State == StateBulk ? _BulkStart : _Length;
                if (!HasReferences) return new ReadOnlySequence<byte>(_Buffer, 0, end);

                RespReplySequenceSegment first = null;
                RespReplySequenceSegment last = null;
                int start = 0;
                foreach (RespReplyReference reference in _References)
                {
                    if (reference.Position > start) AddSegment(ref first, ref last, new ReadOnlyMemory<byte>(_Buffer, start, reference.Position - start));
                    AddSegment(ref first, ref last, reference.Value);
                    start = reference.Position;
                }

                if (end > start) AddSegment(ref first, ref last, new ReadOnlyMemory<byte>(_Buffer, start, end - start));
                return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
            }
        }

        /// <summary>
        /// Gets or sets the protocol the logical writers encode for. <see cref="RespVersionEnum.RESP3"/> writes the RESP3
        /// types. <see cref="RespVersionEnum.RESP2"/> (the default) writes the RESP2 equivalents Redis sends: a map as an
        /// array of keys and values, a set or push as an array, a double or big number as a bulk string, a boolean as
        /// the integer 1 or 0, null as <c>$-1</c>, a null aggregate as <c>*-1</c>, a verbatim string as a bulk string of
        /// its value, and no attributes. Set it to the connection's protocol after <c>HELLO</c>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is not RESP2 or RESP3.</exception>
        public RespVersionEnum Protocol
        {
            get { return _Protocol; }
            set
            {
                if (value != RespVersionEnum.RESP2 && value != RespVersionEnum.RESP3) throw new ArgumentOutOfRangeException(nameof(Protocol));
                _Protocol = value;
            }
        }

        /// <summary>
        /// Gets the bytes appended and not yet flushed; while a bulk scope from <see cref="BeginBulk"/> is open, the
        /// replies completed before it. Valid until the next call that appends, flushes, clears, or disposes.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when a value is held by reference
        /// (<see cref="HasReferences"/>): use <see cref="WrittenSequence"/>.</exception>
        public ReadOnlyMemory<byte> WrittenMemory
        {
            get
            {
                if (_Buffer == null) return ReadOnlyMemory<byte>.Empty;
                if (HasReferences) ThrowReferenced();
                return new ReadOnlyMemory<byte>(_Buffer, 0, _State == StateBulk ? _BulkStart : _Length);
            }
        }

        /// <summary>
        /// Gets the bytes appended and not yet flushed, as <see cref="WrittenMemory"/> does.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when a value is held by reference
        /// (<see cref="HasReferences"/>): use <see cref="WrittenSequence"/>.</exception>
        public ReadOnlySpan<byte> WrittenSpan
        {
            get
            {
                if (_Buffer == null) return ReadOnlySpan<byte>.Empty;
                if (HasReferences) ThrowReferenced();
                return new ReadOnlySpan<byte>(_Buffer, 0, _State == StateBulk ? _BulkStart : _Length);
            }
        }

        #endregion


        #region Private-Members

        private const int RetainedBytes = 65536;
        private const int BulkHeaderReserve = 13;
        private const int MinimumSpan = 256;
        private const int StateOpen = 0;
        private const int StateBulk = 1;
        private const int StateDisposed = 2;

        private static readonly byte[] _CrLf = new byte[] { (byte)'\r', (byte)'\n' };
        private static readonly byte[] _NullBulk = Encoding.ASCII.GetBytes("$-1\r\n");
        private static readonly byte[] _NullArray = Encoding.ASCII.GetBytes("*-1\r\n");
        private static readonly byte[] _Resp3Null = Encoding.ASCII.GetBytes("_\r\n");
        private static readonly byte[] _True = Encoding.ASCII.GetBytes("#t\r\n");
        private static readonly byte[] _False = Encoding.ASCII.GetBytes("#f\r\n");
        private static readonly byte[] _One = Encoding.ASCII.GetBytes(":1\r\n");
        private static readonly byte[] _Zero = Encoding.ASCII.GetBytes(":0\r\n");

        private readonly int _InitialCapacity;
        private byte[] _Buffer;
        private int _Length = 0;
        private int _State = StateOpen;
        private int _BulkStart = 0;
        private RespBulkScope _Scope = null;
        private RespVersionEnum _Protocol = RespVersionEnum.RESP2;
        private List<RespReplyReference> _References = null;
        private int _ReferencedBytes = 0;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new reply buffer.
        /// </summary>
        /// <param name="initialCapacity">The initial size of the pooled buffer, in bytes. Default 16384.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when initialCapacity is below 16.</exception>
        public RespReplyBuffer(int initialCapacity = 16384)
        {
            if (initialCapacity < 16) throw new ArgumentOutOfRangeException(nameof(initialCapacity), "initialCapacity must be at least 16.");
            _InitialCapacity = initialCapacity;
            _Buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Appends a simple string reply: <c>+value\r\n</c>, encoded as UTF-8.
        /// </summary>
        /// <param name="value">The text; it must not contain CR or LF.</param>
        /// <exception cref="ArgumentNullException">Thrown when value is null.</exception>
        /// <exception cref="ArgumentException">Thrown when value contains CR or LF.</exception>
        public void AppendSimpleString(string value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            AppendLine((byte)'+', value);
        }

        /// <summary>
        /// Appends a simple string reply from UTF-8 bytes: <c>+value\r\n</c>.
        /// </summary>
        /// <param name="value">The bytes; they must not contain CR or LF.</param>
        /// <exception cref="ArgumentException">Thrown when value contains CR or LF.</exception>
        public void AppendSimpleString(ReadOnlySpan<byte> value)
        {
            AppendLine((byte)'+', value);
        }

        /// <summary>
        /// Appends an error reply: <c>-message\r\n</c>, encoded as UTF-8. The message is written as given, so include the
        /// error code, for example <c>ERR unknown command</c>.
        /// </summary>
        /// <param name="message">The error text; it must not contain CR or LF.</param>
        /// <exception cref="ArgumentNullException">Thrown when message is null.</exception>
        /// <exception cref="ArgumentException">Thrown when message contains CR or LF.</exception>
        public void AppendError(string message)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            AppendLine((byte)'-', message);
        }

        /// <summary>
        /// Appends an error reply from UTF-8 bytes: <c>-message\r\n</c>. Include the error code, for example
        /// <c>ERR unknown command</c>.
        /// </summary>
        /// <param name="message">The bytes; they must not contain CR or LF.</param>
        /// <exception cref="ArgumentException">Thrown when message contains CR or LF.</exception>
        public void AppendError(ReadOnlySpan<byte> message)
        {
            AppendLine((byte)'-', message);
        }

        /// <summary>
        /// Appends an integer reply: <c>:value\r\n</c>.
        /// </summary>
        /// <param name="value">The value.</param>
        public void AppendInteger(long value)
        {
            AppendNumberLine((byte)':', value);
        }

        /// <summary>
        /// Appends a bulk string reply: <c>$length\r\n</c>, the bytes, <c>\r\n</c>.
        /// </summary>
        /// <param name="value">The bytes.</param>
        public void AppendBulk(ReadOnlySpan<byte> value)
        {
            EnsureWritable();
            AppendBulkCore(value);
        }

        /// <summary>
        /// Appends a bulk string reply from memory the caller keeps: copied when shorter than
        /// <see cref="DirectWriteThreshold"/>, otherwise held by reference and written from <paramref name="value"/> at
        /// flush, in order with the other replies.
        /// </summary>
        /// <param name="value">The bytes. A value held by reference must not change until the next flush or clear.</param>
        public void AppendBulk(ReadOnlyMemory<byte> value)
        {
            EnsureWritable();
            if (value.Length < DirectWriteThreshold)
            {
                AppendBulkCore(value.Span);
                return;
            }

            AppendNumberLine((byte)'$', value.Length);
            if (_References == null) _References = new List<RespReplyReference>();
            _References.Add(new RespReplyReference(_Length, value));
            _ReferencedBytes = checked(_ReferencedBytes + value.Length);
            EnsureCapacity(2);
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        /// <summary>
        /// Appends a bulk string reply from an array the caller keeps, as <see cref="AppendBulk(ReadOnlyMemory{byte})"/>
        /// does: copied when shorter than <see cref="DirectWriteThreshold"/>, otherwise held by reference.
        /// </summary>
        /// <param name="value">The bytes. An array held by reference must not change until the next flush or clear.</param>
        /// <exception cref="ArgumentNullException">Thrown when value is null.</exception>
        public void AppendBulk(byte[] value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            AppendBulk(new ReadOnlyMemory<byte>(value));
        }

        /// <summary>
        /// Appends a null bulk string reply: <c>$-1\r\n</c>, in both protocols. For the null reply of the connection's
        /// protocol, use <see cref="AppendNull"/>.
        /// </summary>
        public void AppendNullBulk()
        {
            AppendRaw(_NullBulk);
        }

        /// <summary>
        /// Appends an array header: <c>*count\r\n</c>. Append the elements after it. A count of -1 is the null array.
        /// </summary>
        /// <param name="count">The number of elements, or -1.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when count is below -1.</exception>
        public void AppendArrayHeader(int count)
        {
            if (count < -1) throw new ArgumentOutOfRangeException(nameof(count));
            AppendNumberLine((byte)'*', count);
        }

        /// <summary>
        /// Appends a map header: RESP3 <c>%count\r\n</c>; RESP2 an array header of twice the count. Append each key,
        /// then its value, after it.
        /// </summary>
        /// <param name="count">The number of key and value pairs.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when count is negative.</exception>
        public void AppendMapHeader(int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (_Protocol == RespVersionEnum.RESP3) AppendNumberLine((byte)'%', count);
            else AppendNumberLine((byte)'*', 2L * count);
        }

        /// <summary>
        /// Appends a set header: RESP3 <c>~count\r\n</c>; RESP2 <c>*count\r\n</c>. Append the elements after it.
        /// </summary>
        /// <param name="count">The number of elements.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when count is negative.</exception>
        public void AppendSetHeader(int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            AppendNumberLine(_Protocol == RespVersionEnum.RESP3 ? (byte)'~' : (byte)'*', count);
        }

        /// <summary>
        /// Appends a push header: RESP3 <c>&gt;count\r\n</c>; RESP2 <c>*count\r\n</c>, as Redis sends pub/sub messages to
        /// a RESP2 client. Append the elements after it.
        /// </summary>
        /// <param name="count">The number of elements.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when count is negative.</exception>
        public void AppendPushHeader(int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            AppendNumberLine(_Protocol == RespVersionEnum.RESP3 ? (byte)'>' : (byte)'*', count);
        }

        /// <summary>
        /// Appends an attribute header in RESP3: <c>|count\r\n</c>, to be followed by count key and value pairs and then
        /// the reply they describe. RESP2 has no attributes: nothing is written, the method returns false, and the
        /// caller must skip the pairs and write only the reply.
        /// </summary>
        /// <param name="count">The number of key and value pairs.</param>
        /// <returns>True when the header was written (RESP3); false in RESP2.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when count is negative.</exception>
        public bool AppendAttributeHeader(int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            EnsureWritable();
            if (_Protocol != RespVersionEnum.RESP3) return false;
            AppendNumberLine((byte)'|', count);
            return true;
        }

        /// <summary>
        /// Appends a double reply: RESP3 <c>,text\r\n</c>; RESP2 a bulk string of the same text. The text is Redis's:
        /// <c>inf</c>, <c>-inf</c>, <c>nan</c>, <c>0</c>, <c>-0</c>, integral values as integers, and otherwise the
        /// digits of Redis's Grisu2 conversion with its layout (for example <c>1.5</c>, <c>0.000001</c>, <c>1e-7</c>,
        /// <c>1.5e+300</c>).
        /// </summary>
        /// <param name="value">The value.</param>
        public void AppendDouble(double value)
        {
            EnsureWritable();
            Span<byte> text = stackalloc byte[RespDoubleFormatter.MaxLength];
            int length = RespDoubleFormatter.Format(value, text);
            if (_Protocol != RespVersionEnum.RESP3)
            {
                AppendBulkCore(text.Slice(0, length));
                return;
            }

            EnsureCapacity(length + 3);
            _Buffer[_Length++] = (byte)',';
            text.Slice(0, length).CopyTo(new Span<byte>(_Buffer, _Length, length));
            _Length += length;
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        /// <summary>
        /// Appends a boolean reply: RESP3 <c>#t\r\n</c> or <c>#f\r\n</c>; RESP2 <c>:1\r\n</c> or <c>:0\r\n</c>.
        /// </summary>
        /// <param name="value">The value.</param>
        public void AppendBoolean(bool value)
        {
            if (_Protocol == RespVersionEnum.RESP3) AppendRaw(value ? _True : _False);
            else AppendRaw(value ? _One : _Zero);
        }

        /// <summary>
        /// Appends a null reply: RESP3 <c>_\r\n</c>; RESP2 the null bulk string <c>$-1\r\n</c>.
        /// </summary>
        public void AppendNull()
        {
            AppendRaw(_Protocol == RespVersionEnum.RESP3 ? _Resp3Null : _NullBulk);
        }

        /// <summary>
        /// Appends a null aggregate, as Redis does for a missing array (for example a <c>BLPOP</c> timeout): RESP3
        /// <c>_\r\n</c>; RESP2 the null array <c>*-1\r\n</c>.
        /// </summary>
        public void AppendNullArray()
        {
            AppendRaw(_Protocol == RespVersionEnum.RESP3 ? _Resp3Null : _NullArray);
        }

        /// <summary>
        /// Appends a big number reply: RESP3 <c>(digits\r\n</c>; RESP2 a bulk string of the digits.
        /// </summary>
        /// <param name="digits">The number as ASCII text, for example <c>3492890328409238509324850943850943825024385</c>.</param>
        /// <exception cref="ArgumentException">Thrown when digits is empty or contains CR or LF.</exception>
        public void AppendBigNumber(ReadOnlySpan<byte> digits)
        {
            if (digits.Length == 0) throw new ArgumentException("The number must not be empty.", nameof(digits));
            if (_Protocol == RespVersionEnum.RESP3)
            {
                AppendLine((byte)'(', digits);
                return;
            }

            if (digits.IndexOfAny((byte)'\r', (byte)'\n') >= 0) throw new ArgumentException("The text must not contain CR or LF.", nameof(digits));
            AppendBulk(digits);
        }

        /// <summary>
        /// Appends a verbatim string reply: RESP3 <c>=length\r\nfmt:value\r\n</c>, where length counts the format, the
        /// colon, and the value; RESP2 a bulk string of the value only.
        /// </summary>
        /// <param name="format">The three-byte format, for example <c>txt</c> or <c>mkd</c>.</param>
        /// <param name="value">The bytes.</param>
        /// <exception cref="ArgumentException">Thrown when format is not three bytes or contains CR, LF, or a colon.</exception>
        public void AppendVerbatim(ReadOnlySpan<byte> format, ReadOnlySpan<byte> value)
        {
            if (format.Length != 3) throw new ArgumentException("The format must be three bytes.", nameof(format));
            if (format.IndexOfAny((byte)'\r', (byte)'\n', (byte)':') >= 0) throw new ArgumentException("The format must not contain CR, LF, or a colon.", nameof(format));
            EnsureWritable();
            if (_Protocol != RespVersionEnum.RESP3)
            {
                AppendBulkCore(value);
                return;
            }

            AppendNumberLine((byte)'=', value.Length + 4L);
            EnsureCapacity(value.Length + 6);
            format.CopyTo(new Span<byte>(_Buffer, _Length, 3));
            _Length += 3;
            _Buffer[_Length++] = (byte)':';
            value.CopyTo(new Span<byte>(_Buffer, _Length, value.Length));
            _Length += value.Length;
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        /// <summary>
        /// Opens a bulk string whose length is not known yet. Write the payload through the returned scope, which is an
        /// <see cref="IBufferWriter{T}"/> (for example <c>new Utf8JsonWriter(scope)</c>), then dispose it: that writes
        /// <c>$length\r\n</c> before the payload and <c>\r\n</c> after it. Until then, the buffer's own writers throw
        /// <see cref="InvalidOperationException"/>; <see cref="Clear"/> abandons the bulk with everything else.
        /// </summary>
        /// <returns>The scope. The buffer reuses one instance, so do not keep it after disposing it.</returns>
        /// <exception cref="ObjectDisposedException">Thrown when the buffer is disposed.</exception>
        /// <exception cref="InvalidOperationException">Thrown when a bulk scope is already open.</exception>
        public RespBulkScope BeginBulk()
        {
            EnsureWritable();
            EnsureCapacity(BulkHeaderReserve + MinimumSpan);
            _BulkStart = _Length;
            _Length += BulkHeaderReserve;
            _State = StateBulk;
            if (_Scope == null) _Scope = new RespBulkScope(this);
            _Scope.Activate();
            return _Scope;
        }

        /// <summary>
        /// Returns a span to write raw reply bytes into, at least <paramref name="sizeHint"/> bytes long (at least 256
        /// bytes when sizeHint is 0). Report what was written with <see cref="Advance"/>.
        /// </summary>
        /// <param name="sizeHint">The minimum length wanted.</param>
        /// <returns>The writable span.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when sizeHint is negative.</exception>
        /// <exception cref="InvalidOperationException">Thrown when a bulk scope is open.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the buffer is disposed.</exception>
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureWritable();
            return GetSpanCore(sizeHint);
        }

        /// <summary>
        /// Returns memory to write raw reply bytes into, at least <paramref name="sizeHint"/> bytes long (at least 256
        /// bytes when sizeHint is 0). Report what was written with <see cref="Advance"/>.
        /// </summary>
        /// <param name="sizeHint">The minimum length wanted.</param>
        /// <returns>The writable memory.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when sizeHint is negative.</exception>
        /// <exception cref="InvalidOperationException">Thrown when a bulk scope is open.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the buffer is disposed.</exception>
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureWritable();
            return GetMemoryCore(sizeHint);
        }

        /// <summary>
        /// Reports bytes written into the span or memory from <see cref="GetSpan"/> or <see cref="GetMemory"/>.
        /// </summary>
        /// <param name="count">The bytes written.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when count is negative or past the end of the buffer.</exception>
        /// <exception cref="InvalidOperationException">Thrown when a bulk scope is open.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the buffer is disposed.</exception>
        public void Advance(int count)
        {
            EnsureWritable();
            AdvanceCore(count);
        }

        /// <summary>
        /// Appends bytes as they are, for replies the other methods do not cover (pre-encoded replies).
        /// </summary>
        /// <param name="bytes">The bytes.</param>
        public void AppendRaw(ReadOnlySpan<byte> bytes)
        {
            EnsureWritable();
            if (bytes.Length == 0) return;
            EnsureCapacity(bytes.Length);
            bytes.CopyTo(new Span<byte>(_Buffer, _Length, bytes.Length));
            _Length += bytes.Length;
        }

        /// <summary>
        /// Copies the bytes appended and not yet flushed (<see cref="WrittenSpan"/>) to a caller's buffer. The reply
        /// buffer is not cleared.
        /// </summary>
        /// <param name="destination">The destination; at least <see cref="Length"/> bytes.</param>
        /// <exception cref="ArgumentException">Thrown when destination is too short.</exception>
        public void CopyTo(Span<byte> destination)
        {
            if (!TryCopyTo(destination)) throw new ArgumentException("The destination is shorter than the bytes written.", nameof(destination));
        }

        /// <summary>
        /// Copies the bytes appended and not yet flushed (<see cref="WrittenSpan"/>) to a caller's buffer when it is long
        /// enough. The reply buffer is not cleared.
        /// </summary>
        /// <param name="destination">The destination.</param>
        /// <returns>True when the bytes were copied; false when destination is too short.</returns>
        public bool TryCopyTo(Span<byte> destination)
        {
            if (!HasReferences) return WrittenSpan.TryCopyTo(destination);

            ReadOnlySequence<byte> written = WrittenSequence;
            if (written.Length > destination.Length) return false;
            written.CopyTo(destination);
            return true;
        }

        /// <summary>
        /// Discards the bytes appended and not yet flushed, and an open bulk scope.
        /// </summary>
        public void Clear()
        {
            _Length = 0;
            ClearReferences();
            if (_State == StateBulk)
            {
                _State = StateOpen;
                _Scope.Deactivate();
            }
        }

        /// <summary>
        /// Writes the bytes appended to the stream in one synchronous write, then clears the buffer. A buffer that grew
        /// above 64 KiB is returned to the pool.
        /// </summary>
        /// <param name="stream">The stream.</param>
        /// <exception cref="ArgumentNullException">Thrown when stream is null.</exception>
        /// <exception cref="InvalidOperationException">Thrown when a bulk scope is open.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the buffer is disposed.</exception>
        public void Flush(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            EnsureWritable();
            if (_Length == 0) return;

            if (HasReferences)
            {
                int start = 0;
                foreach (RespReplyReference reference in _References)
                {
                    if (reference.Position > start) stream.Write(_Buffer, start, reference.Position - start);
                    stream.Write(reference.Value.Span);
                    start = reference.Position;
                }

                if (_Length > start) stream.Write(_Buffer, start, _Length - start);
                ClearReferences();
            }
            else
            {
                stream.Write(_Buffer, 0, _Length);
            }

            _Length = 0;
            ShrinkIfLarge();
        }

        /// <summary>
        /// Writes the bytes appended to the stream in one write, then clears the buffer. A buffer that grew above 64 KiB
        /// is returned to the pool.
        /// </summary>
        /// <param name="stream">The stream, normally <see cref="ClientInfo.Stream"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that completes when the bytes are written.</returns>
        /// <exception cref="ArgumentNullException">Thrown when stream is null.</exception>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        public async ValueTask FlushAsync(Stream stream, CancellationToken token = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            EnsureWritable();
            if (_Length == 0) return;

            if (HasReferences)
            {
                int start = 0;
                foreach (RespReplyReference reference in _References)
                {
                    if (reference.Position > start) await stream.WriteAsync(new ReadOnlyMemory<byte>(_Buffer, start, reference.Position - start), token).ConfigureAwait(false);
                    await stream.WriteAsync(reference.Value, token).ConfigureAwait(false);
                    start = reference.Position;
                }

                if (_Length > start) await stream.WriteAsync(new ReadOnlyMemory<byte>(_Buffer, start, _Length - start), token).ConfigureAwait(false);
                ClearReferences();
            }
            else
            {
                await stream.WriteAsync(new ReadOnlyMemory<byte>(_Buffer, 0, _Length), token).ConfigureAwait(false);
            }

            _Length = 0;
            ShrinkIfLarge();
        }

        /// <summary>
        /// Returns the buffer to the pool. The instance cannot be used afterwards.
        /// </summary>
        public void Dispose()
        {
            if (_State == StateDisposed) return;
            if (_State == StateBulk) _Scope.Deactivate();
            _State = StateDisposed;
            byte[] buffer = _Buffer;
            _Buffer = null;
            _Length = 0;
            ClearReferences();
            if (buffer != null) ArrayPool<byte>.Shared.Return(buffer);
        }

        /// <summary>
        /// Returns a span for the open bulk scope.
        /// </summary>
        /// <param name="sizeHint">The minimum length wanted.</param>
        /// <returns>The writable span.</returns>
        internal Span<byte> BulkGetSpan(int sizeHint)
        {
            return GetSpanCore(sizeHint);
        }

        /// <summary>
        /// Returns memory for the open bulk scope.
        /// </summary>
        /// <param name="sizeHint">The minimum length wanted.</param>
        /// <returns>The writable memory.</returns>
        internal Memory<byte> BulkGetMemory(int sizeHint)
        {
            return GetMemoryCore(sizeHint);
        }

        /// <summary>
        /// Reports bytes written through the open bulk scope.
        /// </summary>
        /// <param name="count">The bytes written.</param>
        internal void BulkAdvance(int count)
        {
            AdvanceCore(count);
        }

        /// <summary>
        /// Gets the payload bytes written through the open bulk scope.
        /// </summary>
        /// <returns>The payload length.</returns>
        internal int BulkLength()
        {
            return _Length - _BulkStart - BulkHeaderReserve;
        }

        /// <summary>
        /// Closes the open bulk scope: writes the length line in front of the payload, moving the payload back when the
        /// line is shorter than the room reserved for it, and the CRLF after it.
        /// </summary>
        internal void EndBulk()
        {
            int payloadStart = _BulkStart + BulkHeaderReserve;
            int payload = _Length - payloadStart;
            Span<byte> header = stackalloc byte[BulkHeaderReserve];
            header[0] = (byte)'$';
            Utf8Formatter.TryFormat(payload, header.Slice(1), out int digits);
            header[digits + 1] = (byte)'\r';
            header[digits + 2] = (byte)'\n';
            int headerLength = digits + 3;
            int shift = BulkHeaderReserve - headerLength;
            if (shift > 0 && payload > 0)
            {
                new Span<byte>(_Buffer, payloadStart, payload).CopyTo(new Span<byte>(_Buffer, payloadStart - shift, payload));
            }

            header.Slice(0, headerLength).CopyTo(new Span<byte>(_Buffer, _BulkStart, headerLength));
            _Length -= shift;
            _State = StateOpen;
            EnsureCapacity(2);
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        #endregion


        #region Private-Methods

        private void AppendLine(byte prefix, string text)
        {
            EnsureWritable();
            if (text.IndexOf('\r') >= 0 || text.IndexOf('\n') >= 0) throw new ArgumentException("The text must not contain CR or LF.");
            int max = Encoding.UTF8.GetMaxByteCount(text.Length) + 3;
            EnsureCapacity(max);
            _Buffer[_Length++] = prefix;
            _Length += Encoding.UTF8.GetBytes(text, 0, text.Length, _Buffer, _Length);
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        private void AppendLine(byte prefix, ReadOnlySpan<byte> text)
        {
            EnsureWritable();
            if (text.IndexOfAny((byte)'\r', (byte)'\n') >= 0) throw new ArgumentException("The text must not contain CR or LF.");
            EnsureCapacity(text.Length + 3);
            _Buffer[_Length++] = prefix;
            text.CopyTo(new Span<byte>(_Buffer, _Length, text.Length));
            _Length += text.Length;
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        private void AppendNumberLine(byte prefix, long value)
        {
            EnsureWritable();
            EnsureCapacity(23);
            _Buffer[_Length++] = prefix;
            Utf8Formatter.TryFormat(value, new Span<byte>(_Buffer, _Length, 20), out int written);
            _Length += written;
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        private void AppendBulkCore(ReadOnlySpan<byte> value)
        {
            EnsureCapacity(value.Length + 15);
            _Buffer[_Length++] = (byte)'$';
            Utf8Formatter.TryFormat(value.Length, new Span<byte>(_Buffer, _Length, 10), out int written);
            _Length += written;
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
            value.CopyTo(new Span<byte>(_Buffer, _Length, value.Length));
            _Length += value.Length;
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        private Span<byte> GetSpanCore(int sizeHint)
        {
            if (sizeHint < 0) throw new ArgumentOutOfRangeException(nameof(sizeHint));
            EnsureCapacity(sizeHint < MinimumSpan ? MinimumSpan : sizeHint);
            return new Span<byte>(_Buffer, _Length, _Buffer.Length - _Length);
        }

        private Memory<byte> GetMemoryCore(int sizeHint)
        {
            if (sizeHint < 0) throw new ArgumentOutOfRangeException(nameof(sizeHint));
            EnsureCapacity(sizeHint < MinimumSpan ? MinimumSpan : sizeHint);
            return new Memory<byte>(_Buffer, _Length, _Buffer.Length - _Length);
        }

        private void AdvanceCore(int count)
        {
            if (count < 0 || count > _Buffer.Length - _Length) throw new ArgumentOutOfRangeException(nameof(count));
            _Length += count;
        }

        private void EnsureCapacity(int extra)
        {
            int needed = _Length + extra;
            if (needed <= _Buffer.Length) return;
            int size = _Buffer.Length * 2;
            while (size < needed) size *= 2;
            byte[] grown = ArrayPool<byte>.Shared.Rent(size);
            Buffer.BlockCopy(_Buffer, 0, grown, 0, _Length);
            ArrayPool<byte>.Shared.Return(_Buffer);
            _Buffer = grown;
        }

        private void ShrinkIfLarge()
        {
            if (_Length == 0 && _Buffer.Length > RetainedBytes && _Buffer.Length > _InitialCapacity)
            {
                ArrayPool<byte>.Shared.Return(_Buffer);
                _Buffer = ArrayPool<byte>.Shared.Rent(_InitialCapacity);
            }
        }

        private void ClearReferences()
        {
            if (_References != null) _References.Clear();
            _ReferencedBytes = 0;
        }

        private static void AddSegment(ref RespReplySequenceSegment first, ref RespReplySequenceSegment last, ReadOnlyMemory<byte> memory)
        {
            if (first == null)
            {
                first = new RespReplySequenceSegment(memory, 0);
                last = first;
                return;
            }

            last = last.Append(memory);
        }

        private static void ThrowReferenced()
        {
            throw new InvalidOperationException("The buffer holds a value by reference, so its bytes are not contiguous: use WrittenSequence or CopyTo.");
        }

        private void EnsureWritable()
        {
            if (_State != StateOpen) ThrowNotWritable();
        }

        private void ThrowNotWritable()
        {
            if (_State == StateDisposed) throw new ObjectDisposedException(nameof(RespReplyBuffer));
            throw new InvalidOperationException("A bulk string from BeginBulk is open: write through its scope and dispose it first.");
        }

        #endregion

    }
}
