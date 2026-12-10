namespace Redish.Server.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Storage mode.
    /// </summary>
    public enum StorageModeEnum
    {
        /// <summary>
        /// In-memory storage. Data is lost when the process stops, and the dataset must fit in RAM.
        /// </summary>
        Ram,

        /// <summary>
        /// SQLite storage: data is kept in a SQLite database file, and RAM is a size-limited cache in front of it
        /// (see <see cref="SqliteSettings"/>). The dataset is limited by disk space.
        /// </summary>
        Sqlite,
    }
}