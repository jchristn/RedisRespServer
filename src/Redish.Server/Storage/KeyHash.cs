namespace Redish.Server.Storage
{
    /// <summary>
    /// The stable 63-bit hash that orders keys for SCAN cursors (FNV-1a 64 over the key's bytes, top bit cleared).
    /// </summary>
    /// <remarks>
    /// Stable across processes and platforms, because SQLite storage persists it. Keys are strings whose chars are
    /// bytes (Latin-1), so each char is hashed as one byte.
    /// </remarks>
    public static class KeyHash
    {

        #region Public-Methods

        /// <summary>
        /// Computes a key's hash.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The hash, between 0 and 2^63 - 1.</returns>
        public static ulong Compute(string key)
        {
            ulong hash = 14695981039346656037UL;
            for (int i = 0; i < key.Length; i++)
            {
                hash ^= (byte)key[i];
                hash *= 1099511628211UL;
            }

            return hash & 0x7FFFFFFFFFFFFFFFUL;
        }

        #endregion

    }
}
