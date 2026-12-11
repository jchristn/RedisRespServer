namespace Test.Shared.Infrastructure
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;

    /// <summary>
    /// A segment of a test <see cref="ReadOnlySequence{T}"/> of bytes, for building multi-segment sequences as
    /// <c>System.IO.Pipelines</c> hands them out.
    /// </summary>
    public sealed class ByteSequenceSegment : ReadOnlySequenceSegment<byte>
    {

        #region Public-Members

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a segment over the given bytes.
        /// </summary>
        /// <param name="bytes">The segment's bytes.</param>
        public ByteSequenceSegment(ReadOnlyMemory<byte> bytes)
        {
            Memory = bytes;
        }

        /// <summary>
        /// Builds a sequence that splits <paramref name="bytes"/> into segments of the given lengths; the last segment
        /// holds the rest. Lengths of 0 make empty segments.
        /// </summary>
        /// <param name="bytes">The bytes.</param>
        /// <param name="lengths">The segment lengths.</param>
        /// <returns>The sequence.</returns>
        public static ReadOnlySequence<byte> Build(byte[] bytes, IEnumerable<int> lengths)
        {
            List<ByteSequenceSegment> segments = new List<ByteSequenceSegment>();
            int at = 0;
            foreach (int length in lengths)
            {
                int take = Math.Min(length, bytes.Length - at);
                if (take < 0) break;
                segments.Add(new ByteSequenceSegment(new ReadOnlyMemory<byte>(bytes, at, take).ToArray()));
                at += take;
            }

            segments.Add(new ByteSequenceSegment(new ReadOnlyMemory<byte>(bytes, at, bytes.Length - at).ToArray()));

            long running = 0;
            for (int i = 0; i < segments.Count; i++)
            {
                segments[i].RunningIndex = running;
                running += segments[i].Memory.Length;
                if (i + 1 < segments.Count) segments[i].Next = segments[i + 1];
            }

            ByteSequenceSegment last = segments[segments.Count - 1];
            return new ReadOnlySequence<byte>(segments[0], 0, last, last.Memory.Length);
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
