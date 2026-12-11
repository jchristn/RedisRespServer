namespace Redish.Server.Models
{
    using System;
    using System.Text;
    using RedisResp;

    /// <summary>
    /// Represents a JSON document, stored as the bytes it was set with.
    /// </summary>
    /// <remarks>
    /// The document is kept as sent (no parsed form), so it round-trips byte for byte. Paths other than the root are
    /// not interpreted: they act on the whole document. The array is immutable once stored: setting the document
    /// replaces it.
    /// </remarks>
    public class JsonValue : RedisValue
    {

        #region Public-Members

        /// <summary>
        /// Gets the type of this Redis value.
        /// </summary>
        /// <value>Always <see cref="RedisValueType.Json"/>.</value>
        public override RedisValueType Type => RedisValueType.Json;

        /// <summary>
        /// Gets or sets the document's bytes. Never null; null is stored as the empty object <c>{}</c>.
        /// </summary>
        public byte[] Data
        {
            get { return _Data; }
            set { _Data = value ?? EmptyObject(); }
        }

        #endregion


        #region Private-Members

        private static readonly byte[] _EmptyObject = new byte[] { (byte)'{', (byte)'}' };
        private byte[] _Data;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new document, by default the empty object <c>{}</c>.
        /// </summary>
        /// <param name="jsonData">The document's bytes, kept without a copy; null for <c>{}</c>.</param>
        public JsonValue(byte[]? jsonData = null)
        {
            _Data = jsonData ?? EmptyObject();
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Sets the document.
        /// </summary>
        /// <param name="path">The path; only the root (<c>.</c>) is distinguished.</param>
        /// <param name="value">The new document's bytes, kept without a copy.</param>
        /// <param name="conditions"><c>NX</c> to set only when no document exists, <c>XX</c> only when one does, or null.</param>
        /// <returns>True when the document was set.</returns>
        /// <exception cref="ArgumentNullException">Thrown when path or value is null.</exception>
        public bool JsonSet(string path, byte[] value, string? conditions = null)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (value == null) throw new ArgumentNullException(nameof(value));

            if (path == ".")
            {
                bool empty = _Data.Length == 0 || _Data.AsSpan().SequenceEqual(_EmptyObject);
                if (conditions == "NX" && !empty) return false;
                if (conditions == "XX" && empty) return false;
            }

            _Data = value;
            return true;
        }

        /// <summary>
        /// Gets the document.
        /// </summary>
        /// <param name="path">The path; every path returns the whole document.</param>
        /// <returns>The document's bytes (the stored array).</returns>
        /// <exception cref="ArgumentNullException">Thrown when path is null.</exception>
        public byte[]? JsonGet(string path = ".")
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            return _Data;
        }

        /// <summary>
        /// Resets the document to the empty object.
        /// </summary>
        /// <param name="path">The path; every path resets the whole document.</param>
        /// <returns>The number of paths deleted: 1.</returns>
        /// <exception cref="ArgumentNullException">Thrown when path is null.</exception>
        public int JsonDel(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            _Data = EmptyObject();
            return 1;
        }

        /// <summary>
        /// Returns the document decoded as UTF-8, for display.
        /// </summary>
        /// <returns>The text.</returns>
        public override string ToString()
        {
            return Encoding.UTF8.GetString(_Data);
        }

        #endregion


        #region Private-Methods

        private static byte[] EmptyObject()
        {
            return new byte[] { (byte)'{', (byte)'}' };
        }

        #endregion

    }
}
