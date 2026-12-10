namespace Redish.Server.Storage.Sqlite
{
    using System.Collections.Generic;
    using RedisResp;
    using Redish.Server.Models;

    /// <summary>
    /// Estimates how much memory a cached value uses, for the cache's byte limit.
    /// </summary>
    /// <remarks>
    /// An estimate of managed memory: object and collection overhead plus two bytes per char. It only needs to be
    /// proportional to real use so <see cref="Settings.SqliteSettings.CacheMaxBytes"/> bounds the cache.
    /// </remarks>
    public static class RedisValueSizer
    {

        #region Private-Members

        private const long ObjectOverhead = 64;
        private const long StringOverhead = 26;
        private const long EntryOverhead = 32;

        #endregion


        #region Public-Methods

        /// <summary>
        /// Estimates a value's size in bytes.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The estimate.</returns>
        public static long Estimate(RedisValue value)
        {
            long size = ObjectOverhead;
            switch (value)
            {
                case StringValue s:
                    size += Str(s.Data);
                    break;
                case ListValue l:
                    foreach (string element in l.Elements) size += 8 + Str(element);
                    break;
                case SetValue set:
                    foreach (string member in set.Members) size += EntryOverhead + Str(member);
                    break;
                case HashValue h:
                    foreach (KeyValuePair<string, string> field in h.Fields) size += EntryOverhead + Str(field.Key) + Str(field.Value);
                    break;
                case SortedSetValue z:
                    foreach (KeyValuePair<string, double> member in z.Members) size += EntryOverhead + Str(member.Key) + 8;
                    break;
                case StreamValue x:
                    foreach (StreamEntry entry in x.Entries)
                    {
                        size += ObjectOverhead + Str(entry.Id);
                        foreach (KeyValuePair<string, string> field in entry.Fields) size += EntryOverhead + Str(field.Key) + Str(field.Value);
                    }
                    break;
                case JsonValue j:
                    size += Str(j.Data);
                    break;
            }

            return size;
        }

        #endregion


        #region Private-Methods

        private static long Str(string? value)
        {
            return StringOverhead + 2L * (value?.Length ?? 0);
        }

        #endregion

    }
}
