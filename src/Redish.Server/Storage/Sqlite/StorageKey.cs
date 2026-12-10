namespace Redish.Server.Storage.Sqlite
{
    using System;

    /// <summary>
    /// A key in one logical database.
    /// </summary>
    public sealed class StorageKey : IEquatable<StorageKey>
    {

        #region Public-Members

        /// <summary>
        /// Gets the database index.
        /// </summary>
        public int Database { get; }

        /// <summary>
        /// Gets the key.
        /// </summary>
        public string Key { get; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="StorageKey"/> class.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <param name="key">The key.</param>
        public StorageKey(int database, string key)
        {
            Database = database;
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        #endregion


        #region Public-Methods

        /// <inheritdoc />
        public bool Equals(StorageKey? other)
        {
            return other != null && other.Database == Database && string.Equals(other.Key, Key, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj)
        {
            return Equals(obj as StorageKey);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            return HashCode.Combine(Database, StringComparer.Ordinal.GetHashCode(Key));
        }

        #endregion

    }
}
