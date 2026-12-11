namespace RedisResp
{
    /// <summary>
    /// The result of one call to <see cref="RespReplyReader.TryRead(System.ReadOnlySpan{byte}, out int)"/>.
    /// </summary>
    public enum RespReplyStatusEnum
    {
        /// <summary>
        /// One whole reply was read; <c>consumed</c> covers it.
        /// </summary>
        Complete = 0,

        /// <summary>
        /// The bytes are a valid start of a reply, and more are needed.
        /// </summary>
        Incomplete = 1,

        /// <summary>
        /// The bytes are not a valid reply, or break a limit; <see cref="RespReplyReader.Error"/> says which. The
        /// connection cannot be read further.
        /// </summary>
        Error = 2
    }
}
