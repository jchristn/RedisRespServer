namespace Redish.Server.Models
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RedisResp;
    using Redish.Server.Utilities;

    /// <summary>
    /// Represents a Redis set: unique byte-array members, compared by content.
    /// </summary>
    public class SetValue : RedisValue
    {

        #region Public-Members

        /// <summary>
        /// Gets the type of this Redis value.
        /// </summary>
        /// <value>Always <see cref="RedisValueType.Set"/>.</value>
        public override RedisValueType Type => RedisValueType.Set;

        /// <summary>
        /// Gets the members, compared by content (<see cref="ByteArrayComparer"/>).
        /// </summary>
        public HashSet<byte[]> Members { get; private set; }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new empty set.
        /// </summary>
        public SetValue()
        {
            Members = new HashSet<byte[]>(ByteArrayComparer.Instance);
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Adds members.
        /// </summary>
        /// <param name="values">The members, kept without copies.</param>
        /// <returns>The number of members that were not already present.</returns>
        /// <exception cref="ArgumentNullException">Thrown when values is null.</exception>
        public int SAdd(params byte[][] values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            int count = 0;
            foreach (byte[] value in values)
            {
                if (Members.Add(value)) count++;
            }

            return count;
        }

        /// <summary>
        /// Removes members.
        /// </summary>
        /// <param name="values">The members.</param>
        /// <returns>The number removed.</returns>
        /// <exception cref="ArgumentNullException">Thrown when values is null.</exception>
        public int SRem(params byte[][] values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            int count = 0;
            foreach (byte[] value in values)
            {
                if (Members.Remove(value)) count++;
            }

            return count;
        }

        /// <summary>
        /// Gets whether a member is present.
        /// </summary>
        /// <param name="member">The member.</param>
        /// <returns>True when present.</returns>
        public bool SIsMember(byte[] member)
        {
            return Members.Contains(member);
        }

        /// <summary>
        /// Gets every member.
        /// </summary>
        /// <returns>The members (the stored arrays).</returns>
        public byte[][] SMembers()
        {
            return Members.ToArray();
        }

        /// <summary>
        /// Gets the number of members.
        /// </summary>
        /// <returns>The cardinality.</returns>
        public int SCard()
        {
            return Members.Count;
        }

        /// <summary>
        /// Removes and returns a member.
        /// </summary>
        /// <returns>The member, or null when the set is empty.</returns>
        public byte[]? SPop()
        {
            if (Members.Count == 0) return null;
            byte[] member = Members.First();
            Members.Remove(member);
            return member;
        }

        /// <summary>
        /// Gets up to count random members (possibly repeated), without removing them.
        /// </summary>
        /// <param name="count">The number wanted.</param>
        /// <returns>The members.</returns>
        /// <exception cref="ArgumentException">Thrown when count is negative.</exception>
        public byte[][] SRandMember(int count = 1)
        {
            if (count < 0) throw new ArgumentException("Count cannot be negative.", nameof(count));
            if (Members.Count == 0) return Array.Empty<byte[]>();

            byte[][] members = Members.ToArray();
            int take = Math.Min(count, members.Length);
            byte[][] result = new byte[take][];
            for (int i = 0; i < take; i++) result[i] = members[Random.Shared.Next(members.Length)];
            return result;
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
