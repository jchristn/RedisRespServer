namespace RedisResp
{
    /// <summary>
    /// Why <see cref="RespReplyReader"/> rejected a reply.
    /// </summary>
    public enum RespReplyErrorEnum
    {
        /// <summary>
        /// No error.
        /// </summary>
        None = 0,

        /// <summary>
        /// A value starts with a byte that is not a RESP2 or RESP3 type prefix.
        /// </summary>
        InvalidPrefix = 1,

        /// <summary>
        /// A line has a CR not followed by LF, or an LF without a CR.
        /// </summary>
        InvalidLine = 2,

        /// <summary>
        /// A line is longer than <see cref="RespReplyReader.MaxLineLength"/>.
        /// </summary>
        LineTooLong = 3,

        /// <summary>
        /// A length or count is not an integer, or is negative where it cannot be (only <c>$-1</c> and <c>*-1</c> are
        /// valid negative lengths).
        /// </summary>
        InvalidLength = 4,

        /// <summary>
        /// An integer reply (<c>:</c>) is not a valid 64-bit integer.
        /// </summary>
        InvalidInteger = 5,

        /// <summary>
        /// A double reply (<c>,</c>) is not a number, <c>inf</c>, <c>-inf</c>, or <c>nan</c>.
        /// </summary>
        InvalidDouble = 6,

        /// <summary>
        /// A boolean reply (<c>#</c>) is not <c>t</c> or <c>f</c>.
        /// </summary>
        InvalidBoolean = 7,

        /// <summary>
        /// A RESP3 null (<c>_</c>) has content.
        /// </summary>
        InvalidNull = 8,

        /// <summary>
        /// A big number reply (<c>(</c>) is not an optional sign followed by digits.
        /// </summary>
        InvalidBigNumber = 9,

        /// <summary>
        /// A verbatim string (<c>=</c>) is shorter than four bytes or its fourth byte is not a colon.
        /// </summary>
        InvalidVerbatim = 10,

        /// <summary>
        /// A bulk string, blob error, verbatim string, or chunk is not followed by CRLF.
        /// </summary>
        MissingTerminator = 11,

        /// <summary>
        /// A streamed value is malformed: a <c>;</c> chunk outside a streamed string, something else inside one, a
        /// <c>.</c> end outside a streamed aggregate, a streamed map with an odd number of elements, or an attribute
        /// with no value after it.
        /// </summary>
        InvalidStream = 12,

        /// <summary>
        /// Aggregates are nested deeper than <see cref="RespReplyReader.MaxDepth"/>.
        /// </summary>
        DepthExceeded = 13,

        /// <summary>
        /// An aggregate has more elements than <see cref="RespReplyReader.MaxElements"/>.
        /// </summary>
        TooManyElements = 14,

        /// <summary>
        /// A bulk string, blob error, verbatim string, or streamed string is longer than
        /// <see cref="RespReplyReader.MaxBulkLength"/>.
        /// </summary>
        BulkTooLarge = 15
    }
}
