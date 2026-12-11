namespace Redish.Server.Utilities
{
    using System;
    using System.Buffers.Text;
    using System.Globalization;

    /// <summary>
    /// Parses and formats numbers in command arguments and stored values with Redis's rules, straight from bytes.
    /// </summary>
    public static class RedisNumber
    {

        #region Public-Members

        /// <summary>
        /// The longest text accepted as a double, as Redis's <c>MAX_LONG_DOUBLE_CHARS</c>.
        /// </summary>
        public const int MaxDoubleChars = 5 * 1024;

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Parses a signed 64-bit integer as Redis's <c>string2ll</c> does: an optional minus sign and digits, with no
        /// plus sign, spaces, or leading zeros, and no overflow.
        /// </summary>
        /// <param name="text">The bytes.</param>
        /// <param name="value">The value when parsed.</param>
        /// <returns>True when the bytes are an integer in range.</returns>
        public static bool TryParseInt64(ReadOnlySpan<byte> text, out long value)
        {
            value = 0;
            if (text.Length == 0 || text.Length > 20) return false;
            if (text.Length == 1 && text[0] == (byte)'0') return true;

            int position = 0;
            bool negative = false;
            if (text[0] == (byte)'-')
            {
                negative = true;
                position = 1;
                if (text.Length == 1) return false;
            }

            if (text[position] < (byte)'1' || text[position] > (byte)'9') return false;

            ulong magnitude = 0;
            for (; position < text.Length; position++)
            {
                byte c = text[position];
                if (c < (byte)'0' || c > (byte)'9') return false;
                if (magnitude > (ulong.MaxValue - (ulong)(c - '0')) / 10) return false;
                magnitude = magnitude * 10 + (ulong)(c - '0');
            }

            if (negative)
            {
                if (magnitude > (ulong)long.MaxValue + 1) return false;
                value = magnitude == (ulong)long.MaxValue + 1 ? long.MinValue : -(long)magnitude;
                return true;
            }

            if (magnitude > long.MaxValue) return false;
            value = (long)magnitude;
            return true;
        }

        /// <summary>
        /// Parses a double as Redis's <c>string2d</c> does: no leading or trailing spaces, no other trailing text, and
        /// not NaN. <c>inf</c>, <c>+inf</c>, <c>-inf</c>, and <c>infinity</c> are accepted in any case.
        /// </summary>
        /// <param name="text">The bytes.</param>
        /// <param name="value">The value when parsed.</param>
        /// <returns>True when the bytes are a number.</returns>
        public static bool TryParseDouble(ReadOnlySpan<byte> text, out double value)
        {
            value = 0;
            if (text.Length == 0 || text.Length > MaxDoubleChars) return false;
            if (IsSpace(text[0]) || IsSpace(text[text.Length - 1])) return false;

            Span<char> chars = text.Length <= 256 ? stackalloc char[text.Length] : new char[text.Length];
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] >= 0x80) return false;
                chars[i] = (char)text[i];
            }

            ReadOnlySpan<char> body = chars;
            bool negative = false;
            if (body[0] == '+' || body[0] == '-')
            {
                negative = body[0] == '-';
                body = body.Slice(1);
            }

            if (body.Equals("inf", StringComparison.OrdinalIgnoreCase) || body.Equals("infinity", StringComparison.OrdinalIgnoreCase))
            {
                value = negative ? double.NegativeInfinity : double.PositiveInfinity;
                return true;
            }

            if (body.Length == 0 || !(char.IsAsciiDigit(body[0]) || body[0] == '.')) return false;
            if (!double.TryParse(chars, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
            // Out of range: strtod reports ERANGE with an infinite result, which Redis rejects.
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        /// <summary>
        /// Formats an integer as its decimal bytes, the form Redis stores a counter in.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>A new array of ASCII digits.</returns>
        public static byte[] ToBytes(long value)
        {
            Span<byte> digits = stackalloc byte[20];
            Utf8Formatter.TryFormat(value, digits, out int written);
            return digits.Slice(0, written).ToArray();
        }

        #endregion


        #region Private-Methods

        private static bool IsSpace(byte c)
        {
            return c == (byte)' ' || c == (byte)'\t' || c == (byte)'\n' || c == (byte)'\r' || c == (byte)'\v' || c == (byte)'\f';
        }

        #endregion

    }
}
