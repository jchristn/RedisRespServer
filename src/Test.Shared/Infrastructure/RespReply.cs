namespace Test.Shared.Infrastructure
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Parses RESP2 and RESP3 replies read as Latin-1 strings into plain values: <see cref="string"/> for simple and
    /// bulk strings, <see cref="long"/> for integers, <see cref="List{T}"/> of objects for arrays, sets, and maps
    /// (flattened), <see cref="RespError"/> for errors, and null for nulls.
    /// </summary>
    public static class RespReply
    {

        #region Public-Methods

        /// <summary>
        /// Parses the first reply in the text.
        /// </summary>
        /// <param name="text">The reply text.</param>
        /// <returns>The parsed value.</returns>
        /// <exception cref="FormatException">Thrown when the text is not a complete reply.</exception>
        public static object Parse(string text)
        {
            int position = 0;
            return ParseAt(text, ref position);
        }

        /// <summary>
        /// Parses every reply in the text, in order.
        /// </summary>
        /// <param name="text">The text holding one or more complete replies.</param>
        /// <returns>The parsed values.</returns>
        public static List<object> ParseAll(string text)
        {
            List<object> values = new List<object>();
            int position = 0;
            while (position < text.Length) values.Add(ParseAt(text, ref position));
            return values;
        }

        /// <summary>
        /// Gets whether the text holds at least the given number of complete replies.
        /// </summary>
        /// <param name="text">The text read so far.</param>
        /// <param name="count">The number of replies wanted.</param>
        /// <returns>True when complete.</returns>
        public static bool HasReplies(string text, int count)
        {
            int position = 0;
            for (int i = 0; i < count; i++)
            {
                try { ParseAt(text, ref position); }
                catch (FormatException) { return false; }
            }

            return true;
        }

        #endregion


        #region Private-Methods

        private static object ParseAt(string text, ref int position)
        {
            if (position >= text.Length) throw new FormatException("Incomplete reply.");
            char type = text[position];
            string line = ReadLine(text, ref position);
            string body = line.Substring(1);

            switch (type)
            {
                case '+':
                    return body;
                case '-':
                    return new RespError(body);
                case ':':
                    return long.Parse(body);
                case ',':
                    return body;
                case '#':
                    return body == "t";
                case '_':
                    return null;
                case '$':
                case '=':
                    int length = int.Parse(body);
                    if (length < 0) return null;
                    if (position + length + 2 > text.Length) throw new FormatException("Incomplete bulk string.");
                    string value = text.Substring(position, length);
                    position += length + 2;
                    return value;
                case '*':
                case '~':
                case '>':
                case '%':
                    int count = int.Parse(body);
                    if (count < 0) return null;
                    if (type == '%') count *= 2;
                    List<object> items = new List<object>(count);
                    for (int i = 0; i < count; i++) items.Add(ParseAt(text, ref position));
                    return items;
                default:
                    throw new FormatException("Unknown reply type '" + type + "'.");
            }
        }

        private static string ReadLine(string text, ref int position)
        {
            int end = text.IndexOf("\r\n", position, StringComparison.Ordinal);
            if (end < 0) throw new FormatException("Incomplete line.");
            string line = text.Substring(position, end - position);
            position = end + 2;
            return line;
        }

        #endregion

    }
}
