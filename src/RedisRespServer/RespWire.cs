namespace RedisResp
{
    using System;
    using System.Text;

    /// <summary>
    /// Wire rules shared by the request parser: integer syntax, type prefixes, protocol error texts, and the
    /// cross-protocol command check, each as Redis 8.12.1 applies them.
    /// </summary>
    internal static class RespWire
    {

        #region Public-Members

        /// <summary>
        /// Bulk strings at least this long are received into their own array (and, when the receive buffer is empty,
        /// straight from the socket); shorter ones stay in the receive buffer until the request is complete.
        /// </summary>
        internal const int OwnedBulkThreshold = 16384;

        /// <summary>
        /// The read loop receives a pending bulk string straight into its array when at least this much of it is missing.
        /// </summary>
        internal const int DirectReceiveThreshold = 8192;

        /// <summary>
        /// Redis's array count limit for unauthenticated clients.
        /// </summary>
        internal const int UnauthenticatedMultibulkMax = 10;

        /// <summary>
        /// Redis's bulk length limit for unauthenticated clients.
        /// </summary>
        internal const int UnauthenticatedBulkMax = 16384;

        #endregion


        #region Private-Members

        private static readonly byte[] _ErrPrefix = Encoding.ASCII.GetBytes("-ERR ");

        #endregion


        #region Public-Methods

        /// <summary>
        /// Parses an integer with Redis's <c>string2ll</c> rules: <c>0</c>, or an optional <c>-</c> followed by a digit
        /// 1 to 9 and more digits; at most 20 characters; within the range of <see cref="long"/>. No sign <c>+</c>,
        /// no leading zeros, no spaces.
        /// </summary>
        /// <param name="digits">The bytes to parse.</param>
        /// <param name="value">The value.</param>
        /// <returns>True when the bytes are a valid integer.</returns>
        internal static bool TryParseInteger(ReadOnlySpan<byte> digits, out long value)
        {
            value = 0;
            if (digits.Length == 0 || digits.Length > 20) return false;
            if (digits.Length == 1 && digits[0] == (byte)'0') return true;

            int i = 0;
            bool negative = false;
            if (digits[0] == (byte)'-')
            {
                negative = true;
                i = 1;
                if (digits.Length == 1) return false;
            }

            if (digits[i] < (byte)'1' || digits[i] > (byte)'9') return false;

            ulong v = 0;
            for (; i < digits.Length; i++)
            {
                byte b = digits[i];
                if (b < (byte)'0' || b > (byte)'9') return false;
                ulong d = (ulong)(b - (byte)'0');
                if (v > (UInt64.MaxValue - d) / 10) return false;
                v = v * 10 + d;
            }

            if (negative)
            {
                if (v > 9223372036854775808UL) return false;
                value = v == 9223372036854775808UL ? Int64.MinValue : -(long)v;
            }
            else
            {
                if (v > (ulong)Int64.MaxValue) return false;
                value = (long)v;
            }

            return true;
        }

        /// <summary>
        /// Determines whether a byte is a RESP2 or RESP3 type prefix.
        /// </summary>
        /// <param name="b">The byte.</param>
        /// <returns>True when the byte introduces a RESP value.</returns>
        internal static bool IsRespPrefix(byte b)
        {
            switch (b)
            {
                case (byte)'+':
                case (byte)'-':
                case (byte)':':
                case (byte)'$':
                case (byte)'*':
                case (byte)',':
                case (byte)'#':
                case (byte)'(':
                case (byte)'!':
                case (byte)'=':
                case (byte)'%':
                case (byte)'~':
                case (byte)'|':
                case (byte)'>':
                case (byte)'_':
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Determines whether a prefix introduces an aggregate (array, map, set, attribute, push).
        /// </summary>
        /// <param name="b">The prefix.</param>
        /// <returns>True for an aggregate prefix.</returns>
        internal static bool IsAggregatePrefix(byte b)
        {
            return b == (byte)'*' || b == (byte)'%' || b == (byte)'~' || b == (byte)'|' || b == (byte)'>';
        }

        /// <summary>
        /// Determines whether a prefix introduces a length-prefixed value (bulk string, blob error, verbatim string).
        /// </summary>
        /// <param name="b">The prefix.</param>
        /// <returns>True for a blob prefix.</returns>
        internal static bool IsBlobPrefix(byte b)
        {
            return b == (byte)'$' || b == (byte)'!' || b == (byte)'=';
        }

        /// <summary>
        /// C <c>isspace</c>: tab, line feed, vertical tab, form feed, carriage return, and space.
        /// </summary>
        /// <param name="b">The byte.</param>
        /// <returns>True for whitespace.</returns>
        internal static bool IsSpace(byte b)
        {
            return b == (byte)' ' || (b >= 9 && b <= 13);
        }

        /// <summary>
        /// Determines whether a byte is a hexadecimal digit.
        /// </summary>
        /// <param name="b">The byte.</param>
        /// <returns>True for 0-9, a-f, A-F.</returns>
        internal static bool IsHex(byte b)
        {
            return (b >= (byte)'0' && b <= (byte)'9') || (b >= (byte)'a' && b <= (byte)'f') || (b >= (byte)'A' && b <= (byte)'F');
        }

        /// <summary>
        /// Returns the value of a hexadecimal digit.
        /// </summary>
        /// <param name="b">The digit.</param>
        /// <returns>0 to 15.</returns>
        internal static int HexValue(byte b)
        {
            if (b >= (byte)'0' && b <= (byte)'9') return b - '0';
            if (b >= (byte)'a' && b <= (byte)'f') return b - 'a' + 10;
            return b - 'A' + 10;
        }

        /// <summary>
        /// Determines whether a command name is <c>POST</c> or <c>Host:</c>, compared ASCII case-insensitively.
        /// </summary>
        /// <param name="name">The command name.</param>
        /// <returns>True for a cross-protocol command.</returns>
        internal static bool IsSecurityWarning(ReadOnlySpan<byte> name)
        {
            if (name.Length == 4)
            {
                return Lower(name[0]) == (byte)'p' && Lower(name[1]) == (byte)'o' && Lower(name[2]) == (byte)'s' && Lower(name[3]) == (byte)'t';
            }

            if (name.Length == 5)
            {
                return Lower(name[0]) == (byte)'h' && Lower(name[1]) == (byte)'o' && Lower(name[2]) == (byte)'s' && Lower(name[3]) == (byte)'t' && name[4] == (byte)':';
            }

            return false;
        }

        /// <summary>
        /// Returns Redis's text for a protocol error, without <c>-ERR </c> and CRLF.
        /// </summary>
        /// <param name="kind">The error.</param>
        /// <param name="got">For <see cref="RespProtocolErrorEnum.ExpectedBulk"/>, the byte found instead of <c>$</c>.</param>
        /// <returns>The text, or null for <see cref="RespProtocolErrorEnum.SecurityWarning"/> and <see cref="RespProtocolErrorEnum.None"/>.</returns>
        internal static string ErrorText(RespProtocolErrorEnum kind, byte got)
        {
            switch (kind)
            {
                case RespProtocolErrorEnum.UnbalancedQuotes: return "Protocol error: unbalanced quotes in request";
                case RespProtocolErrorEnum.InlineTooBig: return "Protocol error: too big inline request";
                case RespProtocolErrorEnum.InvalidMultibulkLength: return "Protocol error: invalid multibulk length";
                case RespProtocolErrorEnum.UnauthenticatedMultibulkLength: return "Protocol error: unauthenticated multibulk length";
                case RespProtocolErrorEnum.InvalidBulkLength: return "Protocol error: invalid bulk length";
                case RespProtocolErrorEnum.UnauthenticatedBulkLength: return "Protocol error: unauthenticated bulk length";
                case RespProtocolErrorEnum.MultibulkCountTooBig: return "Protocol error: too big mbulk count string";
                case RespProtocolErrorEnum.BulkCountTooBig: return "Protocol error: too big bulk count string";
                case RespProtocolErrorEnum.ExpectedBulk:
                    // Redis writes line breaks in error text as spaces.
                    char c = (got == (byte)'\r' || got == (byte)'\n') ? ' ' : (char)got;
                    return "Protocol error: expected '$', got '" + c + "'";
                default:
                    return null;
            }
        }

        /// <summary>
        /// Returns the reply bytes for a protocol error: <c>-ERR </c>, the text, CRLF; empty for no text.
        /// </summary>
        /// <param name="text">The error text, or null.</param>
        /// <returns>The reply bytes.</returns>
        internal static byte[] ErrorReply(string text)
        {
            if (String.IsNullOrEmpty(text)) return Array.Empty<byte>();
            byte[] body = Encoding.Latin1.GetBytes(text);
            byte[] reply = new byte[_ErrPrefix.Length + body.Length + 2];
            Buffer.BlockCopy(_ErrPrefix, 0, reply, 0, _ErrPrefix.Length);
            Buffer.BlockCopy(body, 0, reply, _ErrPrefix.Length, body.Length);
            reply[reply.Length - 2] = (byte)'\r';
            reply[reply.Length - 1] = (byte)'\n';
            return reply;
        }

        /// <summary>
        /// Returns the telemetry <c>error.type</c> value of a protocol error.
        /// </summary>
        /// <param name="kind">The error.</param>
        /// <returns>The bounded error type.</returns>
        internal static string TelemetryErrorType(RespProtocolErrorEnum kind)
        {
            switch (kind)
            {
                case RespProtocolErrorEnum.UnbalancedQuotes: return RespTelemetry.ErrorUnbalancedQuotes;
                case RespProtocolErrorEnum.InlineTooBig: return RespTelemetry.ErrorInlineTooBig;
                case RespProtocolErrorEnum.InvalidMultibulkLength: return RespTelemetry.ErrorInvalidMultibulkLength;
                case RespProtocolErrorEnum.UnauthenticatedMultibulkLength: return RespTelemetry.ErrorUnauthenticatedMultibulkLength;
                case RespProtocolErrorEnum.ExpectedBulk: return RespTelemetry.ErrorExpectedBulk;
                case RespProtocolErrorEnum.InvalidBulkLength: return RespTelemetry.ErrorInvalidBulkLength;
                case RespProtocolErrorEnum.UnauthenticatedBulkLength: return RespTelemetry.ErrorUnauthenticatedBulkLength;
                case RespProtocolErrorEnum.MultibulkCountTooBig: return RespTelemetry.ErrorMultibulkCountTooBig;
                case RespProtocolErrorEnum.BulkCountTooBig: return RespTelemetry.ErrorBulkCountTooBig;
                default: return RespTelemetry.Unknown;
            }
        }

        #endregion


        #region Private-Methods

        private static byte Lower(byte b)
        {
            return (b >= (byte)'A' && b <= (byte)'Z') ? (byte)(b + 32) : b;
        }

        #endregion

    }
}
