namespace Redish.Server.Storage
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using RedisResp;
    using Redish.Server.Models;
    using Redish.Server.Telemetry;

    /// <summary>
    /// In-memory storage for one logical database: a concurrent dictionary with no global lock.
    /// </summary>
    /// <remarks>
    /// Commands are serialized per key by the server's key lock table, so this class only has to keep the dictionary
    /// itself consistent. Lookups take no lock. An expired value found by a lookup is removed only if the key still
    /// holds that value, so a concurrent write is never lost.
    /// </remarks>
    public class DictionaryStorage : StorageBase
    {
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.
#pragma warning disable CS8603 // Possible null reference return.
#pragma warning disable CS8601 // Possible null reference assignment.
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.

        #region Public-Members

        /// <summary>
        /// Gets or sets a key's value. Getting an expired value removes it and returns null.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The value, or null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when setting with a null or empty key or a null value.</exception>
        public override RedisValue this[string key]
        {
            get
            {
                return TryGetValue(key, out RedisValue value) ? value : null;
            }
            set
            {
                if (string.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
                if (value == null) throw new ArgumentNullException(nameof(value));
                _Storage[key] = value;
            }
        }

        /// <summary>
        /// Gets the number of keys, expired ones not yet removed included.
        /// </summary>
        public override int Count
        {
            get
            {
                return _Storage.Count;
            }
        }

        #endregion


        #region Private-Members

        private readonly ConcurrentDictionary<string, RedisValue> _Storage = new ConcurrentDictionary<string, RedisValue>(StringComparer.Ordinal);
        private bool _Disposed;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="DictionaryStorage"/> class.
        /// </summary>
        public DictionaryStorage() : base()
        {
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Adds a key when it is absent or its value has expired.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value.</param>
        /// <returns>True when the value was added.</returns>
        public override bool TryAdd(string key, RedisValue value)
        {
            if (string.IsNullOrEmpty(key) || value == null) return false;

            while (true)
            {
                if (_Storage.TryAdd(key, value)) return true;
                if (!_Storage.TryGetValue(key, out RedisValue existing)) continue;
                if (!existing.IsExpired) return false;
                if (_Storage.TryUpdate(key, value, existing)) return true;
            }
        }

        /// <summary>
        /// Looks up a key. An expired value is removed and reported as missing.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value, or null.</param>
        /// <returns>True when the key has a live value.</returns>
        public override bool TryGetValue(string key, out RedisValue value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;
            if (!_Storage.TryGetValue(key, out value)) return false;
            if (!value.IsExpired) return true;

            if (_Storage.TryRemove(new KeyValuePair<string, RedisValue>(key, value))) RedishInstrumentation.KeysExpired(1, RedishTelemetry.TriggerPassive);
            value = null;
            return false;
        }

        /// <summary>
        /// Removes a key.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The removed value, or null.</param>
        /// <returns>True when the key was removed.</returns>
        public override bool TryRemove(string key, out RedisValue value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;
            return _Storage.TryRemove(key, out value);
        }

        /// <summary>
        /// Replaces a key's value when it currently equals a comparison value.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="newValue">The new value.</param>
        /// <param name="comparisonValue">The value the key must hold.</param>
        /// <returns>True when the value was replaced.</returns>
        public override bool TryUpdate(string key, RedisValue newValue, RedisValue comparisonValue)
        {
            if (string.IsNullOrEmpty(key) || newValue == null) return false;
            if (!_Storage.TryGetValue(key, out RedisValue current)) return false;
            if (!ReferenceEquals(current, comparisonValue) && (current == null || !current.Equals(comparisonValue))) return false;
            return _Storage.TryUpdate(key, newValue, current);
        }

        /// <summary>
        /// Returns a snapshot of every key, taken without a lock.
        /// </summary>
        /// <returns>The keys.</returns>
        public override IEnumerable<string> GetAllKeys()
        {
            List<string> keys = new List<string>();
            foreach (KeyValuePair<string, RedisValue> entry in _Storage) keys.Add(entry.Key);
            return keys;
        }

        /// <summary>
        /// Removes every key.
        /// </summary>
        public override void Clear()
        {
            _Storage.Clear();
        }

        /// <summary>
        /// Returns a key's live value, adding one from a factory when it is absent or expired.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="valueFactory">Creates the value to add.</param>
        /// <returns>The value the key holds after the call.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null or empty, or valueFactory is null.</exception>
        public RedisValue GetOrAdd(string key, Func<string, RedisValue> valueFactory)
        {
            if (string.IsNullOrEmpty(key) || valueFactory == null) throw new ArgumentNullException();

            while (true)
            {
                if (_Storage.TryGetValue(key, out RedisValue existing))
                {
                    if (!existing.IsExpired) return existing;
                    RedisValue replacement = valueFactory(key);
                    if (_Storage.TryUpdate(key, replacement, existing)) return replacement;
                    continue;
                }

                RedisValue created = valueFactory(key);
                if (_Storage.TryAdd(key, created)) return created;
            }
        }

        /// <summary>
        /// Adds a value, or replaces a live value with the result of a factory.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="addValue">The value to add when the key is absent or expired.</param>
        /// <param name="updateValueFactory">Computes the new value from the live one.</param>
        /// <returns>The value the key holds after the call.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null or the key is empty.</exception>
        public override RedisValue AddOrUpdate(string key, RedisValue addValue, Func<string, RedisValue, RedisValue> updateValueFactory)
        {
            if (string.IsNullOrEmpty(key) || addValue == null || updateValueFactory == null) throw new ArgumentNullException();

            while (true)
            {
                if (_Storage.TryGetValue(key, out RedisValue existing))
                {
                    RedisValue next = existing.IsExpired ? addValue : updateValueFactory(key, existing);
                    if (_Storage.TryUpdate(key, next, existing)) return next;
                    continue;
                }

                if (_Storage.TryAdd(key, addValue)) return addValue;
            }
        }

        /// <summary>
        /// Releases the storage.
        /// </summary>
        public override void Dispose()
        {
            if (_Disposed) return;
            base.Dispose();
            _Disposed = true;
        }

        #endregion


        #region Private-Methods

        /// <summary>
        /// Reads a key for the expiration sweep, expired values included.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The value, or null.</param>
        /// <returns>True when the key has a value.</returns>
        protected override bool TryGetValueForSweep(string key, out RedisValue value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;
            return _Storage.TryGetValue(key, out value);
        }

        /// <summary>
        /// Returns whether a key is present, expired or not.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>True when the key is present.</returns>
        protected override bool ContainsKeyInternal(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            return _Storage.ContainsKey(key);
        }

        #endregion

#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning restore CS8601 // Possible null reference assignment.
#pragma warning restore CS8603 // Possible null reference return.
#pragma warning restore CS8625 // Cannot convert null literal to non-nullable reference type.
    }
}
