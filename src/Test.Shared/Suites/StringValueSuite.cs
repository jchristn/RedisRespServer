namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using Redish.Server.Models;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Tests for the <see cref="StringValue"/> model type and its numeric and text operations.
    /// </summary>
    public static class StringValueSuite
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private const string SuiteId = "StringValue";

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds the StringValue test suite.
        /// </summary>
        /// <returns>A configured <see cref="TestSuiteDescriptor"/>.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Cases.Sync(SuiteId, "default-empty", "Default constructor yields empty bytes and String type", () =>
                {
                    StringValue v = new StringValue();
                    Check.Equal(0, v.Data.Length);
                    Check.Equal(RedisValueType.String, v.Type);
                }),

                Cases.Sync(SuiteId, "null-becomes-empty", "Null data is normalized to empty bytes", () =>
                {
                    StringValue v = new StringValue(null);
                    Check.Equal(0, v.Data.Length);
                }),

                Cases.Sync(SuiteId, "stores-data", "Constructor keeps the array (no copy) and ToString decodes UTF-8", () =>
                {
                    byte[] data = Encoding.UTF8.GetBytes("hello w\u00F6rld");
                    StringValue v = new StringValue(data);
                    Check.True(ReferenceEquals(data, v.Data), "kept without a copy");
                    Check.Equal("hello w\u00F6rld", v.ToString());
                }),

                Cases.Sync(SuiteId, "binary", "Every byte value 0x00 to 0xFF is stored as is", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes(Latin1.AllBytes()));
                    Check.Equal(Latin1.AllBytes(), Latin1.Text(v.Data));
                }),

                Cases.Sync(SuiteId, "increment", "Increment increases a numeric value by one", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("10"));
                    Check.Equal(11L, v.Increment());
                    Check.Equal("11", Latin1.Text(v.Data));
                }),

                Cases.Sync(SuiteId, "decrement", "Decrement decreases a numeric value by one", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("10"));
                    Check.Equal(9L, v.Decrement());
                    Check.Equal("9", Latin1.Text(v.Data));
                }),

                Cases.Sync(SuiteId, "increment-by", "IncrementBy adds the specified delta", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("10"));
                    Check.Equal(15L, v.IncrementBy(5));
                    Check.Equal(5L, v.IncrementBy(-10));
                }),

                Cases.Sync(SuiteId, "increment-negative-start", "Increment works from a negative starting value", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("-3"));
                    Check.Equal(-2L, v.Increment());
                }),

                Cases.Sync(SuiteId, "increment-non-numeric-throws", "Increment on a non-numeric value throws", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("abc"));
                    Check.Throws<InvalidOperationException>(() => v.Increment());
                }),

                Cases.Sync(SuiteId, "increment-redis-rules", "Increment rejects what Redis rejects: a plus sign, spaces, leading zeros", () =>
                {
                    foreach (string text in new[] { "+1", " 1", "1 ", "01", "-0", "", "1.0", "99999999999999999999" })
                    {
                        StringValue v = new StringValue(Latin1.Bytes(text));
                        Check.Throws<InvalidOperationException>(() => v.Increment(), "[" + text + "]");
                    }
                }),

                Cases.Sync(SuiteId, "increment-overflow-throws", "IncrementBy past the 64-bit range throws OverflowException", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes(long.MaxValue.ToString()));
                    Check.Throws<OverflowException>(() => v.Increment());
                    Check.Equal(long.MaxValue.ToString(), Latin1.Text(v.Data));
                }),

                Cases.Sync(SuiteId, "decrement-non-numeric-throws", "Decrement on a non-numeric value throws", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("abc"));
                    Check.Throws<InvalidOperationException>(() => v.Decrement());
                }),

                Cases.Sync(SuiteId, "append", "Append concatenates bytes and returns the new length", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("foo"));
                    int len = v.Append(Latin1.Bytes("bar"));
                    Check.Equal(6, len);
                    Check.Equal("foobar", Latin1.Text(v.Data));
                }),

                Cases.Sync(SuiteId, "append-empty", "Append of nothing returns the current length", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("foo"));
                    Check.Equal(3, v.Append(null));
                    Check.Equal("foo", Latin1.Text(v.Data));
                }),

                Cases.Sync(SuiteId, "changes-replace-array", "Append, SetRange, and IncrementBy store a new array and leave the old one unchanged", () =>
                {
                    byte[] original = Latin1.Bytes("12");
                    StringValue v = new StringValue(original);
                    v.Append(Latin1.Bytes("3"));
                    Check.Equal("12", Latin1.Text(original), "append");
                    byte[] afterAppend = v.Data;
                    v.SetRange(0, Latin1.Bytes("9"));
                    Check.Equal("123", Latin1.Text(afterAppend), "setrange");
                    byte[] afterSetRange = v.Data;
                    v.Increment();
                    Check.Equal("923", Latin1.Text(afterSetRange), "increment");
                    Check.Equal("924", Latin1.Text(v.Data));
                }),

                Cases.Sync(SuiteId, "setrange-pads", "SetRange past the end pads with zero bytes", () =>
                {
                    StringValue v = new StringValue(Latin1.Bytes("ab"));
                    Check.Equal(6, v.SetRange(4, Latin1.Bytes("xy")));
                    Check.Equal("ab\u0000\u0000xy", Latin1.Text(v.Data));
                })
            };

            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "StringValue model",
                cases: cases);
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
