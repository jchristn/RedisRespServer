namespace Redish.Server.Storage.Sqlite
{
    using RedisResp;

    /// <summary>
    /// A change to a key that has not been committed to SQLite yet: the value to write, or a deletion.
    /// </summary>
    /// <remarks>
    /// Pending entries are never evicted, so a value changed in place cannot be lost before it is saved. Changed only
    /// under the key's lock.
    /// </remarks>
    public sealed class PendingEntry
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the value to write, or null to delete the key.
        /// </summary>
        public RedisValue? Value { get; set; }

        /// <summary>
        /// Gets or sets a counter increased on every change, so a commit can tell whether the key changed again
        /// while it was being written.
        /// </summary>
        public long Version { get; set; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="PendingEntry"/> class.
        /// </summary>
        /// <param name="value">The value to write, or null to delete the key.</param>
        public PendingEntry(RedisValue? value)
        {
            Value = value;
            Version = 1;
        }

        #endregion

    }
}
