namespace Sample.RedisClient
{
    /// <summary>
    /// A key and value pair supplied to a multi-key write command.
    /// </summary>
    public class KeyValueEntry
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the key.
        /// </summary>
        public string Key { get; set; }

        /// <summary>
        /// Gets or sets the value.
        /// </summary>
        public string Value { get; set; }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="KeyValueEntry"/> class.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value.</param>
        public KeyValueEntry(string key, string value)
        {
            Key = key;
            Value = value;
        }

        #endregion


        #region Public-Methods

        #endregion


        #region Private-Methods

        #endregion

    }
}
