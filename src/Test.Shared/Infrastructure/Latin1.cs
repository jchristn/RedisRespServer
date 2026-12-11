namespace Test.Shared.Infrastructure
{
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// Converts between test strings and the byte values Redish stores, one byte per character (Latin-1), so a test can
    /// write any byte as a character (for example <c>"\u0000ÿ"</c>).
    /// </summary>
    public static class Latin1
    {

        #region Public-Members

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets the bytes of a string, one per character.
        /// </summary>
        /// <param name="text">The text; each character at most U+00FF.</param>
        /// <returns>The bytes, or null for null.</returns>
        public static byte[] Bytes(string text)
        {
            return text == null ? null : Encoding.Latin1.GetBytes(text);
        }

        /// <summary>
        /// Gets the bytes of several strings.
        /// </summary>
        /// <param name="texts">The texts.</param>
        /// <returns>One array per text.</returns>
        public static byte[][] All(params string[] texts)
        {
            byte[][] result = new byte[texts.Length][];
            for (int i = 0; i < texts.Length; i++) result[i] = Bytes(texts[i]);
            return result;
        }

        /// <summary>
        /// Gets the string of some bytes, one character per byte.
        /// </summary>
        /// <param name="bytes">The bytes.</param>
        /// <returns>The text, or null for null.</returns>
        public static string Text(byte[] bytes)
        {
            return bytes == null ? null : Encoding.Latin1.GetString(bytes);
        }

        /// <summary>
        /// Gets the strings of several byte arrays.
        /// </summary>
        /// <param name="values">The arrays.</param>
        /// <returns>One string per array.</returns>
        public static string[] Texts(IEnumerable<byte[]> values)
        {
            List<string> result = new List<string>();
            foreach (byte[] value in values) result.Add(Text(value));
            return result.ToArray();
        }

        /// <summary>
        /// Gets a string of every byte value, 0x00 to 0xFF, in order.
        /// </summary>
        /// <returns>The 256-character string.</returns>
        public static string AllBytes()
        {
            char[] chars = new char[256];
            for (int i = 0; i < 256; i++) chars[i] = (char)i;
            return new string(chars);
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
