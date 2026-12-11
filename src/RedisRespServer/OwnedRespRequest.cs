namespace RedisResp
{
    using System;
    using System.Buffers;
    using System.Threading;

    /// <summary>
    /// A complete client request that the host owns, created by <see cref="RespRequest.Detach"/>: it stays valid after
    /// its batch ends, so it can be queued, handed to a worker, or kept in a transaction or replication buffer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Storage: arguments that were slices of the receive buffer, and the wire bytes when the view had them, are
    /// copied once into one buffer rented from <see cref="ArrayPool{T}.Shared"/>, with an offsets table rented the
    /// same way. Arguments received into their own array (<see cref="RespListenerSettings.OwnedBulkThreshold"/> bytes
    /// or more) keep it, moved in without a copy. A host that detaches every
    /// request therefore allocates no array per command for small arguments once the pool is warm.
    /// </para>
    /// <para>
    /// Lifetime: call <see cref="Dispose"/> when done, which returns the rented buffers to the pool. Reading a disposed
    /// request throws <see cref="InvalidOperationException"/>; spans and memory obtained before must not be used after
    /// it, because the pool hands the buffer to someone else. A request that is never disposed is collected by the GC
    /// and its buffers are lost to the pool, which is safe but wasteful.
    /// </para>
    /// <para>This type is not thread-safe: hand it from one thread to another, but do not read and dispose it at once.</para>
    /// </remarks>
    public sealed class OwnedRespRequest : IDisposable
    {

        #region Public-Members

        /// <summary>
        /// Gets the number of arguments, the command first.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the request was disposed.</exception>
        public int Count
        {
            get
            {
                EnsureValid();
                return _Count;
            }
        }

        /// <summary>
        /// Gets the bytes of one argument.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The argument's bytes, valid until the request is disposed.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the request was disposed.</exception>
        public ReadOnlySpan<byte> this[int index]
        {
            get
            {
                EnsureValid();
                CheckIndex(index);
                return GetMemoryUnchecked(index).Span;
            }
        }

        /// <summary>
        /// Gets the request's original wire bytes, for proxies and replication logs that forward requests unchanged.
        /// Equal to the view's <see cref="RespRequest.Wire"/>: empty when an argument received into its own array
        /// split the wire bytes.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the request was disposed.</exception>
        public ReadOnlyMemory<byte> Wire
        {
            get
            {
                EnsureValid();
                if (_WireLength < 0) return ReadOnlyMemory<byte>.Empty;
                return new ReadOnlyMemory<byte>(_Data, 0, _WireLength);
            }
        }

        /// <summary>
        /// Gets the request's wire size in bytes.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the request was disposed.</exception>
        public long Size
        {
            get
            {
                EnsureValid();
                return _Size;
            }
        }

        /// <summary>
        /// Gets whether the request was an inline command.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the request was disposed.</exception>
        public bool IsInline
        {
            get
            {
                EnsureValid();
                return _IsInline;
            }
        }

        /// <summary>
        /// Gets whether the request can still be read (it has not been disposed).
        /// </summary>
        public bool IsValid
        {
            get { return Volatile.Read(ref _Disposed) == 0; }
        }

        #endregion


        #region Private-Members

        private byte[] _Data;
        private int[] _Table;
        private byte[][] _Owned;
        private bool[] _Taken = null;
        private readonly int _Count;
        private readonly int _WireLength;
        private readonly long _Size;
        private readonly bool _IsInline;
        private int _Disposed = 0;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes an owned request over buffers rented by <see cref="RespRequest.Detach"/>.
        /// </summary>
        /// <param name="data">The rented buffer: the wire bytes (when contiguous) and the copied arguments; or an empty array.</param>
        /// <param name="table">The rented table: for each argument, its offset in <paramref name="data"/> (-1 for an
        /// argument in <paramref name="owned"/>) and its length.</param>
        /// <param name="owned">The rented array of arguments with their own array, or null when there are none.</param>
        /// <param name="count">The argument count.</param>
        /// <param name="wireLength">The length of the wire bytes at the start of <paramref name="data"/>, or -1.</param>
        /// <param name="size">The wire size.</param>
        /// <param name="isInline">Whether the request was an inline command.</param>
        internal OwnedRespRequest(byte[] data, int[] table, byte[][] owned, int count, int wireLength, long size, bool isInline)
        {
            _Data = data;
            _Table = table;
            _Owned = owned;
            _Count = count;
            _WireLength = wireLength;
            _Size = size;
            _IsInline = isInline;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets the bytes of one argument as memory.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The argument's bytes, valid until the request is disposed.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the request was disposed.</exception>
        public ReadOnlyMemory<byte> GetMemory(int index)
        {
            EnsureValid();
            CheckIndex(index);
            return GetMemoryUnchecked(index);
        }

        /// <summary>
        /// Copies one argument into a new array the caller owns.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>A copy of the argument's bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the request was disposed.</exception>
        public byte[] ToArray(int index)
        {
            EnsureValid();
            CheckIndex(index);
            ReadOnlyMemory<byte> memory = GetMemoryUnchecked(index);
            if (memory.Length == 0) return Array.Empty<byte>();
            byte[] copy = GC.AllocateUninitializedArray<byte>(memory.Length);
            memory.Span.CopyTo(copy);
            return copy;
        }

        /// <summary>
        /// Takes one argument as an array the caller owns, at the lowest cost: an argument that has its own array
        /// (<see cref="RespListenerSettings.OwnedBulkThreshold"/> bytes or more) is handed over without a copy, and any
        /// other argument is copied once into an array of exactly its length.
        /// </summary>
        /// <remarks>
        /// Each argument can be taken once. After an argument is taken, reading it through this request reads the
        /// caller's array.
        /// </remarks>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The argument's bytes, which the caller owns.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the request was disposed, or the argument was already
        /// taken.</exception>
        public byte[] TakeArgument(int index)
        {
            EnsureValid();
            CheckIndex(index);
            if (_Taken == null) _Taken = new bool[_Count];
            if (_Taken[index]) throw new InvalidOperationException("Argument " + index + " was already taken.");
            _Taken[index] = true;
            if (_Table[2 * index] < 0) return _Owned[index];

            ReadOnlyMemory<byte> memory = GetMemoryUnchecked(index);
            if (memory.Length == 0) return Array.Empty<byte>();
            byte[] copy = GC.AllocateUninitializedArray<byte>(memory.Length);
            memory.Span.CopyTo(copy);
            return copy;
        }

        /// <summary>
        /// Returns the rented buffers to the pool. Later reads throw <see cref="InvalidOperationException"/>. Calling
        /// it more than once has no further effect.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;

            byte[] data = _Data;
            int[] table = _Table;
            byte[][] owned = _Owned;
            _Data = null;
            _Table = null;
            _Owned = null;

            if (data != null && data.Length > 0) ArrayPool<byte>.Shared.Return(data);
            if (table != null) ArrayPool<int>.Shared.Return(table);
            if (owned != null) ArrayPool<byte[]>.Shared.Return(owned, true);
        }

        #endregion


        #region Private-Methods

        private ReadOnlyMemory<byte> GetMemoryUnchecked(int index)
        {
            int offset = _Table[2 * index];
            if (offset < 0) return _Owned[index];
            return new ReadOnlyMemory<byte>(_Data, offset, _Table[2 * index + 1]);
        }

        private void EnsureValid()
        {
            if (Volatile.Read(ref _Disposed) != 0) throw new InvalidOperationException("The request was disposed.");
        }

        private void CheckIndex(int index)
        {
            if (index < 0 || index >= _Count) throw new ArgumentOutOfRangeException(nameof(index));
        }

        #endregion

    }
}
