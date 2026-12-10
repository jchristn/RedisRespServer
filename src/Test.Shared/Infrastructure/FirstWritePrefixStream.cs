namespace Test.Shared.Infrastructure
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Wraps a stream and puts given bytes in front of the first write, in the same write: used to send a PROXY
    /// header and a TLS ClientHello in one segment.
    /// </summary>
    public sealed class FirstWritePrefixStream : Stream
    {

        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead
        {
            get { return true; }
        }

        /// <inheritdoc />
        public override bool CanSeek
        {
            get { return false; }
        }

        /// <inheritdoc />
        public override bool CanWrite
        {
            get { return true; }
        }

        /// <inheritdoc />
        public override long Length
        {
            get { throw new NotSupportedException(); }
        }

        /// <inheritdoc />
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        #endregion


        #region Private-Members

        private readonly Stream _Inner;
        private byte[] _Prefix;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Wraps a stream.
        /// </summary>
        /// <param name="inner">The stream.</param>
        /// <param name="prefix">The bytes to put before the first write.</param>
        public FirstWritePrefixStream(Stream inner, byte[] prefix)
        {
            _Inner = inner;
            _Prefix = prefix;
        }

        #endregion


        #region Public-Methods

        /// <inheritdoc />
        public override void Flush()
        {
            _Inner.Flush();
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return _Inner.Read(buffer, offset, count);
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _Inner.ReadAsync(buffer, offset, count, cancellationToken);
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return _Inner.ReadAsync(buffer, cancellationToken);
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            byte[] combined = Combine(new ReadOnlySpan<byte>(buffer, offset, count));
            if (combined != null) _Inner.Write(combined, 0, combined.Length);
            else _Inner.Write(buffer, offset, count);
        }

        /// <inheritdoc />
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(new ReadOnlyMemory<byte>(buffer, offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            byte[] combined = Combine(buffer.Span);
            if (combined != null) return _Inner.WriteAsync(combined, cancellationToken);
            return _Inner.WriteAsync(buffer, cancellationToken);
        }

        #endregion


        #region Private-Methods

        private byte[] Combine(ReadOnlySpan<byte> data)
        {
            byte[] prefix = _Prefix;
            if (prefix == null) return null;
            _Prefix = null;
            byte[] combined = new byte[prefix.Length + data.Length];
            prefix.CopyTo(combined, 0);
            data.CopyTo(new Span<byte>(combined, prefix.Length, data.Length));
            return combined;
        }

        #endregion

    }
}
