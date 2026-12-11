namespace RedisResp
{
    /// <summary>
    /// One element of a reply read by <see cref="RespReplyReader"/>, in wire order: its type, nesting depth, where its
    /// frame and value are in the buffer passed to <c>TryRead</c>, and its count or integer value. Offsets are from the
    /// start of that buffer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An aggregate's elements follow it, one depth deeper; a map's and an attribute's alternate key and value. An
    /// attribute (<see cref="RespDataType.Attribute"/>) comes before the value it describes, at the same depth, and is
    /// not counted as an element of its parent.
    /// </para>
    /// <para>
    /// A streamed string (<c>$?</c>) is a <see cref="RespDataType.BulkString"/> with <see cref="IsStreamed"/> set and
    /// <see cref="Count"/> chunks; its chunks follow it, one depth deeper, as tokens with <see cref="IsChunk"/> set. A
    /// streamed aggregate (<c>*?</c>, <c>%?</c>, <c>~?</c>, <c>&gt;?</c>, <c>|?</c>) has <see cref="IsStreamed"/> set and
    /// the count of elements (or pairs) it turned out to have.
    /// </para>
    /// </remarks>
    public struct RespReplyToken
    {

        #region Public-Members

        /// <summary>
        /// Gets the type. <c>$-1</c> is a null <see cref="RespDataType.BulkString"/>, <c>*-1</c> a null
        /// <see cref="RespDataType.Array"/>, and RESP3 <c>_</c> is <see cref="RespDataType.Null"/>.
        /// </summary>
        public RespDataType Type { get; internal set; }

        /// <summary>
        /// Gets the type prefix byte, for example <c>$</c> or <c>%</c>.
        /// </summary>
        public byte Prefix { get; internal set; }

        /// <summary>
        /// Gets the nesting depth: 0 for the reply itself (and attributes before it), 1 for its elements, and so on.
        /// </summary>
        public int Depth { get; internal set; }

        /// <summary>
        /// Gets the offset of the element's first byte (its prefix).
        /// </summary>
        public int FrameOffset { get; internal set; }

        /// <summary>
        /// Gets the length of the whole element on the wire, including an aggregate's elements and a streamed value's
        /// chunks and end marker, so <c>buffer.Slice(FrameOffset, FrameLength)</c> can be forwarded unchanged.
        /// </summary>
        public int FrameLength { get; internal set; }

        /// <summary>
        /// Gets the offset of the value: the text of a simple string, error, integer, double, boolean, or big number; the
        /// payload of a bulk string, blob error, or chunk; the text after <c>fmt:</c> of a verbatim string (the
        /// three-byte format is at <c>ValueOffset - 4</c>). For tokens without a value (aggregates, nulls, streamed
        /// strings) it is the end of the header line, with <see cref="ValueLength"/> 0.
        /// </summary>
        public int ValueOffset { get; internal set; }

        /// <summary>
        /// Gets the length of the value. For a streamed string, the total length of its chunks.
        /// </summary>
        public int ValueLength { get; internal set; }

        /// <summary>
        /// Gets, for an aggregate, its count as on the wire (pairs for a map or attribute) or, when streamed, the count it
        /// turned out to have; for a streamed string, its number of chunks; -1 for a null aggregate; otherwise 0.
        /// </summary>
        public int Count { get; internal set; }

        /// <summary>
        /// Gets the value of an integer reply, or 1 or 0 for a boolean; otherwise 0.
        /// </summary>
        public long Integer { get; internal set; }

        /// <summary>
        /// Gets whether the element is a null: <c>$-1</c>, <c>*-1</c>, or <c>_</c>.
        /// </summary>
        public bool IsNull { get; internal set; }

        /// <summary>
        /// Gets whether the element is a streamed string or aggregate (<c>$?</c>, <c>*?</c> and so on).
        /// </summary>
        public bool IsStreamed { get; internal set; }

        /// <summary>
        /// Gets whether the token is a chunk of a streamed string (<c>;length</c>).
        /// </summary>
        public bool IsChunk { get; internal set; }

        /// <summary>
        /// Gets whether the element is an aggregate: an array, map, set, attribute, or push.
        /// </summary>
        public bool IsAggregate
        {
            get
            {
                return Type == RespDataType.Array || Type == RespDataType.Map || Type == RespDataType.Set
                    || Type == RespDataType.Attribute || Type == RespDataType.Push;
            }
        }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Returns a short description of the token, for logs and tests.
        /// </summary>
        /// <returns>The description.</returns>
        public override string ToString()
        {
            return Type + (IsChunk ? " chunk" : "") + (IsStreamed ? " streamed" : "") + (IsNull ? " null" : "")
                + " depth " + Depth + " frame " + FrameOffset + "+" + FrameLength
                + " value " + ValueOffset + "+" + ValueLength + " count " + Count;
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
