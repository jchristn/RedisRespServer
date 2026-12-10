namespace RedisResp
{
    /// <summary>
    /// The result of one call to <see cref="RespRequestReader.TryRead"/>.
    /// </summary>
    public enum RespParseStatusEnum
    {
        /// <summary>
        /// A request is complete.
        /// </summary>
        Complete = 0,

        /// <summary>
        /// More bytes are needed.
        /// </summary>
        Incomplete = 1,

        /// <summary>
        /// The bytes are not a valid request. The connection should be answered with the error and closed.
        /// </summary>
        Error = 2
    }
}
