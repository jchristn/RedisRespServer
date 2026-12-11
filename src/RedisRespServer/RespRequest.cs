namespace RedisResp
{
    using System;
    using System.Buffers;

    /// <summary>
    /// A client request (an array of bulk strings or an inline command) as a view over the connection's receive
    /// buffer, raised by <see cref="RespListener.RequestReceived"/> without allocating per request.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Lifetime: a request, and every span and memory it returns, is valid only until the
    /// <see cref="RespListener.RequestsParsed"/> event of the same batch has been raised and its handlers have
    /// returned. After that the listener reuses the receive buffer and this instance. Reading an invalidated request
    /// throws <see cref="InvalidOperationException"/>; a reference kept until the instance is reused for a later
    /// request sees that request instead. To keep an argument, call <see cref="TakeArgument"/>; to keep the whole
    /// request, call <see cref="Detach"/>.
    /// </para>
    /// <para>
    /// Bulk strings of <see cref="RespListenerSettings.OwnedBulkThreshold"/> bytes or more (16 KiB by default) are
    /// received into their own array, which <see cref="TakeArgument"/> hands over without a copy. Shorter arguments
    /// are slices of the receive buffer, which <see cref="TakeArgument"/> copies once.
    /// </para>
    /// <para>This type is not thread-safe.</para>
    /// </remarks>
    public sealed class RespRequest
    {

        #region Public-Members

        /// <summary>
        /// Gets the number of arguments, the command first.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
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
        /// <returns>The argument's bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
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
        /// Gets the request's wire bytes when they are contiguous in the receive buffer, for proxies that forward
        /// requests unchanged. Empty when an argument received into its own array split them.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
        public ReadOnlyMemory<byte> Wire
        {
            get
            {
                EnsureValid();
                if (_WireLength < 0 || _Base == null) return ReadOnlyMemory<byte>.Empty;
                return new ReadOnlyMemory<byte>(_Base, _BaseOffset, _WireLength);
            }
        }

        /// <summary>
        /// Gets the request's wire size in bytes.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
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
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
        public bool IsInline
        {
            get
            {
                EnsureValid();
                return _IsInline;
            }
        }

        /// <summary>
        /// Gets whether the request can still be read (its batch has not ended).
        /// </summary>
        public bool IsValid
        {
            get { return _Valid; }
        }

        #endregion


        #region Private-Members

        internal const byte KindWindow = 0;
        internal const byte KindOwned = 1;
        internal const byte KindScratch = 2;

        private int _Count = 0;
        private int[] _Offset = new int[8];
        private int[] _Length = new int[8];
        private int[] _RawOffset = new int[8];
        private int[] _RawLength = new int[8];
        private byte[] _Kind = new byte[8];
        private byte[][] _Owned = new byte[8][];
        private bool[] _Taken = new bool[8];
        private byte[] _Scratch = Array.Empty<byte>();
        private int _ScratchLength = 0;
        private byte[] _Base = null;
        private int _BaseOffset = 0;
        private int _WireLength = -1;
        private long _Size = 0;
        private bool _IsInline = false;
        private bool _Valid = false;

        /// <summary>
        /// Gets or sets the event data the listener raises this request with, reused with the request.
        /// </summary>
        internal RespRequestEventArgs RequestEventArgs { get; set; } = null;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new, empty instance. The listener creates and reuses instances; hosts read them.
        /// </summary>
        internal RespRequest()
        {
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets the bytes of one argument as memory.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The argument's bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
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
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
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
        /// Takes one argument as an array the caller owns, at the lowest cost: an argument received into its own array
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
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid, or the argument was
        /// already taken (or moved into a detached request).</exception>
        public byte[] TakeArgument(int index)
        {
            EnsureValid();
            CheckIndex(index);
            if (_Taken[index]) throw new InvalidOperationException("Argument " + index + " was already taken.");
            _Taken[index] = true;
            if (_Kind[index] == KindOwned) return _Owned[index];

            ReadOnlyMemory<byte> memory = GetMemoryUnchecked(index);
            if (memory.Length == 0) return Array.Empty<byte>();
            byte[] copy = GC.AllocateUninitializedArray<byte>(memory.Length);
            memory.Span.CopyTo(copy);
            return copy;
        }

        /// <summary>
        /// Copies the request into an <see cref="OwnedRespRequest"/> that stays valid after the batch ends, until it is
        /// disposed.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Arguments that already have their own array (<see cref="RespListenerSettings.OwnedBulkThreshold"/> bytes or more) are moved into the owned request without a
        /// copy: <see cref="TakeArgument"/> throws for them afterwards. Everything else is copied once into a single
        /// buffer rented from <see cref="ArrayPool{T}.Shared"/>. When <see cref="Wire"/> is available, that buffer holds
        /// the wire bytes and the arguments are slices of them, so the wire costs no second copy.
        /// </para>
        /// <para>
        /// An argument the host already took with <see cref="TakeArgument"/> is copied into its own array instead.
        /// Dispose the owned request to return its buffers to the pool.
        /// </para>
        /// </remarks>
        /// <returns>The owned request.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
        public OwnedRespRequest Detach()
        {
            EnsureValid();
            return DetachUnchecked();
        }

        /// <summary>
        /// Detaches the request as <see cref="Detach"/> does, unless its wire size is above a limit, so a host can
        /// refuse to hold oversized requests.
        /// </summary>
        /// <param name="maxBytes">The largest <see cref="Size"/> to detach, in bytes.</param>
        /// <param name="owned">The owned request; null when the request is larger than <paramref name="maxBytes"/>.</param>
        /// <returns>True when the request was detached.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when maxBytes is negative.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the request is no longer valid.</exception>
        public bool TryDetach(int maxBytes, out OwnedRespRequest owned)
        {
            if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            EnsureValid();
            owned = null;
            if (_Size > maxBytes) return false;
            owned = DetachUnchecked();
            return true;
        }

        #endregion


        #region Private-Methods

        /// <summary>
        /// Gets the argument count without the validity check, for the parser.
        /// </summary>
        internal int ArgumentCount
        {
            get { return _Count; }
        }

        /// <summary>
        /// Clears the request for reuse and marks it invalid.
        /// </summary>
        internal void Reset()
        {
            for (int i = 0; i < _Count; i++)
            {
                _Owned[i] = null;
                _Taken[i] = false;
            }

            _Count = 0;
            _ScratchLength = 0;
            _Base = null;
            _BaseOffset = 0;
            _WireLength = -1;
            _Size = 0;
            _IsInline = false;
            _Valid = false;
        }

        /// <summary>
        /// Marks the request invalid: its batch ended.
        /// </summary>
        internal void Invalidate()
        {
            _Valid = false;
        }

        /// <summary>
        /// Reserves room for the given number of arguments.
        /// </summary>
        /// <param name="capacity">The expected count.</param>
        internal void EnsureCapacity(int capacity)
        {
            if (capacity <= _Offset.Length) return;
            int size = _Offset.Length;
            while (size < capacity) size *= 2;
            Array.Resize(ref _Offset, size);
            Array.Resize(ref _Length, size);
            Array.Resize(ref _RawOffset, size);
            Array.Resize(ref _RawLength, size);
            Array.Resize(ref _Kind, size);
            Array.Resize(ref _Owned, size);
            Array.Resize(ref _Taken, size);
        }

        /// <summary>
        /// Adds an argument that is a slice of the parse window.
        /// </summary>
        /// <param name="offset">The offset from the start of the window.</param>
        /// <param name="length">The length.</param>
        internal void AddWindow(int offset, int length)
        {
            EnsureCapacity(_Count + 1);
            _Kind[_Count] = KindWindow;
            _Offset[_Count] = offset;
            _Length[_Count] = length;
            _Owned[_Count] = null;
            _Taken[_Count] = false;
            _Count++;
        }

        /// <summary>
        /// Adds an argument held in its own array.
        /// </summary>
        /// <param name="array">The argument.</param>
        internal void AddOwned(byte[] array)
        {
            EnsureCapacity(_Count + 1);
            _Kind[_Count] = KindOwned;
            _Offset[_Count] = 0;
            _Length[_Count] = array.Length;
            _Owned[_Count] = array;
            _Taken[_Count] = false;
            _Count++;
        }

        /// <summary>
        /// Gets the current length of the scratch buffer, where unescaped inline arguments are written.
        /// </summary>
        internal int ScratchLength
        {
            get { return _ScratchLength; }
        }

        /// <summary>
        /// Appends bytes to the scratch buffer.
        /// </summary>
        /// <param name="bytes">The bytes.</param>
        internal void ScratchAppend(ReadOnlySpan<byte> bytes)
        {
            EnsureScratch(bytes.Length);
            bytes.CopyTo(new Span<byte>(_Scratch, _ScratchLength, bytes.Length));
            _ScratchLength += bytes.Length;
        }

        /// <summary>
        /// Appends one byte to the scratch buffer.
        /// </summary>
        /// <param name="b">The byte.</param>
        internal void ScratchAppend(byte b)
        {
            EnsureScratch(1);
            _Scratch[_ScratchLength++] = b;
        }

        /// <summary>
        /// Adds an argument held in the scratch buffer.
        /// </summary>
        /// <param name="start">The start in the scratch buffer.</param>
        /// <param name="length">The length.</param>
        /// <param name="rawStart">The offset of the argument as written (quotes and escapes) from the window start.</param>
        /// <param name="rawLength">The length of the argument as written.</param>
        internal void AddScratch(int start, int length, int rawStart, int rawLength)
        {
            EnsureCapacity(_Count + 1);
            _Kind[_Count] = KindScratch;
            _Offset[_Count] = start;
            _Length[_Count] = length;
            _RawOffset[_Count] = rawStart;
            _RawLength[_Count] = rawLength;
            _Owned[_Count] = null;
            _Taken[_Count] = false;
            _Count++;
        }

        /// <summary>
        /// Resolves an argument against a parse window, before the request is complete.
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <param name="window">The window the slices refer to.</param>
        /// <returns>The argument's bytes.</returns>
        internal ReadOnlySpan<byte> Resolve(int index, ReadOnlySpan<byte> window)
        {
            switch (_Kind[index])
            {
                case KindOwned: return _Owned[index];
                case KindScratch: return new ReadOnlySpan<byte>(_Scratch, _Offset[index], _Length[index]);
                default: return window.Slice(_Offset[index], _Length[index]);
            }
        }

        /// <summary>
        /// Copies every argument that refers to the window or the scratch buffer into its own array, so the window can
        /// be consumed.
        /// </summary>
        /// <param name="window">The window the slices refer to.</param>
        internal void Materialize(ReadOnlySpan<byte> window)
        {
            for (int i = 0; i < _Count; i++)
            {
                if (_Kind[i] == KindOwned) continue;
                ReadOnlySpan<byte> bytes = Resolve(i, window);
                byte[] copy = bytes.Length == 0 ? Array.Empty<byte>() : GC.AllocateUninitializedArray<byte>(bytes.Length);
                bytes.CopyTo(copy);
                _Kind[i] = KindOwned;
                _Offset[i] = 0;
                _Owned[i] = copy;
            }

            _ScratchLength = 0;
        }

        /// <summary>
        /// Marks the request complete and readable.
        /// </summary>
        /// <param name="buffer">The receive buffer the window slices refer to.</param>
        /// <param name="offset">The offset of the window in the buffer.</param>
        /// <param name="wireLength">The length of the contiguous wire bytes at the window start, or -1 when not contiguous.</param>
        /// <param name="size">The request's wire size.</param>
        /// <param name="isInline">Whether the request was an inline command.</param>
        internal void Complete(byte[] buffer, int offset, int wireLength, long size, bool isInline)
        {
            _Base = buffer;
            _BaseOffset = offset;
            _WireLength = wireLength;
            _Size = size;
            _IsInline = isInline;
            _Valid = true;
        }

        /// <summary>
        /// Gets an argument as memory without checks, for the listener.
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <returns>The argument's bytes.</returns>
        internal ReadOnlyMemory<byte> GetMemoryUnchecked(int index)
        {
            switch (_Kind[index])
            {
                case KindOwned: return _Owned[index];
                case KindScratch: return new ReadOnlyMemory<byte>(_Scratch, _Offset[index], _Length[index]);
                default: return new ReadOnlyMemory<byte>(_Base, _BaseOffset + _Offset[index], _Length[index]);
            }
        }

        /// <summary>
        /// Gets whether an argument has its own array.
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <returns>True for an owned argument.</returns>
        internal bool IsOwned(int index)
        {
            return _Kind[index] == KindOwned;
        }

        /// <summary>
        /// Gets whether an argument was unescaped into the scratch buffer (an inline argument with quotes).
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <returns>True for a scratch argument.</returns>
        internal bool IsScratch(int index)
        {
            return _Kind[index] == KindScratch;
        }

        /// <summary>
        /// Gets where an argument is in the parse window: its bytes for a window slice, or the argument as written
        /// (quotes and escapes included) for a scratch argument. Not meaningful for an owned argument.
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <returns>The range in the window.</returns>
        internal Range WindowRange(int index)
        {
            if (_Kind[index] == KindScratch) return new Range(_RawOffset[index], _RawOffset[index] + _RawLength[index]);
            return new Range(_Offset[index], _Offset[index] + _Length[index]);
        }

        /// <summary>
        /// Gets a scratch argument's unescaped bytes.
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <returns>The bytes.</returns>
        internal ReadOnlySpan<byte> ScratchSpan(int index)
        {
            return new ReadOnlySpan<byte>(_Scratch, _Offset[index], _Length[index]);
        }

        /// <summary>
        /// Gets an owned argument's array without taking it.
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <returns>The array.</returns>
        internal byte[] PeekOwned(int index)
        {
            return _Owned[index];
        }

        private OwnedRespRequest DetachUnchecked()
        {
            int count = _Count;
            int wireLength = (_WireLength >= 0 && _Base != null) ? _WireLength : -1;

            // Size the one buffer: the wire when it is contiguous (window arguments are slices of it), otherwise the
            // window arguments back to back; then the unescaped inline arguments.
            int copied = wireLength >= 0 ? wireLength : 0;
            bool anyOwned = false;
            for (int i = 0; i < count; i++)
            {
                switch (_Kind[i])
                {
                    case KindOwned:
                        anyOwned = true;
                        break;
                    case KindScratch:
                        copied += _Length[i];
                        break;
                    default:
                        if (wireLength < 0) copied += _Length[i];
                        break;
                }
            }

            byte[] data = copied == 0 ? Array.Empty<byte>() : ArrayPool<byte>.Shared.Rent(copied);
            int[] table = ArrayPool<int>.Shared.Rent(Math.Max(1, count * 2));
            byte[][] owned = anyOwned ? ArrayPool<byte[]>.Shared.Rent(count) : null;

            int at = 0;
            if (wireLength >= 0)
            {
                Buffer.BlockCopy(_Base, _BaseOffset, data, 0, wireLength);
                at = wireLength;
            }

            for (int i = 0; i < count; i++)
            {
                int length = _Length[i];
                table[2 * i + 1] = length;
                switch (_Kind[i])
                {
                    case KindOwned:
                        table[2 * i] = -1;
                        if (_Taken[i])
                        {
                            // The host took this array: it is no longer the request's to move.
                            byte[] copy = length == 0 ? Array.Empty<byte>() : GC.AllocateUninitializedArray<byte>(length);
                            Buffer.BlockCopy(_Owned[i], 0, copy, 0, length);
                            owned[i] = copy;
                        }
                        else
                        {
                            owned[i] = _Owned[i];
                            _Taken[i] = true;
                        }

                        break;
                    case KindScratch:
                        Buffer.BlockCopy(_Scratch, _Offset[i], data, at, length);
                        table[2 * i] = at;
                        at += length;
                        break;
                    default:
                        if (wireLength >= 0)
                        {
                            table[2 * i] = _Offset[i];
                        }
                        else
                        {
                            Buffer.BlockCopy(_Base, _BaseOffset + _Offset[i], data, at, length);
                            table[2 * i] = at;
                            at += length;
                        }

                        break;
                }
            }

            return new OwnedRespRequest(data, table, owned, count, wireLength, _Size, _IsInline);
        }

        private void EnsureValid()
        {
            if (!_Valid) throw new InvalidOperationException("The request is no longer valid: its batch ended. Keep arguments with TakeArgument or ToArray, or the whole request with Detach.");
        }

        private void CheckIndex(int index)
        {
            if (index < 0 || index >= _Count) throw new ArgumentOutOfRangeException(nameof(index));
        }

        private void EnsureScratch(int extra)
        {
            int needed = _ScratchLength + extra;
            if (needed <= _Scratch.Length) return;
            int size = Math.Max(64, _Scratch.Length * 2);
            while (size < needed) size *= 2;
            Array.Resize(ref _Scratch, size);
        }

        #endregion

    }
}
