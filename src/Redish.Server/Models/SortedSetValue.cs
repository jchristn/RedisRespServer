namespace Redish.Server.Models
{
    using System;
    using System.Collections.Generic;
    using RedisResp;
    using Redish.Server.Utilities;

    /// <summary>
    /// Represents a Redis sorted set: unique byte-array members, each with a score.
    /// </summary>
    /// <remarks>
    /// Members are compared by content; ranges are ordered by score, then by member bytes (unsigned lexicographic), as
    /// Redis orders members with equal scores.
    /// </remarks>
    public class SortedSetValue : RedisValue
    {

        #region Public-Members

        /// <summary>
        /// Gets the type of this Redis value.
        /// </summary>
        /// <value>Always <see cref="RedisValueType.SortedSet"/>.</value>
        public override RedisValueType Type => RedisValueType.SortedSet;

        /// <summary>
        /// Gets the members and their scores, compared by content (<see cref="ByteArrayComparer"/>).
        /// </summary>
        public Dictionary<byte[], double> Members { get; private set; }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new empty sorted set.
        /// </summary>
        public SortedSetValue()
        {
            Members = new Dictionary<byte[], double>(ByteArrayComparer.Instance);
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Adds a member or updates its score.
        /// </summary>
        /// <param name="score">The score.</param>
        /// <param name="member">The member, kept without a copy.</param>
        /// <returns>True when the member is new.</returns>
        /// <exception cref="ArgumentNullException">Thrown when member is null.</exception>
        public bool ZAdd(double score, byte[] member)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            bool added = !Members.ContainsKey(member);
            Members[member] = score;
            return added;
        }

        /// <summary>
        /// Removes members.
        /// </summary>
        /// <param name="members">The members.</param>
        /// <returns>The number removed.</returns>
        /// <exception cref="ArgumentNullException">Thrown when members is null.</exception>
        public int ZRem(params byte[][] members)
        {
            if (members == null) throw new ArgumentNullException(nameof(members));
            int count = 0;
            foreach (byte[] member in members)
            {
                if (Members.Remove(member)) count++;
            }

            return count;
        }

        /// <summary>
        /// Gets a member's score.
        /// </summary>
        /// <param name="member">The member.</param>
        /// <returns>The score, or null when the member is absent.</returns>
        /// <exception cref="ArgumentNullException">Thrown when member is null.</exception>
        public double? ZScore(byte[] member)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            return Members.TryGetValue(member, out double score) ? score : null;
        }

        /// <summary>
        /// Gets the number of members.
        /// </summary>
        /// <returns>The cardinality.</returns>
        public int ZCard()
        {
            return Members.Count;
        }

        /// <summary>
        /// Gets the members by rank from start to stop, inclusive, ordered by score and then by member bytes; negative
        /// ranks count from the end, and out-of-range ranks are clamped.
        /// </summary>
        /// <param name="start">The first rank.</param>
        /// <param name="stop">The last rank.</param>
        /// <returns>The members (the stored arrays) with their scores.</returns>
        public List<KeyValuePair<byte[], double>> ZRange(int start, int stop)
        {
            List<KeyValuePair<byte[], double>> sorted = new List<KeyValuePair<byte[], double>>(Members);
            List<KeyValuePair<byte[], double>> result = new List<KeyValuePair<byte[], double>>();
            if (sorted.Count == 0) return result;

            sorted.Sort(CompareEntries);
            if (start < 0) start = sorted.Count + start;
            if (stop < 0) stop = sorted.Count + stop;
            start = Math.Max(0, Math.Min(start, sorted.Count - 1));
            stop = Math.Max(0, Math.Min(stop, sorted.Count - 1));
            if (start > stop) return result;

            for (int i = start; i <= stop; i++) result.Add(sorted[i]);
            return result;
        }

        /// <summary>
        /// Adds to a member's score, creating the member at zero first when absent.
        /// </summary>
        /// <param name="increment">The amount to add.</param>
        /// <param name="member">The member, kept without a copy when new.</param>
        /// <returns>The new score.</returns>
        /// <exception cref="ArgumentNullException">Thrown when member is null.</exception>
        public double ZIncrBy(double increment, byte[] member)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            double newScore = (Members.TryGetValue(member, out double currentScore) ? currentScore : 0) + increment;
            Members[member] = newScore;
            return newScore;
        }

        #endregion


        #region Private-Methods

        private static int CompareEntries(KeyValuePair<byte[], double> a, KeyValuePair<byte[], double> b)
        {
            int byScore = a.Value.CompareTo(b.Value);
            return byScore != 0 ? byScore : ByteArrayComparer.Instance.Compare(a.Key, b.Key);
        }

        #endregion

    }
}
