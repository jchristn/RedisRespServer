namespace RedisResp
{
    /// <summary>
    /// An aggregate or streamed string <see cref="RespReplyReader"/> is filling.
    /// </summary>
    internal struct RespReplyFrame
    {

        #region Public-Members

        /// <summary>
        /// The index of the aggregate's or string's token.
        /// </summary>
        internal int Token;

        /// <summary>
        /// The elements still expected (twice the pairs of a map or attribute); unused when streamed.
        /// </summary>
        internal long Remaining;

        /// <summary>
        /// The elements, or chunks, read so far.
        /// </summary>
        internal long Elements;

        /// <summary>
        /// The bytes of a streamed string's chunks so far.
        /// </summary>
        internal long Bytes;

        /// <summary>
        /// Whether the aggregate is streamed and ends with <c>.</c>.
        /// </summary>
        internal bool Streamed;

        /// <summary>
        /// Whether the frame is a streamed string, made of <c>;</c> chunks.
        /// </summary>
        internal bool StreamedString;

        /// <summary>
        /// Whether the aggregate's elements are key and value pairs (map, attribute).
        /// </summary>
        internal bool Pairs;

        #endregion

    }
}
