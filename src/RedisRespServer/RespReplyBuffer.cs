namespace RedisResp
{
    using System;
    using System.Buffers;
    using System.Buffers.Text;
    using System.IO;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Builds RESP replies for one connection in a pooled buffer and writes them in one send, with large bulk replies
    /// written straight from the caller's bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Typical use: append the replies to a batch of requests, then call <see cref="FlushAsync"/> from
    /// <see cref="RespListener.RequestsParsed"/>, writing to <see cref="ClientInfo.Stream"/>.
    /// </para>
    /// <para>
    /// <see cref="WriteBulkAsync"/> appends a bulk reply below <see cref="DirectWriteThreshold"/>. At or above it, it
    /// appends the length line, flushes the buffer, writes the value to the stream directly (no copy into a reply
    /// buffer), and appends the CRLF for the next flush. The value must not change until the returned task completes:
    /// a host whose stored value can be changed in place by another thread (<c>SETRANGE</c>, <c>APPEND</c>) passes a
    /// copy or holds its lock across the call, and a host that queues output instead of awaiting must copy.
    /// </para>
    /// <para>Not thread-safe: use one per connection.</para>
    /// </remarks>
    public sealed class RespReplyBuffer : IDisposable
    {

        #region Public-Members

        /// <summary>
        /// Bulk replies of at least this many bytes are written straight from the caller's bytes by
        /// <see cref="WriteBulkAsync"/>. Below it, an extra send costs more than the copy.
        /// </summary>
        public const int DirectWriteThreshold = 65536;

        /// <summary>
        /// Gets the number of bytes appended and not yet flushed.
        /// </summary>
        public int Length
        {
            get { return _Length; }
        }

        #endregion


        #region Private-Members

        private const int RetainedBytes = 65536;

        private static readonly byte[] _CrLf = new byte[] { (byte)'\r', (byte)'\n' };
        private static readonly byte[] _NullBulk = Encoding.ASCII.GetBytes("$-1\r\n");

        private readonly int _InitialCapacity;
        private byte[] _Buffer;
        private int _Length = 0;
        private bool _Disposed = false;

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
            AppendNumberLine((byte)'$', value.Length);
            AppendRaw(value);
            AppendRaw(_CrLf);
        }

        /// <summary>
        /// Appends a null bulk string reply: <c>$-1\r\n</c>.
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
        /// Appends bytes as they are, for replies the other methods do not cover (RESP3 types, pre-encoded replies).
        /// </summary>
        /// <param name="bytes">The bytes.</param>
        public void AppendRaw(ReadOnlySpan<byte> bytes)
        {
            EnsureNotDisposed();
            if (bytes.Length == 0) return;
            EnsureCapacity(bytes.Length);
            bytes.CopyTo(new Span<byte>(_Buffer, _Length, bytes.Length));
            _Length += bytes.Length;
        }

        /// <summary>
        /// Discards the bytes appended and not yet flushed.
        /// </summary>
        public void Clear()
        {
            _Length = 0;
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
            EnsureNotDisposed();
            if (_Length == 0) return;

            await stream.WriteAsync(new ReadOnlyMemory<byte>(_Buffer, 0, _Length), token).ConfigureAwait(false);
            _Length = 0;
            ShrinkIfLarge();
        }

        /// <summary>
        /// Adds a bulk string reply: appended below <see cref="DirectWriteThreshold"/>; at or above it, the buffer and
        /// the length line are flushed and the value is written to the stream straight from <paramref name="value"/>.
        /// </summary>
        /// <param name="stream">The stream, normally <see cref="ClientInfo.Stream"/>.</param>
        /// <param name="value">The bytes. They must not change until the returned task completes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that completes when the value is appended or written. Its CRLF goes out with the next flush.</returns>
        /// <exception cref="ArgumentNullException">Thrown when stream is null.</exception>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        public async ValueTask WriteBulkAsync(Stream stream, ReadOnlyMemory<byte> value, CancellationToken token = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            EnsureNotDisposed();

            if (value.Length < DirectWriteThreshold)
            {
                AppendBulk(value.Span);
                return;
            }

            AppendNumberLine((byte)'$', value.Length);
            await stream.WriteAsync(new ReadOnlyMemory<byte>(_Buffer, 0, _Length), token).ConfigureAwait(false);
            _Length = 0;
            await stream.WriteAsync(value, token).ConfigureAwait(false);
            ShrinkIfLarge();
            AppendRaw(_CrLf);
        }

        /// <summary>
        /// Returns the buffer to the pool. The instance cannot be used afterwards.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            byte[] buffer = _Buffer;
            _Buffer = null;
            _Length = 0;
            if (buffer != null) ArrayPool<byte>.Shared.Return(buffer);
        }

        #endregion


        #region Private-Methods

        private void AppendLine(byte prefix, string text)
        {
            EnsureNotDisposed();
            if (text.IndexOf('\r') >= 0 || text.IndexOf('\n') >= 0) throw new ArgumentException("The text must not contain CR or LF.");
            int max = Encoding.UTF8.GetMaxByteCount(text.Length) + 3;
            EnsureCapacity(max);
            _Buffer[_Length++] = prefix;
            _Length += Encoding.UTF8.GetBytes(text, 0, text.Length, _Buffer, _Length);
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        private void AppendNumberLine(byte prefix, long value)
        {
            EnsureNotDisposed();
            EnsureCapacity(23);
            _Buffer[_Length++] = prefix;
            Utf8Formatter.TryFormat(value, new Span<byte>(_Buffer, _Length, 20), out int written);
            _Length += written;
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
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

        private void EnsureNotDisposed()
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(RespReplyBuffer));
        }

        #endregion

    }
}
