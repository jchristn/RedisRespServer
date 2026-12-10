namespace Redish.Server.Storage.Sqlite
{
    using System;

    /// <summary>
    /// A point-in-time view of the SQLite store: file sizes, the value cache, and uncommitted changes.
    /// </summary>
    public sealed class SqliteStoreStatistics
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the full path of the database file.
        /// </summary>
        public string DatabasePath { get; set; } = "";

        /// <summary>
        /// Gets or sets the size of the database file, in bytes.
        /// </summary>
        public long FileBytes { get; set; } = 0;

        /// <summary>
        /// Gets or sets the size of the write-ahead log, in bytes (0 when there is none).
        /// </summary>
        public long WalBytes { get; set; } = 0;

        /// <summary>
        /// Gets or sets the number of rows stored, across every database and including expired rows not yet swept.
        /// </summary>
        public long StoredKeys { get; set; } = 0;

        /// <summary>
        /// Gets or sets the configured cache limit, in bytes.
        /// </summary>
        public long CacheMaxBytes { get; set; } = 0;

        /// <summary>
        /// Gets or sets the estimated bytes held by the cache.
        /// </summary>
        public long CacheUsedBytes { get; set; } = 0;

        /// <summary>
        /// Gets or sets the number of values in the cache.
        /// </summary>
        public long CacheEntries { get; set; } = 0;

        /// <summary>
        /// Gets or sets the number of cache shards.
        /// </summary>
        public int CacheShards { get; set; } = 0;

        /// <summary>
        /// Gets or sets the number of cache hits since start.
        /// </summary>
        public long CacheHits { get; set; } = 0;

        /// <summary>
        /// Gets or sets the number of cache misses since start.
        /// </summary>
        public long CacheMisses { get; set; } = 0;

        /// <summary>
        /// Gets or sets the number of cache evictions since start.
        /// </summary>
        public long CacheEvictions { get; set; } = 0;

        /// <summary>
        /// Gets or sets the number of changes not yet committed.
        /// </summary>
        public int PendingWrites { get; set; } = 0;

        /// <summary>
        /// Gets or sets the SQLite synchronous mode (normal or full).
        /// </summary>
        public string Synchronous { get; set; } = "normal";

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="SqliteStoreStatistics"/> class.
        /// </summary>
        public SqliteStoreStatistics()
        {
        }

        #endregion

    }
}
