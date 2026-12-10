namespace RedisResp
{
    /// <summary>
    /// The kind of protocol error that ends a connection. The texts are Redis 8.12.1's.
    /// </summary>
    public enum RespProtocolErrorEnum
    {
        /// <summary>
        /// No error.
        /// </summary>
        None = 0,

        /// <summary>
        /// An inline command has unbalanced quotes: <c>Protocol error: unbalanced quotes in request</c>.
        /// </summary>
        UnbalancedQuotes = 1,

        /// <summary>
        /// More than 64 KiB arrived without the end of an inline line: <c>Protocol error: too big inline request</c>.
        /// </summary>
        InlineTooBig = 2,

        /// <summary>
        /// The count of an array is not a valid integer or is too large: <c>Protocol error: invalid multibulk length</c>.
        /// </summary>
        InvalidMultibulkLength = 3,

        /// <summary>
        /// An unauthenticated client sent an array of more than 10 elements:
        /// <c>Protocol error: unauthenticated multibulk length</c>.
        /// </summary>
        UnauthenticatedMultibulkLength = 4,

        /// <summary>
        /// An array element does not start with <c>$</c>: <c>Protocol error: expected '$', got 'C'</c>.
        /// </summary>
        ExpectedBulk = 5,

        /// <summary>
        /// The length of a bulk string is not a valid integer, is negative, or is above the maximum:
        /// <c>Protocol error: invalid bulk length</c>.
        /// </summary>
        InvalidBulkLength = 6,

        /// <summary>
        /// An unauthenticated client sent a bulk string longer than 16384 bytes:
        /// <c>Protocol error: unauthenticated bulk length</c>.
        /// </summary>
        UnauthenticatedBulkLength = 7,

        /// <summary>
        /// More than 64 KiB arrived without the end of an array count line:
        /// <c>Protocol error: too big mbulk count string</c>.
        /// </summary>
        MultibulkCountTooBig = 8,

        /// <summary>
        /// More than 64 KiB arrived without the end of a bulk length line:
        /// <c>Protocol error: too big bulk count string</c>.
        /// </summary>
        BulkCountTooBig = 9,

        /// <summary>
        /// The request's command is <c>POST</c> or <c>Host:</c>, as an HTTP request sent to the server would be.
        /// Redis closes such a connection without a reply (cross-protocol scripting guard).
        /// </summary>
        SecurityWarning = 10
    }
}
