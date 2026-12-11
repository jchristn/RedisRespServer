namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using Redish.Server.Models;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Tests for the <see cref="SortedSetValue"/> model type and its score-ordered operations.
    /// </summary>
    public static class SortedSetValueSuite
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private const string SuiteId = "SortedSetValue";

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds the SortedSetValue test suite.
        /// </summary>
        /// <returns>A configured <see cref="TestSuiteDescriptor"/>.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Cases.Sync(SuiteId, "type", "SortedSetValue reports the SortedSet type", () =>
                {
                    Check.Equal(RedisValueType.SortedSet, new SortedSetValue().Type);
                }),

                Cases.Sync(SuiteId, "zadd-counts-new", "ZAdd returns true for a new member", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Check.Equal(2, Add(z, 100, "Alice", 85, "Bob"));
                    Check.Equal(2, z.ZCard());
                }),

                Cases.Sync(SuiteId, "zadd-update-not-counted", "ZAdd updates existing scores without counting them", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Add(z, 100, "Alice");
                    Check.Equal(0, Add(z, 120, "Alice"));
                    Check.Equal(120.0, z.ZScore(Latin1.Bytes("Alice")));
                }),

                Cases.Sync(SuiteId, "zadd-null-throws", "ZAdd with a null member throws", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Check.Throws<ArgumentNullException>(() => z.ZAdd(100, null));
                }),

                Cases.Sync(SuiteId, "members-by-content", "Members are compared by content, not by array identity", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Check.True(z.ZAdd(1, new byte[] { 0, 255 }));
                    Check.False(z.ZAdd(2, new byte[] { 0, 255 }));
                    Check.Equal(2.0, z.ZScore(new byte[] { 0, 255 }));
                }),

                Cases.Sync(SuiteId, "zscore-missing-null", "ZScore returns null for an absent member", () =>
                {
                    Check.Null(new SortedSetValue().ZScore(Latin1.Bytes("nobody")));
                }),

                Cases.Sync(SuiteId, "zrem", "ZRem removes members and counts removals", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Add(z, 1, "a", 2, "b", 3, "c");
                    Check.Equal(2, z.ZRem(Latin1.All("a", "b", "missing")));
                    Check.Equal(1, z.ZCard());
                }),

                Cases.Sync(SuiteId, "zrange-ordered", "ZRange returns members ordered by ascending score", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Add(z, 100, "Alice", 85, "Bob", 92, "Charlie");
                    Check.SequenceEqual(new[] { "Bob", "Charlie", "Alice" }, Members(z.ZRange(0, -1)));
                }),

                Cases.Sync(SuiteId, "zrange-withscores", "ZRange returns each member with its score", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Add(z, 85, "Bob", 100, "Alice");
                    List<KeyValuePair<byte[], double>> r = z.ZRange(0, -1);
                    Check.SequenceEqual(new[] { "Bob", "Alice" }, Members(r));
                    Check.Equal(85.0, r[0].Value);
                    Check.Equal(100.0, r[1].Value);
                }),

                Cases.Sync(SuiteId, "zrange-ties-by-bytes", "Equal scores are ordered by member bytes, unsigned, a prefix first", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    z.ZAdd(1, new byte[] { 0xFF });
                    z.ZAdd(1, new byte[] { 0x61, 0x62 });
                    z.ZAdd(1, new byte[] { 0x61 });
                    z.ZAdd(1, new byte[] { 0x00 });
                    Check.SequenceEqual(new[] { "\u0000", "a", "ab", "\u00FF" }, Members(z.ZRange(0, -1)));
                }),

                Cases.Sync(SuiteId, "zrange-negative", "ZRange supports negative indices", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Add(z, 1, "a", 2, "b", 3, "c");
                    Check.SequenceEqual(new[] { "c" }, Members(z.ZRange(-1, -1)));
                }),

                Cases.Sync(SuiteId, "zincrby-existing", "ZIncrBy adjusts an existing score", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Add(z, 85, "Bob");
                    Check.Equal(95.0, z.ZIncrBy(10, Latin1.Bytes("Bob")));
                }),

                Cases.Sync(SuiteId, "zincrby-new", "ZIncrBy creates a member from a zero baseline", () =>
                {
                    SortedSetValue z = new SortedSetValue();
                    Check.Equal(5.0, z.ZIncrBy(5, Latin1.Bytes("New")));
                    Check.Equal(5.0, z.ZScore(Latin1.Bytes("New")));
                })
            };

            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "SortedSetValue model",
                cases: cases);
        }

        #endregion


        #region Private-Methods

        private static int Add(SortedSetValue z, params object[] scoreMembers)
        {
            int added = 0;
            for (int i = 0; i < scoreMembers.Length; i += 2)
            {
                if (z.ZAdd(Convert.ToDouble(scoreMembers[i]), Latin1.Bytes((string)scoreMembers[i + 1]))) added++;
            }

            return added;
        }

        private static string[] Members(List<KeyValuePair<byte[], double>> range)
        {
            List<string> members = new List<string>();
            foreach (KeyValuePair<byte[], double> entry in range) members.Add(Latin1.Text(entry.Key));
            return members.ToArray();
        }

        #endregion

    }
}
