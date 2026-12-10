namespace RedisResp
{
    using System.Collections.Generic;

    /// <summary>
    /// An aggregate (array, map, set, attribute, or push) the parser is filling, in Typed framing.
    /// </summary>
    internal sealed class RespValueFrame
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the aggregate's type prefix.
        /// </summary>
        internal byte Prefix { get; set; }

        /// <summary>
        /// Gets or sets the number of elements expected (twice the count for maps and attributes).
        /// </summary>
        internal long Expected { get; set; }

        /// <summary>
        /// Gets or sets whether the first element was a non-null bulk string.
        /// </summary>
        internal bool FirstWasBulk { get; set; }

        /// <summary>
        /// Gets the elements parsed so far.
        /// </summary>
        internal List<object> Values { get; } = new List<object>();

        #endregion


        #region Public-Methods

        /// <summary>
        /// Prepares the frame for a new aggregate.
        /// </summary>
        /// <param name="prefix">The type prefix.</param>
        /// <param name="expected">The number of elements expected.</param>
        internal void Start(byte prefix, long expected)
        {
            Prefix = prefix;
            Expected = expected;
            FirstWasBulk = false;
            Values.Clear();
            int capacity = expected > 1024 ? 1024 : (int)expected;
            if (Values.Capacity < capacity) Values.Capacity = capacity;
        }

        #endregion

    }
}
