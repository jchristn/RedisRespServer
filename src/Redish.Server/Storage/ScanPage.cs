namespace Redish.Server.Storage
{
    using System.Collections.Generic;

    /// <summary>
    /// One page of a SCAN.
    /// </summary>
    public sealed class ScanPage
    {

        #region Public-Members

        /// <summary>
        /// Gets the keys on this page (before MATCH and TYPE filtering).
        /// </summary>
        public List<string> Keys { get; } = new List<string>();

        /// <summary>
        /// Gets or sets the cursor for the next page, or 0 when the scan is complete.
        /// </summary>
        public ulong NextCursor { get; set; } = 0;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ScanPage"/> class.
        /// </summary>
        public ScanPage()
        {
        }

        #endregion

    }
}
