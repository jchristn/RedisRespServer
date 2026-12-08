namespace Redish.Server.Utilities
{
    using System.Globalization;
    using RedisResp;

    /// <summary>
    /// Formats RESP replies whose encoding depends on the protocol version negotiated by the client.
    /// </summary>
    public static class RespFormatter
    {

        #region Public-Members

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Formats a boolean reply: a RESP3 boolean, or a RESP2 integer (1 or 0).
        /// </summary>
        /// <param name="value">The boolean value.</param>
        /// <param name="respVersion">The RESP protocol version negotiated by the client.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public static string FormatBoolean(bool value, RespVersionEnum respVersion)
        {
            if (respVersion == RespVersionEnum.RESP3)
            {
                // RESP3 boolean format: # followed by t or f
                return value ? "#t\r\n" : "#f\r\n";
            }
            else
            {
                // RESP2 integer format: : followed by 1 or 0
                return value ? ":1\r\n" : ":0\r\n";
            }
        }

        /// <summary>
        /// Formats a null reply: the RESP3 null, or a RESP2 null bulk string.
        /// </summary>
        /// <param name="respVersion">The RESP protocol version negotiated by the client.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public static string FormatNull(RespVersionEnum respVersion)
        {
            if (respVersion == RespVersionEnum.RESP3)
            {
                // RESP3 null format
                return "_\r\n";
            }
            else
            {
                // RESP2 null bulk string format
                return "$-1\r\n";
            }
        }

        /// <summary>
        /// Formats a double reply: a RESP3 double, or a RESP2 bulk string.
        /// </summary>
        /// <param name="value">The double value.</param>
        /// <param name="respVersion">The RESP protocol version negotiated by the client.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public static string FormatDouble(double value, RespVersionEnum respVersion)
        {
            if (respVersion == RespVersionEnum.RESP3)
            {
                // RESP3 double format: , followed by the double value
                return $",{value:G17}\r\n";
            }
            else
            {
                // RESP2 bulk string format
                string valueStr = value.ToString("G17", CultureInfo.InvariantCulture);
                return $"${valueStr.Length}\r\n{valueStr}\r\n";
            }
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
