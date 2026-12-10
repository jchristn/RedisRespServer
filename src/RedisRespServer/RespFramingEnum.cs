namespace RedisResp
{
    /// <summary>
    /// How a <see cref="RespListener"/> frames the bytes a client sends.
    /// </summary>
    /// <remarks>
    /// Both modes run on the same incremental byte parser, recognize inline commands, and apply the same limits and
    /// protocol errors. They differ only in which values are accepted at the top level and inside an array.
    /// </remarks>
    public enum RespFramingEnum
    {
        /// <summary>
        /// Any RESP2 or RESP3 value raises its typed event, and the elements of an aggregate may be of any type.
        /// A request whose first byte is not a RESP type prefix is an inline command. This is the default.
        /// </summary>
        Typed = 0,

        /// <summary>
        /// Exactly as Redis frames client requests: a request that starts with <c>*</c> is an array whose elements
        /// must all be bulk strings, and anything else is an inline command. Only requests are raised
        /// (<see cref="RespListener.ArrayReceived"/>, <see cref="RespListener.RequestReceived"/>, and
        /// <see cref="RespListener.DataReceived"/>).
        /// </summary>
        Redis = 1
    }
}
