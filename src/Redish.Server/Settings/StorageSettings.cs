namespace Redish.Server.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Storage settings.
    /// </summary>
    public class StorageSettings
    {
        /// <summary>
        /// Gets or sets the storage mode. Default <see cref="StorageModeEnum.Ram"/> (data is not persisted across
        /// restarts).
        /// </summary>
        public StorageModeEnum Mode { get; set; } = StorageModeEnum.Ram;

        /// <summary>
        /// Gets or sets the SQLite settings, used when <see cref="Mode"/> is <see cref="StorageModeEnum.Sqlite"/>.
        /// Never null; assigning null restores the defaults.
        /// </summary>
        public SqliteSettings Sqlite
        {
            get => _Sqlite;
            set => _Sqlite = value ?? new SqliteSettings();
        }

        private SqliteSettings _Sqlite = new SqliteSettings();

        /// <summary>
        /// Storage settings.
        /// </summary>
        public StorageSettings()
        {

        }
    }
}