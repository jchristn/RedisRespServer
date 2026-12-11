namespace RedisResp
{
    using System;
    using System.Buffers;

    /// <summary>
    /// The bytes <see cref="RespReplyReader"/> reads: one span, or a sequence of segments read through a cached current
    /// segment. Every access is within <see cref="Length"/>; callers check bounds first.
    /// </summary>
    internal ref struct RespReplyInput
    {

        #region Public-Members

        /// <summary>
        /// The number of bytes.
        /// </summary>
        internal readonly int Length;

        #endregion


        #region Private-Members

        private readonly ReadOnlySpan<byte> _Span;
        private readonly ReadOnlySequence<byte> _Sequence;
        private readonly bool _IsSequence;
        private ReadOnlySpan<byte> _Segment;
        private int _SegmentStart;
        private SequencePosition _Next;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Reads a span.
        /// </summary>
        /// <param name="span">The bytes.</param>
        internal RespReplyInput(ReadOnlySpan<byte> span)
        {
            _Span = span;
            Length = span.Length;
            _Sequence = default;
            _IsSequence = false;
            _Segment = default;
            _SegmentStart = 0;
            _Next = default;
        }

        /// <summary>
        /// Reads a sequence; at most the first <see cref="Int32.MaxValue"/> bytes.
        /// </summary>
        /// <param name="sequence">The bytes.</param>
        internal RespReplyInput(ReadOnlySequence<byte> sequence)
        {
            if (sequence.Length > Int32.MaxValue) sequence = sequence.Slice(0, Int32.MaxValue);
            Length = (int)sequence.Length;
            _Segment = default;
            _SegmentStart = 0;
            if (sequence.IsSingleSegment)
            {
                _Span = sequence.FirstSpan;
                _Sequence = default;
                _IsSequence = false;
                _Next = default;
            }
            else
            {
                _Span = default;
                _Sequence = sequence;
                _IsSequence = true;
                _Next = sequence.Start;
            }
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Returns the byte at an index below <see cref="Length"/>.
        /// </summary>
        /// <param name="index">The index.</param>
        /// <returns>The byte.</returns>
        internal byte At(int index)
        {
            if (!_IsSequence) return _Span[index];
            Seek(index);
            return _Segment[index - _SegmentStart];
        }

        /// <summary>
        /// Finds the first CR or LF in a range within <see cref="Length"/>.
        /// </summary>
        /// <param name="start">The first index searched.</param>
        /// <param name="count">The bytes searched.</param>
        /// <returns>The index, or -1.</returns>
        internal int IndexOfLineBreak(int start, int count)
        {
            if (!_IsSequence)
            {
                int found = _Span.Slice(start, count).IndexOfAny((byte)'\r', (byte)'\n');
                return found < 0 ? -1 : start + found;
            }

            int position = start;
            int end = start + count;
            while (position < end)
            {
                Seek(position);
                int offset = position - _SegmentStart;
                int length = Math.Min(_Segment.Length - offset, end - position);
                int found = _Segment.Slice(offset, length).IndexOfAny((byte)'\r', (byte)'\n');
                if (found >= 0) return position + found;
                position += length;
            }

            return -1;
        }

        /// <summary>
        /// Returns a range within <see cref="Length"/> as one span: a slice of the input when it is contiguous, otherwise
        /// a copy in the scratch array, which grows as needed.
        /// </summary>
        /// <param name="start">The first index.</param>
        /// <param name="length">The length.</param>
        /// <param name="scratch">The reader's scratch array.</param>
        /// <returns>The bytes.</returns>
        internal ReadOnlySpan<byte> Slice(int start, int length, ref byte[] scratch)
        {
            if (!_IsSequence) return _Span.Slice(start, length);
            if (length == 0) return ReadOnlySpan<byte>.Empty;
            Seek(start);
            int offset = start - _SegmentStart;
            if (offset + length <= _Segment.Length) return _Segment.Slice(offset, length);
            if (scratch == null || scratch.Length < length) scratch = new byte[Math.Max(length, 256)];
            Span<byte> copy = new Span<byte>(scratch, 0, length);
            _Sequence.Slice(start, length).CopyTo(copy);
            return copy;
        }

        /// <summary>
        /// Copies a range within <see cref="Length"/>.
        /// </summary>
        /// <param name="start">The first index.</param>
        /// <param name="destination">The destination; its length is the number of bytes copied.</param>
        internal void CopyTo(int start, scoped Span<byte> destination)
        {
            if (destination.Length == 0) return;
            if (!_IsSequence)
            {
                _Span.Slice(start, destination.Length).CopyTo(destination);
                return;
            }

            _Sequence.Slice(start, destination.Length).CopyTo(destination);
        }

        #endregion


        #region Private-Methods

        private void Seek(int index)
        {
            if (index < _SegmentStart)
            {
                _Next = _Sequence.Start;
                _SegmentStart = 0;
                _Segment = default;
            }

            while (index >= _SegmentStart + _Segment.Length)
            {
                _SegmentStart += _Segment.Length;
                if (!_Sequence.TryGet(ref _Next, out ReadOnlyMemory<byte> memory, true))
                {
                    _Segment = default;
                    return;
                }

                _Segment = memory.Span;
            }
        }

        #endregion

    }
}
