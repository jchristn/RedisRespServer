namespace RedisResp
{
    using System;
    using System.Buffers;

    /// <summary>
    /// A bulk string being written into a <see cref="RespReplyBuffer"/> whose length is not known up front, from
    /// <see cref="RespReplyBuffer.BeginBulk"/>. Write the payload through this <see cref="IBufferWriter{T}"/>, then
    /// dispose it to write the <c>$length\r\n</c> line in front of the payload and the <c>\r\n</c> after it.
    /// </summary>
    /// <remarks>
    /// Each buffer reuses one scope instance, so after disposing it, do not use it until the next
    /// <see cref="RespReplyBuffer.BeginBulk"/> returns it again.
    /// </remarks>
    public sealed class RespBulkScope : IBufferWriter<byte>, IDisposable
    {

        #region Public-Members

        /// <summary>
        /// Gets the payload bytes written so far, or 0 when the scope is not open.
        /// </summary>
        public int Length
        {
            get { return _Active ? _Owner.BulkLength() : 0; }
        }

        #endregion


        #region Private-Members

        private readonly RespReplyBuffer _Owner;
        private bool _Active = false;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes the scope of a buffer.
        /// </summary>
        /// <param name="owner">The buffer.</param>
        internal RespBulkScope(RespReplyBuffer owner)
        {
            _Owner = owner;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Returns a span to write payload bytes into, at least <paramref name="sizeHint"/> bytes long (at least 256 bytes
        /// when sizeHint is 0).
        /// </summary>
        /// <param name="sizeHint">The minimum length wanted.</param>
        /// <returns>The writable span.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when sizeHint is negative.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the scope is disposed.</exception>
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureActive();
            return _Owner.BulkGetSpan(sizeHint);
        }

        /// <summary>
        /// Returns memory to write payload bytes into, at least <paramref name="sizeHint"/> bytes long (at least 256
        /// bytes when sizeHint is 0).
        /// </summary>
        /// <param name="sizeHint">The minimum length wanted.</param>
        /// <returns>The writable memory.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when sizeHint is negative.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the scope is disposed.</exception>
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureActive();
            return _Owner.BulkGetMemory(sizeHint);
        }

        /// <summary>
        /// Reports payload bytes written into the span or memory last returned.
        /// </summary>
        /// <param name="count">The bytes written.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when count is negative or past the end of the buffer.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the scope is disposed.</exception>
        public void Advance(int count)
        {
            EnsureActive();
            _Owner.BulkAdvance(count);
        }

        /// <summary>
        /// Ends the bulk string: writes its length line and trailing CRLF. Calling it again does nothing.
        /// </summary>
        public void Dispose()
        {
            if (!_Active) return;
            _Active = false;
            _Owner.EndBulk();
        }

        /// <summary>
        /// Marks the scope open.
        /// </summary>
        internal void Activate()
        {
            _Active = true;
        }

        /// <summary>
        /// Marks the scope closed without writing anything, when the buffer is cleared or disposed.
        /// </summary>
        internal void Deactivate()
        {
            _Active = false;
        }

        #endregion


        #region Private-Methods

        private void EnsureActive()
        {
            if (!_Active) throw new ObjectDisposedException(nameof(RespBulkScope));
        }

        #endregion

    }
}
