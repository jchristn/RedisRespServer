namespace Redish.Server.Storage.Sqlite
{
    using System;
    using RedisResp;

    /// <summary>
    /// A pending change captured for one commit: the encoded value (or a deletion) and the version it was taken at.
    /// </summary>
    public sealed class PendingWrite
    {

        #region Public-Members

        /// <summary>
        /// Gets the key.
        /// </summary>
        public StorageKey Key { get; }

        /// <summary>
        /// Gets the pending entry the change was captured from.
        /// </summary>
        public PendingEntry Entry { get; }

        /// <summary>
        /// Gets the entry's version when it was captured.
        /// </summary>
        public long Version { get; }

        /// <summary>
        /// Gets the encoded value, or null for a deletion.
        /// </summary>
        public byte[]? Encoded { get; }

        /// <summary>
        /// Gets the value's type (meaningful when <see cref="Encoded"/> is not null).
        /// </summary>
        public RedisValueType Type { get; }

        /// <summary>
        /// Gets the expiration as Unix milliseconds, or null.
        /// </summary>
        public long? ExpiresAtMs { get; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Captures a pending change. Call under the key's lock, so the value is not changing while it is encoded.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="entry">The pending entry.</param>
        /// <param name="version">The entry's version now.</param>
        /// <param name="value">The entry's value now, or null for a deletion.</param>
        public PendingWrite(StorageKey key, PendingEntry entry, long version, RedisValue? value)
        {
            Key = key;
            Entry = entry;
            Version = version;
            if (value != null)
            {
                Encoded = RedisValueCodec.Encode(value);
                Type = value.Type;
                if (value.ExpiresAt.HasValue)
                {
                    ExpiresAtMs = new DateTimeOffset(DateTime.SpecifyKind(value.ExpiresAt.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                }
            }
        }

        #endregion

    }
}
