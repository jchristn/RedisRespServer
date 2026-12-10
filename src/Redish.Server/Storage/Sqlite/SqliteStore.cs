namespace Redish.Server.Storage.Sqlite
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text;
    using Caching;
    using Microsoft.Data.Sqlite;
    using RedisResp;
    using Redish.Server.Security;
    using Redish.Server.Settings;
    using Redish.Server.Telemetry;

    /// <summary>
    /// SQLite storage shared by every logical database: the database file, a size-limited cache of values, and the
    /// changes not yet committed.
    /// </summary>
    /// <remarks>
    /// <para>Reads look in three places, in order: pending changes (never evicted), the cache, then SQLite (and the value
    /// read is added to the cache). Writes go to pending changes and the cache; <see cref="Commit"/> writes every pending
    /// change in one transaction. Redish commits each batch of requests before writing its replies, so an acknowledged
    /// write is in the database.</para>
    /// <para>Locking: per-key work runs under the key's stripe in the shared <see cref="KeyLockTable"/> (reentrant, so
    /// commands that already hold it pass through). <see cref="Commit"/> and <see cref="Clear"/> take the writer lock
    /// first and stripes after it; commands only take stripes. That fixed order prevents deadlock.</para>
    /// </remarks>
    public sealed class SqliteStore : IDisposable
    {

        #region Public-Members

        /// <summary>
        /// Gets the full path of the database file.
        /// </summary>
        public string DatabasePath { get; }

        #endregion


        #region Private-Members

        private const int SchemaVersion = 1;

        private readonly KeyLockTable _Locks;
        private readonly FileStream _LockFile;
        private readonly string _LockFilePath;
        private readonly string _ReaderConnectionString;
        private readonly SqliteConnection _Writer;
        private readonly object _WriterLock = new object();
        private readonly SqliteCommand _Upsert;
        private readonly SqliteCommand _Delete;
        private readonly LRUCache<StorageKey, RedisValue>[] _Caches;
        private readonly ConcurrentDictionary<StorageKey, PendingEntry> _Pending = new ConcurrentDictionary<StorageKey, PendingEntry>();
        private readonly Random _Random = new Random();
        private bool _Disposed;
        private readonly long _CacheMaxBytes;
        private readonly string _Synchronous;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Opens (creating if needed) the SQLite database.
        /// </summary>
        /// <param name="settings">SQLite settings.</param>
        /// <param name="locks">The key locks commands use.</param>
        /// <exception cref="InvalidOperationException">Thrown when another process uses the database, or the database
        /// has an unknown schema version.</exception>
        public SqliteStore(SqliteSettings settings, KeyLockTable locks)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Locks = locks ?? throw new ArgumentNullException(nameof(locks));
            _CacheMaxBytes = settings.CacheMaxBytes;
            _Synchronous = settings.Synchronous == SqliteSynchronousEnum.Full ? "full" : "normal";

            DatabasePath = Path.GetFullPath(settings.DatabaseFile);
            string? directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            // One Redish process per database: the cache and pending changes assume nobody else writes the file.
            _LockFilePath = DatabasePath + ".lock";
            try
            {
                _LockFile = new FileStream(_LockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex)
            {
                throw new InvalidOperationException("The SQLite database " + DatabasePath + " is in use by another Redish process.", ex);
            }

            try
            {
                SqliteConnectionStringBuilder builder = new SqliteConnectionStringBuilder
                {
                    DataSource = DatabasePath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = true,
                    DefaultTimeout = 30
                };
                _ReaderConnectionString = builder.ToString();

                _Writer = new SqliteConnection(_ReaderConnectionString);
                _Writer.Open();
                Execute(_Writer, "PRAGMA journal_mode=WAL;");
                Execute(_Writer, settings.Synchronous == SqliteSynchronousEnum.Full ? "PRAGMA synchronous=FULL;" : "PRAGMA synchronous=NORMAL;");
                Execute(_Writer, "PRAGMA busy_timeout=5000;");
                CreateSchema();

                _Upsert = _Writer.CreateCommand();
                _Upsert.CommandText =
                    "INSERT INTO keyspace (db, key, key_hash, type, expires_at, value) VALUES ($db, $key, $hash, $type, $expires, $value) " +
                    "ON CONFLICT (db, key) DO UPDATE SET key_hash = excluded.key_hash, type = excluded.type, expires_at = excluded.expires_at, value = excluded.value;";
                _Upsert.Parameters.Add("$db", SqliteType.Integer);
                _Upsert.Parameters.Add("$key", SqliteType.Blob);
                _Upsert.Parameters.Add("$hash", SqliteType.Integer);
                _Upsert.Parameters.Add("$type", SqliteType.Integer);
                _Upsert.Parameters.Add("$expires", SqliteType.Integer);
                _Upsert.Parameters.Add("$value", SqliteType.Blob);

                _Delete = _Writer.CreateCommand();
                _Delete.CommandText = "DELETE FROM keyspace WHERE db = $db AND key = $key;";
                _Delete.Parameters.Add("$db", SqliteType.Integer);
                _Delete.Parameters.Add("$key", SqliteType.Blob);

                _Caches = new LRUCache<StorageKey, RedisValue>[settings.CacheShards];
                long perShard = Math.Max(1, settings.CacheMaxBytes / settings.CacheShards);
                for (int i = 0; i < _Caches.Length; i++)
                {
                    LRUCache<StorageKey, RedisValue> cache = new LRUCache<StorageKey, RedisValue>(int.MaxValue, 1);
                    cache.Name = "redish-sqlite-" + i.ToString("D2");
                    cache.MaxMemoryBytes = perShard;
                    cache.SizeEstimator = RedisValueSizer.Estimate;
                    _Caches[i] = cache;
                }
            }
            catch
            {
                _Writer?.Dispose();
                _LockFile.Dispose();
                throw;
            }
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Looks up a key, including an expired value (callers decide what expiry means).
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value, or null.</param>
        /// <returns>True when the key has a value.</returns>
        public bool TryGet(StorageKey key, out RedisValue? value)
        {
            using (_Locks.AcquireOne(key.Database, key.Key))
            {
                if (_Pending.TryGetValue(key, out PendingEntry? pending))
                {
                    value = pending.Value;
                    return value != null;
                }

                LRUCache<StorageKey, RedisValue> cache = Shard(key);
                if (cache.TryGet(key, out RedisValue cached) && cached != null)
                {
                    value = cached;
                    return true;
                }

                RedisValue? loaded = Load(key);
                if (loaded != null)
                {
                    cache.TryAddReplace(key, loaded);
                    value = loaded;
                    return true;
                }

                value = null;
                return false;
            }
        }

        /// <summary>
        /// Sets a key's value (saved at the next <see cref="Commit"/>).
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value.</param>
        public void Put(StorageKey key, RedisValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            using (_Locks.AcquireOne(key.Database, key.Key))
            {
                SetPending(key, value);
                Shard(key).TryAddReplace(key, value);
            }
        }

        /// <summary>
        /// Deletes a key (saved at the next <see cref="Commit"/>).
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value removed, or null.</param>
        /// <returns>True when the key had a value.</returns>
        public bool Delete(StorageKey key, out RedisValue? value)
        {
            using (_Locks.AcquireOne(key.Database, key.Key))
            {
                bool existed = TryGet(key, out value);
                if (existed) SetPending(key, null);
                Shard(key).TryRemove(key, out RedisValue _);
                return existed;
            }
        }

        /// <summary>
        /// Records that a key's value changed in place, so it is saved at the next <see cref="Commit"/>.
        /// </summary>
        /// <param name="key">The key.</param>
        public void MarkWritten(StorageKey key)
        {
            using (_Locks.AcquireOne(key.Database, key.Key))
            {
                if (TryGet(key, out RedisValue? value) && value != null)
                {
                    SetPending(key, value);

                    // Re-adding counts the value's new size in the cache.
                    Shard(key).TryAddReplace(key, value);
                }
            }
        }

        /// <summary>
        /// Writes every pending change in one transaction. Returns when the changes made before the call are in the
        /// database (possibly committed by another thread's call).
        /// </summary>
        /// <exception cref="SqliteException">Thrown when the commit fails; the changes stay pending.</exception>
        public void Commit()
        {
            if (_Pending.IsEmpty) return;

            lock (_WriterLock)
            {
                if (_Pending.IsEmpty || _Disposed) return;
                long start = Stopwatch.GetTimestamp();

                // Snapshot each change under its key's lock, so no value is read while a command is changing it.
                List<StorageKey> keys = new List<StorageKey>(_Pending.Keys);
                List<PendingWrite> writes = new List<PendingWrite>(keys.Count);
                foreach (StorageKey key in keys)
                {
                    using (_Locks.AcquireOne(key.Database, key.Key))
                    {
                        if (!_Pending.TryGetValue(key, out PendingEntry? entry)) continue;
                        writes.Add(new PendingWrite(key, entry, entry.Version, entry.Value));
                    }
                }

                using (SqliteTransaction transaction = _Writer.BeginTransaction())
                {
                    try
                    {
                        _Upsert.Transaction = transaction;
                        _Delete.Transaction = transaction;
                        foreach (PendingWrite write in writes)
                        {
                            byte[] keyBytes = KeyBytes(write.Key.Key);
                            if (write.Encoded == null)
                            {
                                _Delete.Parameters["$db"].Value = write.Key.Database;
                                _Delete.Parameters["$key"].Value = keyBytes;
                                _Delete.ExecuteNonQuery();
                            }
                            else
                            {
                                _Upsert.Parameters["$db"].Value = write.Key.Database;
                                _Upsert.Parameters["$key"].Value = keyBytes;
                                _Upsert.Parameters["$hash"].Value = (long)KeyHash.Compute(write.Key.Key);
                                _Upsert.Parameters["$type"].Value = (int)write.Type;
                                _Upsert.Parameters["$expires"].Value = write.ExpiresAtMs.HasValue ? write.ExpiresAtMs.Value : DBNull.Value;
                                _Upsert.Parameters["$value"].Value = write.Encoded;
                                _Upsert.ExecuteNonQuery();
                            }
                        }

                        transaction.Commit();
                    }
                    catch (Exception ex)
                    {
                        RedishInstrumentation.StorageError(RedishTelemetry.StorageOperationCommit);
                        try { transaction.Rollback(); } catch { }
                        throw new InvalidOperationException("SQLite commit failed: " + ex.Message, ex);
                    }
                    finally
                    {
                        _Upsert.Transaction = null;
                        _Delete.Transaction = null;
                    }
                }

                // Drop each committed change unless the key changed again while it was being written.
                foreach (PendingWrite write in writes)
                {
                    using (_Locks.AcquireOne(write.Key.Database, write.Key.Key))
                    {
                        if (_Pending.TryGetValue(write.Key, out PendingEntry? current)
                            && ReferenceEquals(current, write.Entry)
                            && current.Version == write.Version)
                        {
                            _Pending.TryRemove(write.Key, out PendingEntry? _);
                            if (current.Value != null) Shard(write.Key).TryAddReplace(write.Key, current.Value);
                        }
                    }
                }

                RedishInstrumentation.StorageCommitted(writes.Count, start);
            }
        }

        /// <summary>
        /// Lists a database's live keys, optionally matching a pattern.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <param name="pattern">A Redis glob pattern, or null for every key.</param>
        /// <returns>The keys.</returns>
        public List<string> Keys(int database, string? pattern)
        {
            long now = NowMs();
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            string prefix = pattern == null ? "" : GlobMatcher.LiteralPrefix(pattern);

            using (SqliteConnection connection = OpenReader())
            using (SqliteCommand command = connection.CreateCommand())
            {
                StringBuilder sql = new StringBuilder("SELECT key FROM keyspace WHERE db = $db AND (expires_at IS NULL OR expires_at > $now)");
                command.Parameters.AddWithValue("$db", database);
                command.Parameters.AddWithValue("$now", now);
                if (prefix.Length > 0)
                {
                    byte[] lower = KeyBytes(prefix);
                    byte[]? upper = PrefixUpperBound(lower);
                    sql.Append(" AND key >= $lower");
                    command.Parameters.Add("$lower", SqliteType.Blob).Value = lower;
                    if (upper != null)
                    {
                        sql.Append(" AND key < $upper");
                        command.Parameters.Add("$upper", SqliteType.Blob).Value = upper;
                    }
                }

                command.CommandText = sql.ToString();
                using (SqliteDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string key = Encoding.Latin1.GetString((byte[])reader[0]);
                        if (pattern == null || GlobMatcher.IsMatch(pattern, key)) keys.Add(key);
                    }
                }
            }

            ApplyPending(database, keys, pattern, 0, ulong.MaxValue);
            return new List<string>(keys);
        }

        /// <summary>
        /// Counts a database's live keys.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <returns>The count.</returns>
        public int Count(int database)
        {
            long now = NowMs();
            long count;
            using (SqliteConnection connection = OpenReader())
            {
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT COUNT(*) FROM keyspace WHERE db = $db AND (expires_at IS NULL OR expires_at > $now);";
                    command.Parameters.AddWithValue("$db", database);
                    command.Parameters.AddWithValue("$now", now);
                    count = (long)command.ExecuteScalar()!;
                }

                foreach (KeyValuePair<StorageKey, PendingEntry> pending in _Pending)
                {
                    if (pending.Key.Database != database) continue;
                    bool pendingLive = pending.Value.Value != null && !pending.Value.Value.IsExpired;
                    bool storedLive = IsStoredLive(connection, pending.Key, now);
                    if (pendingLive && !storedLive) count++;
                    if (!pendingLive && storedLive) count--;
                }
            }

            return (int)Math.Max(0, count);
        }

        /// <summary>
        /// Returns one page of a SCAN.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <param name="cursor">The cursor.</param>
        /// <param name="count">How many keys to examine.</param>
        /// <returns>The page.</returns>
        public ScanPage Scan(int database, ulong cursor, int count)
        {
            if (count < 1) count = 10;
            long now = NowMs();
            ScanPage page = new ScanPage();

            using (SqliteConnection connection = OpenReader())
            {
                // The count smallest hashes at or after the cursor, from the database and from pending additions.
                List<ulong> hashes = new List<ulong>();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT key_hash FROM keyspace WHERE db = $db AND key_hash >= $cursor ORDER BY key_hash LIMIT $count;";
                    command.Parameters.AddWithValue("$db", database);
                    command.Parameters.AddWithValue("$cursor", (long)cursor);
                    command.Parameters.AddWithValue("$count", count);
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read()) hashes.Add((ulong)reader.GetInt64(0));
                    }
                }

                foreach (KeyValuePair<StorageKey, PendingEntry> pending in _Pending)
                {
                    if (pending.Key.Database != database || pending.Value.Value == null) continue;
                    ulong hash = KeyHash.Compute(pending.Key.Key);
                    if (hash >= cursor) hashes.Add(hash);
                }

                if (hashes.Count == 0) return page;
                hashes.Sort();
                ulong threshold = hashes[Math.Min(count, hashes.Count) - 1];

                HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT key FROM keyspace WHERE db = $db AND key_hash >= $cursor AND key_hash <= $threshold AND (expires_at IS NULL OR expires_at > $now);";
                    command.Parameters.AddWithValue("$db", database);
                    command.Parameters.AddWithValue("$cursor", (long)cursor);
                    command.Parameters.AddWithValue("$threshold", (long)threshold);
                    command.Parameters.AddWithValue("$now", now);
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read()) keys.Add(Encoding.Latin1.GetString((byte[])reader[0]));
                    }
                }

                ApplyPending(database, keys, null, cursor, threshold);
                page.Keys.AddRange(keys);

                bool more;
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT EXISTS (SELECT 1 FROM keyspace WHERE db = $db AND key_hash > $threshold);";
                    command.Parameters.AddWithValue("$db", database);
                    command.Parameters.AddWithValue("$threshold", (long)threshold);
                    more = (long)command.ExecuteScalar()! != 0;
                }

                if (!more)
                {
                    foreach (KeyValuePair<StorageKey, PendingEntry> pending in _Pending)
                    {
                        if (pending.Key.Database == database && pending.Value.Value != null && KeyHash.Compute(pending.Key.Key) > threshold)
                        {
                            more = true;
                            break;
                        }
                    }
                }

                page.NextCursor = more ? threshold + 1 : 0;
            }

            return page;
        }

        /// <summary>
        /// Returns a random live key, or null when the database is empty.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <returns>The key, or null.</returns>
        public string? RandomKey(int database)
        {
            long start;
            lock (_Random) start = _Random.NextInt64(0, long.MaxValue);

            for (int attempt = 0; attempt < 8; attempt++)
            {
                string? candidate = FirstKeyAtOrAfter(database, attempt == 0 ? start : 0, attempt);
                if (candidate == null) break;
                if (TryGet(new StorageKey(database, candidate), out RedisValue? value) && value != null && !value.IsExpired) return candidate;
            }

            foreach (KeyValuePair<StorageKey, PendingEntry> pending in _Pending)
            {
                if (pending.Key.Database == database && pending.Value.Value != null && !pending.Value.Value.IsExpired) return pending.Key.Key;
            }

            return null;
        }

        /// <summary>
        /// Deletes every key of a database (FLUSHDB).
        /// </summary>
        /// <param name="database">The database index.</param>
        public void Clear(int database)
        {
            lock (_WriterLock)
            {
                using (_Locks.AcquireAll())
                {
                    using (SqliteCommand command = _Writer.CreateCommand())
                    {
                        command.CommandText = "DELETE FROM keyspace WHERE db = $db;";
                        command.Parameters.AddWithValue("$db", database);
                        command.ExecuteNonQuery();
                    }

                    foreach (StorageKey key in new List<StorageKey>(_Pending.Keys))
                    {
                        if (key.Database == database) _Pending.TryRemove(key, out PendingEntry? _);
                    }

                    foreach (LRUCache<StorageKey, RedisValue> cache in _Caches)
                    {
                        foreach (StorageKey key in cache.GetKeys())
                        {
                            if (key.Database == database) cache.TryRemove(key, out RedisValue _);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Deletes up to <paramref name="limit"/> expired keys of a database and commits.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <param name="limit">The most keys to examine.</param>
        /// <param name="examined">The number of expired candidates examined.</param>
        /// <returns>The number of keys deleted.</returns>
        public int SweepExpired(int database, int limit, out int examined)
        {
            long now = NowMs();
            List<string> candidates = new List<string>();
            using (SqliteConnection connection = OpenReader())
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT key FROM keyspace WHERE expires_at IS NOT NULL AND expires_at <= $now AND db = $db LIMIT $limit;";
                command.Parameters.AddWithValue("$now", now);
                command.Parameters.AddWithValue("$db", database);
                command.Parameters.AddWithValue("$limit", limit);
                using (SqliteDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read()) candidates.Add(Encoding.Latin1.GetString((byte[])reader[0]));
                }
            }

            foreach (KeyValuePair<StorageKey, PendingEntry> pending in _Pending)
            {
                if (pending.Key.Database == database && pending.Value.Value != null && pending.Value.Value.IsExpired) candidates.Add(pending.Key.Key);
            }

            examined = candidates.Count;
            int removed = 0;
            foreach (string candidate in candidates)
            {
                StorageKey key = new StorageKey(database, candidate);
                using (_Locks.AcquireOne(database, candidate))
                {
                    // Checked again under the key's lock: a command may have replaced the value since.
                    if (TryGet(key, out RedisValue? value) && value != null && value.IsExpired && Delete(key, out RedisValue? _)) removed++;
                }
            }

            if (removed > 0) Commit();
            return removed;
        }

        /// <summary>
        /// Returns file sizes, cache usage, and the count of uncommitted changes.
        /// </summary>
        /// <returns>The statistics.</returns>
        public SqliteStoreStatistics Statistics()
        {
            SqliteStoreStatistics stats = new SqliteStoreStatistics
            {
                DatabasePath = DatabasePath,
                FileBytes = FileLength(DatabasePath),
                WalBytes = FileLength(DatabasePath + "-wal"),
                CacheMaxBytes = _CacheMaxBytes,
                CacheShards = _Caches.Length,
                PendingWrites = _Pending.Count,
                Synchronous = _Synchronous
            };

            foreach (LRUCache<StorageKey, RedisValue> cache in _Caches)
            {
                stats.CacheUsedBytes += cache.CurrentMemoryBytes;
                stats.CacheEntries += cache.Count();
                stats.CacheHits += cache.HitCount;
                stats.CacheMisses += cache.MissCount;
                stats.CacheEvictions += cache.EvictionCount;
            }

            using (SqliteConnection connection = OpenReader())
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM keyspace;";
                stats.StoredKeys = (long)command.ExecuteScalar()!;
            }

            return stats;
        }

        /// <summary>
        /// Commits pending changes, then closes the database and releases the lock file.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            try { Commit(); } catch { }

            lock (_WriterLock)
            {
                _Disposed = true;
                foreach (LRUCache<StorageKey, RedisValue> cache in _Caches) cache.Dispose();
                _Upsert.Dispose();
                _Delete.Dispose();
                _Writer.Dispose();
                SqliteConnection.ClearPool(new SqliteConnection(_ReaderConnectionString));
            }

            _LockFile.Dispose();
            try { File.Delete(_LockFilePath); } catch { }
        }

        #endregion


        #region Private-Methods

        private void SetPending(StorageKey key, RedisValue? value)
        {
            _Pending.AddOrUpdate(
                key,
                k => new PendingEntry(value),
                (k, existing) =>
                {
                    existing.Value = value;
                    existing.Version++;
                    return existing;
                });
        }

        private static long FileLength(string path)
        {
            try
            {
                FileInfo file = new FileInfo(path);
                return file.Exists ? file.Length : 0;
            }
            catch (IOException)
            {
                return 0;
            }
        }

        private LRUCache<StorageKey, RedisValue> Shard(StorageKey key)
        {
            return _Caches[(key.GetHashCode() & 0x7FFFFFFF) % _Caches.Length];
        }

        private RedisValue? Load(StorageKey key)
        {
            using (SqliteConnection connection = OpenReader())
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT expires_at, value FROM keyspace WHERE db = $db AND key = $key;";
                command.Parameters.AddWithValue("$db", key.Database);
                command.Parameters.Add("$key", SqliteType.Blob).Value = KeyBytes(key.Key);
                using (SqliteDataReader reader = command.ExecuteReader())
                {
                    if (!reader.Read()) return null;
                    DateTime? expiresAt = reader.IsDBNull(0) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)).UtcDateTime;
                    return RedisValueCodec.Decode((byte[])reader[1], expiresAt);
                }
            }
        }

        private bool IsStoredLive(SqliteConnection connection, StorageKey key, long now)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT EXISTS (SELECT 1 FROM keyspace WHERE db = $db AND key = $key AND (expires_at IS NULL OR expires_at > $now));";
                command.Parameters.AddWithValue("$db", key.Database);
                command.Parameters.Add("$key", SqliteType.Blob).Value = KeyBytes(key.Key);
                command.Parameters.AddWithValue("$now", now);
                return (long)command.ExecuteScalar()! != 0;
            }
        }

        private string? FirstKeyAtOrAfter(int database, long hash, int skip)
        {
            using (SqliteConnection connection = OpenReader())
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT key FROM keyspace WHERE db = $db AND key_hash >= $hash ORDER BY key_hash LIMIT 1 OFFSET $skip;";
                command.Parameters.AddWithValue("$db", database);
                command.Parameters.AddWithValue("$hash", hash);
                command.Parameters.AddWithValue("$skip", skip);
                object? result = command.ExecuteScalar();
                if (result is byte[] bytes) return Encoding.Latin1.GetString(bytes);
            }

            return hash == 0 ? null : FirstKeyAtOrAfter(database, 0, skip);
        }

        // Pending changes override what SQLite returned: deletions remove keys, additions add them (within the hash
        // range for SCAN, and matching the pattern for KEYS).
        private void ApplyPending(int database, HashSet<string> keys, string? pattern, ulong minHash, ulong maxHash)
        {
            foreach (KeyValuePair<StorageKey, PendingEntry> pending in _Pending)
            {
                if (pending.Key.Database != database) continue;
                string key = pending.Key.Key;
                RedisValue? value = pending.Value.Value;
                if (value == null || value.IsExpired)
                {
                    keys.Remove(key);
                    continue;
                }

                if (pattern != null && !GlobMatcher.IsMatch(pattern, key)) continue;
                ulong hash = KeyHash.Compute(key);
                if (hash >= minHash && hash <= maxHash) keys.Add(key);
            }
        }

        private SqliteConnection OpenReader()
        {
            SqliteConnection connection = new SqliteConnection(_ReaderConnectionString);
            connection.Open();
            return connection;
        }

        private void CreateSchema()
        {
            Execute(_Writer, "CREATE TABLE IF NOT EXISTS meta (name TEXT PRIMARY KEY, value TEXT NOT NULL);");
            Execute(_Writer,
                "CREATE TABLE IF NOT EXISTS keyspace (" +
                "db INTEGER NOT NULL, key BLOB NOT NULL, key_hash INTEGER NOT NULL, type INTEGER NOT NULL, " +
                "expires_at INTEGER NULL, value BLOB NOT NULL, PRIMARY KEY (db, key)) WITHOUT ROWID;");
            Execute(_Writer, "CREATE INDEX IF NOT EXISTS keyspace_scan ON keyspace (db, key_hash);");
            Execute(_Writer, "CREATE INDEX IF NOT EXISTS keyspace_expires ON keyspace (expires_at) WHERE expires_at IS NOT NULL;");
            Execute(_Writer, "INSERT OR IGNORE INTO meta (name, value) VALUES ('schema_version', '" + SchemaVersion + "');");

            using (SqliteCommand command = _Writer.CreateCommand())
            {
                command.CommandText = "SELECT value FROM meta WHERE name = 'schema_version';";
                string? version = command.ExecuteScalar() as string;
                if (version != SchemaVersion.ToString())
                    throw new InvalidOperationException("The SQLite database " + DatabasePath + " has schema version " + version + "; this Redish supports " + SchemaVersion + ".");
            }
        }

        private static void Execute(SqliteConnection connection, string sql)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
        }

        private static byte[] KeyBytes(string key)
        {
            // Keys are strings whose chars are bytes (arguments are decoded as Latin-1).
            return Encoding.Latin1.GetBytes(key);
        }

        private static byte[]? PrefixUpperBound(byte[] prefix)
        {
            byte[] upper = (byte[])prefix.Clone();
            for (int i = upper.Length - 1; i >= 0; i--)
            {
                if (upper[i] != 0xFF)
                {
                    upper[i]++;
                    Array.Resize(ref upper, i + 1);
                    return upper;
                }
            }

            return null;
        }

        private static long NowMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        #endregion

    }
}
