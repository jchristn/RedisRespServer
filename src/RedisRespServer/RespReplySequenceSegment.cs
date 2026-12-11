namespace RedisResp
{
    using System;
    using System.Buffers;

    /// <summary>
    /// One segment of <see cref="RespReplyBuffer.WrittenSequence"/>.
    /// </summary>
    internal sealed class RespReplySequenceSegment : ReadOnlySequenceSegment<byte>
    {

        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="RespReplySequenceSegment"/> class.
        /// </summary>
        /// <param name="memory">The segment's bytes.</param>
        /// <param name="runningIndex">The total length of the segments before this one.</param>
        public RespReplySequenceSegment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Appends the next segment and returns it.
        /// </summary>
        /// <param name="memory">The next segment's bytes.</param>
        /// <returns>The next segment.</returns>
        public RespReplySequenceSegment Append(ReadOnlyMemory<byte> memory)
        {
            RespReplySequenceSegment next = new RespReplySequenceSegment(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }

        #endregion

    }
}
