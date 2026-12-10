namespace Redish.Server.Storage
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using RedisResp;

    /// <summary>
    /// Presents Redish's logical databases as one <see cref="StorageBase"/>: every call goes to the database selected
    /// for the command running on the calling thread.
    /// </summary>
    /// <remarks>
    /// Commands run synchronously on their connection's read loop, so <c>RedishServer</c> selects the connection's
    /// database (<see cref="Select"/>) for the duration of each command and handlers keep using one storage object.
    /// Outside a command the selection is database 0.
    /// </remarks>
    public sealed class KeyspaceRouter : StorageBase
    {
#pragma warning disable CS8603 // Possible null reference return.
#pragma warning disable CS8601 // Possible null reference assignment.

        #region Public-Members

        /// <summary>
        /// Gets the number of databases.
        /// </summary>
        public int DatabaseCount => _Databases.Count;

        /// <summary>
        /// Gets the database selected on the calling thread.
        /// </summary>
        public int CurrentDatabase => _Current.Value;

        /// <inheritdoc />
        public override RedisValue this[string key]
        {
            get => Current[key];
            set => Current[key] = value;
        }

        /// <inheritdoc />
        public override int Count => Current.Count;

        #endregion


        #region Private-Members

        private readonly List<StorageBase> _Databases;
        private readonly ThreadLocal<int> _Current = new ThreadLocal<int>(() => 0);
        private readonly Action? _Commit;
        private readonly IDisposable? _Owner;

        private StorageBase Current => _Databases[_Current.Value];

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="KeyspaceRouter"/> class.
        /// </summary>
        /// <param name="databases">One storage per database, index 0 first.</param>
        /// <param name="commit">Saves pending changes of every database, or null when storage does not persist.</param>
        /// <param name="owner">Disposed after the databases (for example the SQLite store they share), or null.</param>
        public KeyspaceRouter(List<StorageBase> databases, Action? commit, IDisposable? owner) : base(false)
        {
            if (databases == null || databases.Count == 0) throw new ArgumentException("At least one database is required.", nameof(databases));
            _Databases = databases;
            _Commit = commit;
            _Owner = owner;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Selects the database for the calling thread until the returned scope is disposed.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <returns>A scope that restores the previous selection.</returns>
        public DatabaseSelection Select(int database)
        {
            if (database < 0 || database >= _Databases.Count) throw new ArgumentOutOfRangeException(nameof(database));
            int previous = _Current.Value;
            _Current.Value = database;
            return new DatabaseSelection(_Current, previous);
        }

        /// <summary>
        /// Gets one database's storage.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <returns>The storage.</returns>
        public StorageBase Database(int database)
        {
            return _Databases[database];
        }

        /// <summary>
        /// Clears every database (FLUSHALL).
        /// </summary>
        public void ClearAll()
        {
            foreach (StorageBase database in _Databases) database.Clear();
        }

        /// <inheritdoc />
        public override bool TryAdd(string key, RedisValue value) => Current.TryAdd(key, value);

        /// <inheritdoc />
        public override bool TryGetValue(string key, out RedisValue value) => Current.TryGetValue(key, out value);

        /// <inheritdoc />
        public override bool TryRemove(string key, out RedisValue value) => Current.TryRemove(key, out value);

        /// <inheritdoc />
        public override bool TryUpdate(string key, RedisValue newValue, RedisValue comparisonValue) => Current.TryUpdate(key, newValue, comparisonValue);

        /// <inheritdoc />
        public override IEnumerable<string> GetAllKeys() => Current.GetAllKeys();

        /// <inheritdoc />
        public override void Clear() => Current.Clear();

        /// <inheritdoc />
        public override bool TryGetValue<T>(string key, out T value) => Current.TryGetValue<T>(key, out value);

        /// <inheritdoc />
        public override IEnumerable<string> GetActiveKeys() => Current.GetActiveKeys();

        /// <inheritdoc />
        public override IEnumerable<string> GetKeysByPattern(string pattern) => Current.GetKeysByPattern(pattern);

        /// <inheritdoc />
        public override ScanPage Scan(ulong cursor, int count) => Current.Scan(cursor, count);

        /// <inheritdoc />
        public override void MarkWritten(string key) => Current.MarkWritten(key);

        /// <inheritdoc />
        public override void Commit() => _Commit?.Invoke();

        /// <inheritdoc />
        public override bool Exists(string key) => Current.Exists(key);

        /// <inheritdoc />
        public override int Exists(params string[] keys) => Current.Exists(keys);

        /// <inheritdoc />
        public override RedisValueType? GetType(string key) => Current.GetType(key);

        /// <inheritdoc />
        public override bool Expire(string key, int seconds) => Current.Expire(key, seconds);

        /// <inheritdoc />
        public override bool ExpireAt(string key, DateTime expireAt) => Current.ExpireAt(key, expireAt);

        /// <inheritdoc />
        public override bool Persist(string key) => Current.Persist(key);

        /// <inheritdoc />
        public override int Ttl(string key) => Current.Ttl(key);

        /// <inheritdoc />
        public override int Del(params string[] keys) => Current.Del(keys);

        /// <inheritdoc />
        public override bool Rename(string oldKey, string newKey) => Current.Rename(oldKey, newKey);

        /// <inheritdoc />
        public override bool RenameNx(string oldKey, string newKey) => Current.RenameNx(oldKey, newKey);

        /// <inheritdoc />
        public override string RandomKey() => Current.RandomKey();

        /// <inheritdoc />
        public override RedisValue AddOrUpdate(string key, RedisValue addValue, Func<string, RedisValue, RedisValue> updateValueFactory)
            => Current.AddOrUpdate(key, addValue, updateValueFactory);

        /// <summary>
        /// Saves pending changes, then disposes every database and the shared owner.
        /// </summary>
        public override void Dispose()
        {
            try { _Commit?.Invoke(); } catch { }
            foreach (StorageBase database in _Databases) database.Dispose();
            _Owner?.Dispose();
            base.Dispose();
            _Current.Dispose();
        }

        /// <summary>
        /// Keeps the databases' keys on dispose: each database releases its own contents.
        /// </summary>
        protected override void ReleaseContents()
        {
        }

        #endregion


        #region Private-Methods

        /// <inheritdoc />
        protected override bool ContainsKeyInternal(string key) => Current.Exists(key);

        #endregion

    }
}
