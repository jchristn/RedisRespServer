namespace RedisResp
{
    /// <summary>
    /// The result of one call to <see cref="RespRequestReader.TryRead"/> or <see cref="RespRequestReader.TryParse(System.ReadOnlySpan{byte}, out int, out RespProtocolErrorEnum, System.Span{System.Range}, out int)"/>.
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
        Error = 2,

        /// <summary>
        /// The request is complete but has more arguments than the span of ranges passed to
        /// <see cref="RespRequestReader.TryParse(System.ReadOnlySpan{byte}, out int, out RespProtocolErrorEnum, System.Span{System.Range}, out int)"/>
        /// holds. Nothing was consumed; the argument count out parameter is the number of ranges needed. Call again
        /// with the same bytes and a span at least that long.
        /// </summary>
        NeedMoreRanges = 3
    }
}
