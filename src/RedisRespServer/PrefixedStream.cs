namespace RedisResp
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A stream that returns some bytes already read (the start of a TLS ClientHello read past a PROXY protocol header)
    /// before reading the inner stream. Writes go to the inner stream.
    /// </summary>
    internal sealed class PrefixedStream : Stream
    {

        #region Public-Members

        /// <inheritdoc/>
        public override bool CanRead => true;

        /// <inheritdoc/>
        public override bool CanSeek => false;

        /// <inheritdoc/>
        public override bool CanWrite => _Inner.CanWrite;

        /// <inheritdoc/>
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc/>
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        #endregion


        #region Private-Members

        private readonly Stream _Inner;
        private readonly byte[] _Prefix;
        private int _PrefixOffset = 0;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance.
        /// </summary>
        /// <param name="prefix">The bytes to return first.</param>
        /// <param name="inner">The stream to read after them.</param>
        internal PrefixedStream(byte[] prefix, Stream inner)
        {
            _Prefix = prefix ?? Array.Empty<byte>();
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion


        #region Public-Methods

        /// <inheritdoc/>
        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(new Span<byte>(buffer, offset, count));
        }

        /// <inheritdoc/>
        public override int Read(Span<byte> buffer)
        {
            int fromPrefix = TakePrefix(buffer);
            if (fromPrefix > 0) return fromPrefix;
            return _Inner.Read(buffer);
        }

        /// <inheritdoc/>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc/>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int fromPrefix = TakePrefix(buffer.Span);
            if (fromPrefix > 0) return new ValueTask<int>(fromPrefix);
            return _Inner.ReadAsync(buffer, cancellationToken);
        }

        /// <inheritdoc/>
        public override void Write(byte[] buffer, int offset, int count)
        {
            _Inner.Write(buffer, offset, count);
        }

        /// <inheritdoc/>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _Inner.Write(buffer);
        }

        /// <inheritdoc/>
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _Inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        /// <inheritdoc/>
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return _Inner.WriteAsync(buffer, cancellationToken);
        }

        /// <inheritdoc/>
        public override void Flush()
        {
            _Inner.Flush();
        }

        /// <inheritdoc/>
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return _Inner.FlushAsync(cancellationToken);
        }

        /// <inheritdoc/>
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc/>
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        #endregion


        #region Private-Methods

        private int TakePrefix(Span<byte> buffer)
        {
            int available = _Prefix.Length - _PrefixOffset;
            if (available <= 0 || buffer.Length == 0) return 0;
            int take = Math.Min(available, buffer.Length);
            new ReadOnlySpan<byte>(_Prefix, _PrefixOffset, take).CopyTo(buffer);
            _PrefixOffset += take;
            return take;
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (disposing) _Inner.Dispose();
            base.Dispose(disposing);
        }

        #endregion

    }
}
