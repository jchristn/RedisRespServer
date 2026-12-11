namespace Redish.Server.Models
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using RedisResp;

    /// <summary>
    /// Represents a Redis hash: field names mapped to byte values.
    /// </summary>
    /// <remarks>
    /// Field names are strings of one character per byte (Latin-1), so any field name round-trips exactly; they are
    /// small, are dictionary keys, and are matched against HSCAN patterns. Values are byte arrays, immutable once
    /// stored (a pending reply may hold one by reference): setting a field replaces its array.
    /// </remarks>
    public class HashValue : RedisValue
    {

        #region Public-Members

        /// <summary>
        /// Gets the type of this Redis value.
        /// </summary>
        /// <value>Always <see cref="RedisValueType.Hash"/>.</value>
        public override RedisValueType Type => RedisValueType.Hash;

        /// <summary>
        /// Gets the number of fields.
        /// </summary>
        public int FieldCount => Fields.Count;

        /// <summary>
        /// Gets the fields: Latin-1 field names mapped to their values.
        /// </summary>
        public ConcurrentDictionary<string, byte[]> Fields { get; private set; }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new empty hash.
        /// </summary>
        public HashValue()
        {
            Fields = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Sets a field, replacing its value when it exists.
        /// </summary>
        /// <param name="field">The field name (Latin-1).</param>
        /// <param name="value">The value, kept without a copy.</param>
        /// <returns>True when the field is new; false when an existing field was updated.</returns>
        /// <exception cref="ArgumentNullException">Thrown when field or value is null.</exception>
        public bool SetField(string field, byte[] value)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (value == null) throw new ArgumentNullException(nameof(value));
            // Commands on one key run under its lock, so the check and the write do not race.
            bool added = !Fields.ContainsKey(field);
            Fields[field] = value;
            return added;
        }

        /// <summary>
        /// Gets a field's value.
        /// </summary>
        /// <param name="field">The field name (Latin-1).</param>
        /// <returns>The value, or null when the field does not exist.</returns>
        /// <exception cref="ArgumentNullException">Thrown when field is null.</exception>
        public byte[]? GetField(string field)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            Fields.TryGetValue(field, out byte[]? value);
            return value;
        }

        /// <summary>
        /// Removes a field.
        /// </summary>
        /// <param name="field">The field name (Latin-1).</param>
        /// <returns>True when the field was removed; false when it did not exist.</returns>
        /// <exception cref="ArgumentNullException">Thrown when field is null.</exception>
        public bool RemoveField(string field)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            return Fields.TryRemove(field, out _);
        }

        /// <summary>
        /// Gets a snapshot of every field and value, as HGETALL returns them.
        /// </summary>
        /// <returns>The pairs, in no particular order.</returns>
        public List<KeyValuePair<string, byte[]>> GetAll()
        {
            return new List<KeyValuePair<string, byte[]>>(Fields);
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
