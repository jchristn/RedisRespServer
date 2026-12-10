namespace Redish.Server.Storage.Sqlite
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading.Tasks;
    using RedisResp;
    using Redish.Server.Telemetry;

    /// <summary>
    /// One logical database stored in a shared <see cref="SqliteStore"/>.
    /// </summary>
    public sealed class SqliteKeyspace : StorageBase
    {
#pragma warning disable CS8603 // Possible null reference return.
#pragma warning disable CS8601 // Possible null reference assignment.
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.

        #region Public-Members

        /// <summary>
        /// Gets the database index.
        /// </summary>
        public int Database { get; }

        /// <inheritdoc />
        public override RedisValue this[string key]
        {
            get => TryGetValue(key, out RedisValue value) ? value : null;
            set
            {
                if (value == null) TryRemove(key, out RedisValue _);
                else _Store.Put(new StorageKey(Database, key), value);
            }
        }

        /// <inheritdoc />
        public override int Count => _Store.Count(Database);

        #endregion


        #region Private-Members

        private const int SweepBatch = 1000;
        private readonly SqliteStore _Store;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="SqliteKeyspace"/> class.
        /// </summary>
        /// <param name="store">The shared store.</param>
        /// <param name="database">The database index.</param>
        public SqliteKeyspace(SqliteStore store, int database) : base(true)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            Database = database;
        }

        #endregion


        #region Public-Methods

        /// <inheritdoc />
        public override bool TryAdd(string key, RedisValue value)
        {
            if (string.IsNullOrEmpty(key) || value == null) return false;
            if (TryGetValue(key, out RedisValue _)) return false;
            _Store.Put(new StorageKey(Database, key), value);
            return true;
        }

        /// <inheritdoc />
        public override bool TryGetValue(string key, out RedisValue value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;

            StorageKey storageKey = new StorageKey(Database, key);
            if (!_Store.TryGet(storageKey, out RedisValue? found) || found == null) return false;
            if (found.IsExpired)
            {
                if (_Store.Delete(storageKey, out RedisValue? _)) RedishInstrumentation.KeysExpired(1, RedishTelemetry.TriggerPassive);
                return false;
            }

            value = found;
            return true;
        }

        /// <inheritdoc />
        public override bool TryRemove(string key, out RedisValue value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;
            bool removed = _Store.Delete(new StorageKey(Database, key), out RedisValue? found);
            value = found;
            return removed;
        }

        /// <inheritdoc />
        public override bool TryUpdate(string key, RedisValue newValue, RedisValue comparisonValue)
        {
            if (string.IsNullOrEmpty(key) || newValue == null) return false;
            StorageKey storageKey = new StorageKey(Database, key);
            if (!_Store.TryGet(storageKey, out RedisValue? current) || current == null) return false;
            if (!ReferenceEquals(current, comparisonValue) && !current.Equals(comparisonValue)) return false;
            _Store.Put(storageKey, newValue);
            return true;
        }

        /// <inheritdoc />
        public override IEnumerable<string> GetAllKeys() => _Store.Keys(Database, null);

        /// <inheritdoc />
        public override IEnumerable<string> GetActiveKeys() => _Store.Keys(Database, null);

        /// <inheritdoc />
        public override IEnumerable<string> GetKeysByPattern(string pattern)
        {
            return _Store.Keys(Database, string.IsNullOrEmpty(pattern) ? null : pattern);
        }

        /// <inheritdoc />
        public override void Clear() => _Store.Clear(Database);

        /// <inheritdoc />
        public override ScanPage Scan(ulong cursor, int count) => _Store.Scan(Database, cursor, count);

        /// <inheritdoc />
        public override string RandomKey() => _Store.RandomKey(Database);

        /// <inheritdoc />
        public override void MarkWritten(string key)
        {
            if (!string.IsNullOrEmpty(key)) _Store.MarkWritten(new StorageKey(Database, key));
        }

        /// <inheritdoc />
        public override void Commit() => _Store.Commit();

        #endregion


        #region Private-Methods

        /// <summary>
        /// Keeps the keys on dispose: they are persisted in SQLite and must survive a restart.
        /// </summary>
        protected override void ReleaseContents()
        {
        }

        /// <inheritdoc />
        protected override bool ContainsKeyInternal(string key) => TryGetValue(key, out RedisValue _);

        /// <inheritdoc />
        protected override bool TryGetValueForSweep(string key, out RedisValue value)
        {
            bool found = _Store.TryGet(new StorageKey(Database, key), out RedisValue? raw);
            value = raw;
            return found && raw != null;
        }

        /// <summary>
        /// Deletes expired keys found through the expiration index, a batch at a time, instead of walking every key.
        /// </summary>
        /// <returns>A task that completes when the pass is done.</returns>
        protected override async Task CleanupExpiredKeysAsync()
        {
            long firedTimestamp = Stopwatch.GetTimestamp();
            RedishInstrumentation.SweepStarted();
            await Task.Run(() =>
            {
                long runStart = Stopwatch.GetTimestamp();
                long snapshotEnd = 0;
                int examined = 0;
                int removed = 0;
                Exception? failure = null;
                try
                {
                    removed = _Store.SweepExpired(Database, SweepBatch, out examined);
                    snapshotEnd = Stopwatch.GetTimestamp();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    RedishInstrumentation.SweepCompleted(firedTimestamp, runStart, snapshotEnd, Stopwatch.GetTimestamp(), examined, removed, failure);
                }
            }).ConfigureAwait(false);
        }

        #endregion

    }
}
