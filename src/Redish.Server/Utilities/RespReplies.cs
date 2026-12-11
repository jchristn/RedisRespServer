namespace Redish.Server.Utilities
{
    using System;
    using System.Buffers.Text;
    using System.Globalization;
    using System.Text;
    using RedisResp;

    /// <summary>
    /// Writes Redish's replies into a <see cref="RespReplyBuffer"/> where the buffer has no writer of its own: error
    /// and status lines and bulk strings from text whose characters are bytes (keys, names, and arguments decoded as
    /// Latin-1), pre-formatted reply text, and doubles in the form Redish has always sent.
    /// </summary>
    /// <remarks>
    /// The buffer's <c>AppendError(string)</c> and <c>AppendSimpleString(string)</c> encode UTF-8, and its
    /// <c>AppendDouble</c> uses Redis's shortest form; these helpers encode Latin-1 (one byte per character), so text
    /// that came from a request goes back out byte for byte.
    /// </remarks>
    public static class RespReplies
    {

        #region Public-Members

        /// <summary>
        /// The text of Redis's WRONGTYPE error, without the leading dash.
        /// </summary>
        public const string WrongType = "WRONGTYPE Operation against a key holding the wrong kind of value";

        /// <summary>
        /// The text of Redis's error for an argument that is not an integer, without the leading dash.
        /// </summary>
        public const string NotInteger = "ERR value is not an integer or out of range";

        /// <summary>
        /// The text of Redis's error for an argument that is not a float, without the leading dash.
        /// </summary>
        public const string NotFloat = "ERR value is not a valid float";

        /// <summary>
        /// The text of Redis's syntax error, without the leading dash.
        /// </summary>
        public const string SyntaxError = "ERR syntax error";

        #endregion


        #region Private-Members

        private const int StackLimit = 512;

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Appends an error reply: a dash, the text encoded as Latin-1, and CRLF.
        /// </summary>
        /// <param name="replies">The buffer.</param>
        /// <param name="message">The error text with its code, for example <c>ERR syntax error</c>.</param>
        public static void Error(RespReplyBuffer replies, string message)
        {
            Line(replies, (byte)'-', message);
        }

        /// <summary>
        /// Appends the wrong-number-of-arguments error for a command.
        /// </summary>
        /// <param name="replies">The buffer.</param>
        /// <param name="command">The command name as Redis spells it in the message, for example <c>get</c>.</param>
        public static void WrongArguments(RespReplyBuffer replies, string command)
        {
            Error(replies, "ERR wrong number of arguments for '" + command + "' command");
        }

        /// <summary>
        /// Appends a simple string reply: a plus sign, the text encoded as Latin-1, and CRLF.
        /// </summary>
        /// <param name="replies">The buffer.</param>
        /// <param name="text">The text.</param>
        public static void Status(RespReplyBuffer replies, string text)
        {
            Line(replies, (byte)'+', text);
        }

        /// <summary>
        /// Appends a bulk string whose bytes are the text's characters (Latin-1).
        /// </summary>
        /// <param name="replies">The buffer.</param>
        /// <param name="text">The text; each character must be at most U+00FF.</param>
        public static void Bulk(RespReplyBuffer replies, string text)
        {
            if (text.Length <= StackLimit)
            {
                Span<byte> bytes = stackalloc byte[text.Length];
                Encoding.Latin1.GetBytes(text, bytes);
                replies.AppendBulk(bytes);
                return;
            }

            replies.AppendBulk(Encoding.Latin1.GetBytes(text));
        }

        /// <summary>
        /// Appends a bulk string of a double formatted as .NET's shortest round-trip text, the form Redish uses for
        /// sorted-set scores.
        /// </summary>
        /// <param name="replies">The buffer.</param>
        /// <param name="value">The value.</param>
        public static void BulkScore(RespReplyBuffer replies, double value)
        {
            Bulk(replies, value.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Appends pre-formatted reply text, encoded as Latin-1 (one byte per character).
        /// </summary>
        /// <param name="replies">The buffer.</param>
        /// <param name="text">The complete RESP text, CRLFs included.</param>
        public static void Raw(RespReplyBuffer replies, string text)
        {
            if (text.Length == 0) return;
            Span<byte> target = replies.GetSpan(text.Length);
            int written = Encoding.Latin1.GetBytes(text, target);
            replies.Advance(written);
        }

        /// <summary>
        /// Appends a double in the G17 form INCRBYFLOAT replies with: RESP3 <c>,text</c>, RESP2 a bulk string, per the
        /// buffer's <see cref="RespReplyBuffer.Protocol"/>.
        /// </summary>
        /// <param name="replies">The buffer.</param>
        /// <param name="text">The formatted value.</param>
        public static void G17Double(RespReplyBuffer replies, string text)
        {
            if (replies.Protocol == RespVersionEnum.RESP3) Line(replies, (byte)',', text);
            else Bulk(replies, text);
        }

        /// <summary>
        /// Appends <c>*2</c>, a cursor as a bulk string, and an array header: the start of a SCAN-family reply.
        /// </summary>
        /// <param name="replies">The buffer.</param>
        /// <param name="cursor">The next cursor.</param>
        /// <param name="count">The number of elements that follow.</param>
        public static void ScanHeader(RespReplyBuffer replies, ulong cursor, int count)
        {
            replies.AppendArrayHeader(2);
            Span<byte> digits = stackalloc byte[20];
            Utf8Formatter.TryFormat(cursor, digits, out int written);
            replies.AppendBulk(digits.Slice(0, written));
            replies.AppendArrayHeader(count);
        }

        #endregion


        #region Private-Methods

        private static void Line(RespReplyBuffer replies, byte prefix, string text)
        {
            Span<byte> target = replies.GetSpan(text.Length + 3);
            target[0] = prefix;
            int written = Encoding.Latin1.GetBytes(text, target.Slice(1));
            target[written + 1] = (byte)'\r';
            target[written + 2] = (byte)'\n';
            replies.Advance(written + 3);
        }

        #endregion

    }
}
