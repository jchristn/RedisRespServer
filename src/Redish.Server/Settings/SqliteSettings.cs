namespace Redish.Server.Settings
{
    using System;

    /// <summary>
    /// SQLite storage settings: SQLite holds the data and RAM is a size-limited cache in front of it.
    /// </summary>
    public class SqliteSettings
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the database file. Its directory is created if needed. Default <c>./data/redish.db</c>.
        /// </summary>
        public string DatabaseFile
        {
            get => _DatabaseFile;
            set => _DatabaseFile = string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("DatabaseFile is required.", nameof(DatabaseFile)) : value;
        }

        /// <summary>
        /// Gets or sets the most memory the cache of values may use, in bytes (estimated). Default 268435456 (256 MiB);
        /// minimum 1048576.
        /// </summary>
        public long CacheMaxBytes
        {
            get => _CacheMaxBytes;
            set => _CacheMaxBytes = value < 1048576 ? throw new ArgumentOutOfRangeException(nameof(CacheMaxBytes), "CacheMaxBytes must be at least 1048576.") : value;
        }

        /// <summary>
        /// Gets or sets how many independent caches the cache is split into by key hash, so concurrent connections
        /// rarely contend for one cache lock. Default 16; 1 to 256.
        /// </summary>
        public int CacheShards
        {
            get => _CacheShards;
            set => _CacheShards = value < 1 || value > 256 ? throw new ArgumentOutOfRangeException(nameof(CacheShards), "CacheShards must be between 1 and 256.") : value;
        }

        /// <summary>
        /// Gets or sets how durably each commit is written. Default <see cref="SqliteSynchronousEnum.Normal"/>.
        /// </summary>
        public SqliteSynchronousEnum Synchronous { get; set; } = SqliteSynchronousEnum.Normal;

        #endregion


        #region Private-Members

        private string _DatabaseFile = "./data/redish.db";
        private long _CacheMaxBytes = 268435456;
        private int _CacheShards = 16;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="SqliteSettings"/> class.
        /// </summary>
        public SqliteSettings()
        {
        }

        #endregion

    }
}
