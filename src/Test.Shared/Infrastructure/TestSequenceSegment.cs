namespace Test.Shared.Infrastructure
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;

    /// <summary>
    /// A segment of a multi-segment <see cref="ReadOnlySequence{T}"/>, for tests of readers that take sequences.
    /// </summary>
    public sealed class TestSequenceSegment : ReadOnlySequenceSegment<byte>
    {

        #region Public-Members

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a segment.
        /// </summary>
        /// <param name="memory">The segment's bytes.</param>
        /// <param name="runningIndex">The offset of the segment in the sequence.</param>
        public TestSequenceSegment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds a sequence of the bytes cut at the given offsets; each piece is copied to its own array, and empty
        /// pieces are kept as empty segments.
        /// </summary>
        /// <param name="data">The bytes.</param>
        /// <param name="cuts">Offsets in ascending order, each from 0 to the length.</param>
        /// <returns>The sequence.</returns>
        /// <exception cref="ArgumentNullException">Thrown when data or cuts is null.</exception>
        public static ReadOnlySequence<byte> Split(byte[] data, params int[] cuts)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (cuts == null) throw new ArgumentNullException(nameof(cuts));

            List<int> bounds = new List<int>();
            bounds.Add(0);
            bounds.AddRange(cuts);
            bounds.Add(data.Length);

            TestSequenceSegment first = null;
            TestSequenceSegment last = null;
            for (int i = 0; i + 1 < bounds.Count; i++)
            {
                byte[] piece = data.AsSpan(bounds[i], bounds[i + 1] - bounds[i]).ToArray();
                TestSequenceSegment segment = new TestSequenceSegment(piece, bounds[i]);
                if (first == null) first = segment;
                else last.Next = segment;
                last = segment;
            }

            return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
