namespace Redish.Server.Models
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RedisResp;

    /// <summary>
    /// Represents a Redis stream: entries with ids, each holding fields with byte values.
    /// </summary>
    public class StreamValue : RedisValue
    {

        #region Public-Members

        /// <summary>
        /// Gets the type of this Redis value.
        /// </summary>
        /// <value>Always <see cref="RedisValueType.Stream"/>.</value>
        public override RedisValueType Type => RedisValueType.Stream;

        /// <summary>
        /// Gets the entries, oldest first.
        /// </summary>
        public List<StreamEntry> Entries { get; private set; }

        /// <summary>
        /// Gets or sets the last sequence number used for generated ids (or the highest explicit id's milliseconds).
        /// </summary>
        public long LastId { get; set; }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new empty stream.
        /// </summary>
        public StreamValue()
        {
            Entries = new List<StreamEntry>();
            LastId = 0;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Adds an entry.
        /// </summary>
        /// <param name="id">The id, or <c>*</c> to generate one from the clock and a sequence.</param>
        /// <param name="names">The field names (Latin-1).</param>
        /// <param name="values">The values, one per name, kept without copies.</param>
        /// <returns>The entry's id.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the names and values differ in number.</exception>
        public string XAdd(string id, IReadOnlyList<string> names, IReadOnlyList<byte[]> values)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            if (names == null) throw new ArgumentNullException(nameof(names));
            if (values == null) throw new ArgumentNullException(nameof(values));
            if (names.Count != values.Count) throw new ArgumentException("Field-value pairs must be provided", nameof(values));

            string actualId;
            if (id == "*")
            {
                long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                actualId = timestamp + "-" + (++LastId);
            }
            else
            {
                actualId = id;
                if (long.TryParse(id.Split('-')[0], out long idNum) && idNum > LastId) LastId = idNum;
            }

            StreamEntry entry = new StreamEntry { Id = actualId };
            for (int i = 0; i < names.Count; i++) entry.Fields[names[i]] = values[i];
            Entries.Add(entry);
            return actualId;
        }

        /// <summary>
        /// Gets the entries whose ids are within a range (compared as strings), up to a count.
        /// </summary>
        /// <param name="start">The first id, or <c>-</c> for the start.</param>
        /// <param name="end">The last id, or <c>+</c> for the end.</param>
        /// <param name="count">The most entries to return, or zero or less for all.</param>
        /// <returns>The entries.</returns>
        /// <exception cref="ArgumentNullException">Thrown when start or end is null.</exception>
        public StreamEntry[] XRange(string start = "-", string end = "+", int count = -1)
        {
            if (start == null) throw new ArgumentNullException(nameof(start));
            if (end == null) throw new ArgumentNullException(nameof(end));

            IEnumerable<StreamEntry> result = Entries.AsEnumerable();
            if (start != "-") result = result.Where(e => string.Compare(e.Id, start, StringComparison.Ordinal) >= 0);
            if (end != "+") result = result.Where(e => string.Compare(e.Id, end, StringComparison.Ordinal) <= 0);
            if (count > 0) result = result.Take(count);
            return result.ToArray();
        }

        /// <summary>
        /// Gets the number of entries.
        /// </summary>
        /// <returns>The length.</returns>
        public int XLen()
        {
            return Entries.Count;
        }

        /// <summary>
        /// Removes entries by id.
        /// </summary>
        /// <param name="ids">The ids.</param>
        /// <returns>The number removed.</returns>
        /// <exception cref="ArgumentNullException">Thrown when ids is null.</exception>
        public int XDel(params string[] ids)
        {
            if (ids == null) throw new ArgumentNullException(nameof(ids));
            int count = 0;
            foreach (string id in ids)
            {
                int index = Entries.FindIndex(e => e.Id == id);
                if (index >= 0)
                {
                    Entries.RemoveAt(index);
                    count++;
                }
            }

            return count;
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
