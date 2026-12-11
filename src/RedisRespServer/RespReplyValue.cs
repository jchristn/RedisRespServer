namespace RedisResp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// A reply read by <see cref="RespReplyReader"/> as a tree, for tools and tests. Values are copied out of the input,
    /// so the tree stays valid after the buffer is reused.
    /// </summary>
    public sealed class RespReplyValue
    {

        #region Public-Members

        /// <summary>
        /// Gets the type. <c>$-1</c> is a null <see cref="RespDataType.BulkString"/>, <c>*-1</c> a null
        /// <see cref="RespDataType.Array"/>, and RESP3 <c>_</c> is <see cref="RespDataType.Null"/>.
        /// </summary>
        public RespDataType Type { get; internal set; }

        /// <summary>
        /// Gets whether the value is a null: <c>$-1</c>, <c>*-1</c>, or <c>_</c>.
        /// </summary>
        public bool IsNull { get; internal set; }

        /// <summary>
        /// Gets whether the value was streamed (<c>$?</c>, <c>*?</c> and so on). A streamed string's chunks are joined.
        /// </summary>
        public bool IsStreamed { get; internal set; }

        /// <summary>
        /// Gets the bytes of a simple string, error, bulk string, blob error, or big number; the value of a verbatim
        /// string (without <c>fmt:</c>); the text of a double or integer. Null for aggregates, booleans, and nulls.
        /// </summary>
        public byte[] Bytes { get; internal set; }

        /// <summary>
        /// Gets the three-character format of a verbatim string, for example <c>txt</c>; otherwise null.
        /// </summary>
        public string Format { get; internal set; }

        /// <summary>
        /// Gets the value of an integer reply, or 1 or 0 for a boolean; otherwise 0.
        /// </summary>
        public long Integer { get; internal set; }

        /// <summary>
        /// Gets the value of a double reply; otherwise 0.
        /// </summary>
        public double Double { get; internal set; }

        /// <summary>
        /// Gets the value of a boolean reply; otherwise false.
        /// </summary>
        public bool Boolean { get; internal set; }

        /// <summary>
        /// Gets the elements of an array, set, push, map, or attribute (a map's and an attribute's keys and values
        /// alternate); null for other types and for a null array.
        /// </summary>
        public List<RespReplyValue> Elements { get; internal set; }

        /// <summary>
        /// Gets the attribute (<c>|</c>) sent before this value, as a value of type <see cref="RespDataType.Attribute"/>,
        /// or null. Several attributes before one value are merged.
        /// </summary>
        public RespReplyValue Attributes { get; internal set; }

        /// <summary>
        /// Gets <see cref="Bytes"/> decoded as UTF-8, or null.
        /// </summary>
        public string Text
        {
            get { return Bytes == null ? null : Encoding.UTF8.GetString(Bytes); }
        }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes an empty value; the reader fills it.
        /// </summary>
        internal RespReplyValue()
        {
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Returns a compact description of the value, for logs and tests: for example <c>%{"a":1}</c>.
        /// </summary>
        /// <returns>The description.</returns>
        public override string ToString()
        {
            StringBuilder sb = new StringBuilder();
            Describe(sb);
            return sb.ToString();
        }

        #endregion


        #region Private-Methods

        private void Describe(StringBuilder sb)
        {
            if (Attributes != null)
            {
                Attributes.Describe(sb);
                sb.Append(' ');
            }

            if (IsNull)
            {
                sb.Append(Type == RespDataType.Array ? "*nil" : Type == RespDataType.BulkString ? "$nil" : "_");
                return;
            }

            switch (Type)
            {
                case RespDataType.SimpleString: sb.Append('+').Append(Text); return;
                case RespDataType.Error: sb.Append('-').Append(Text); return;
                case RespDataType.BlobError: sb.Append('!').Append(Text); return;
                case RespDataType.Integer: sb.Append(':').Append(Integer.ToString(CultureInfo.InvariantCulture)); return;
                case RespDataType.Double: sb.Append(',').Append(Text); return;
                case RespDataType.Boolean: sb.Append(Boolean ? "#t" : "#f"); return;
                case RespDataType.BigNumber: sb.Append('(').Append(Text); return;
                case RespDataType.VerbatimString: sb.Append('=').Append(Format).Append(':').Append(Text); return;
                case RespDataType.BulkString: sb.Append('"').Append(Text).Append('"'); return;
                case RespDataType.Null: sb.Append('_'); return;
            }

            bool pairs = Type == RespDataType.Map || Type == RespDataType.Attribute;
            char open = Type == RespDataType.Map ? '{' : Type == RespDataType.Set ? '~' : Type == RespDataType.Push ? '>' : Type == RespDataType.Attribute ? '|' : '[';
            sb.Append(open);
            if (Elements != null)
            {
                for (int i = 0; i < Elements.Count; i++)
                {
                    if (i > 0) sb.Append(pairs && i % 2 == 1 ? ":" : ",");
                    Elements[i].Describe(sb);
                }
            }

            sb.Append(Type == RespDataType.Map ? '}' : Type == RespDataType.Array ? ']' : open);
        }

        #endregion

    }
}
