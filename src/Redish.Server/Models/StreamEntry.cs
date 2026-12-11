namespace Redish.Server.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One entry of a Redis stream: its id and its fields.
    /// </summary>
    /// <remarks>
    /// Field names are strings of one character per byte (Latin-1), so any name round-trips exactly; values are byte
    /// arrays, immutable once stored.
    /// </remarks>
    public class StreamEntry
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the entry id, for example <c>1700000000000-1</c>.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Gets or sets the fields: Latin-1 names mapped to values, in insertion order.
        /// </summary>
        public Dictionary<string, byte[]> Fields { get; set; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new empty entry.
        /// </summary>
        public StreamEntry()
        {
        }

        #endregion


        #region Public-Methods

        #endregion


        #region Private-Methods

        #endregion

    }
}
