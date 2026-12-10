namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Redish.Server.Settings;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Logical databases: SELECT isolates keys, FLUSHDB clears one database, FLUSHALL clears all, and DBSIZE and INFO
    /// keyspace count each database.
    /// </summary>
    public static class RedishDatabasesSuite
    {

        #region Private-Members

        private const string SuiteId = "RedishDatabases";

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds the suite.
        /// </summary>
        /// <param name="mode">The storage mode; SQLite suites get a <c>.Sqlite</c> id suffix.</param>
        /// <returns>The suite descriptor.</returns>
        public static TestSuiteDescriptor Build(StorageModeEnum mode = StorageModeEnum.Ram)
        {
            string suiteId = mode == StorageModeEnum.Ram ? SuiteId : SuiteId + ".Sqlite";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Cases.Async(suiteId, "select-isolation", "A key in one database is invisible in another", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "SET", "k", "zero" },
                            new[] { "SELECT", "1" },
                            new[] { "GET", "k" },
                            new[] { "SET", "k", "one" },
                            new[] { "SELECT", "0" },
                            new[] { "GET", "k" },
                            new[] { "SELECT", "1" },
                            new[] { "GET", "k" }
                        });
                        Check.Null(replies[2], "db1 before SET");
                        Check.Equal("zero", (string)replies[5]);
                        Check.Equal("one", (string)replies[7]);
                    });
                }),

                Cases.Async(suiteId, "select-per-connection", "Each connection has its own selected database", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    using (RespRawClient a = await server.ConnectAsync())
                    using (RespRawClient b = await server.ConnectAsync())
                    {
                        await Pipeline.SendAsync(a, new List<string[]> { new[] { "SELECT", "3" }, new[] { "SET", "k", "three" } });
                        Check.Null(await Pipeline.SendOneAsync(b, "GET", "k"), "connection b reads db0");
                        Check.Equal("three", (string)await Pipeline.SendOneAsync(a, "GET", "k"));
                    }
                }),

                Cases.Async(suiteId, "flushdb-scope", "FLUSHDB clears only the selected database", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "SET", "a", "1" },
                            new[] { "SELECT", "1" },
                            new[] { "SET", "b", "1" },
                            new[] { "SET", "c", "1" },
                            new[] { "FLUSHDB" },
                            new[] { "DBSIZE" },
                            new[] { "SELECT", "0" },
                            new[] { "DBSIZE" },
                            new[] { "GET", "a" }
                        });
                        Check.Equal(0L, (long)replies[5], "db1 after FLUSHDB");
                        Check.Equal(1L, (long)replies[7], "db0 untouched");
                        Check.Equal("1", (string)replies[8]);
                    });
                }),

                Cases.Async(suiteId, "flushall", "FLUSHALL clears every database", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "SET", "a", "1" },
                            new[] { "SELECT", "2" },
                            new[] { "SET", "b", "1" },
                            new[] { "FLUSHALL" },
                            new[] { "DBSIZE" },
                            new[] { "SELECT", "0" },
                            new[] { "DBSIZE" }
                        });
                        Check.Equal("OK", (string)replies[3]);
                        Check.Equal(0L, (long)replies[4]);
                        Check.Equal(0L, (long)replies[6]);
                    });
                }),

                Cases.Async(suiteId, "dbsize-and-info", "DBSIZE and INFO keyspace count each database", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "SET", "a", "1" },
                            new[] { "SELECT", "1" },
                            new[] { "SET", "b", "1" },
                            new[] { "SET", "c", "1" },
                            new[] { "DBSIZE" },
                            new[] { "INFO", "keyspace" }
                        });
                        Check.Equal(2L, (long)replies[4]);
                        string info = (string)replies[5];
                        Check.StringContains("db0:keys=1,", info);
                        Check.StringContains("db1:keys=2,", info);
                    });
                }),

                Cases.Async(suiteId, "select-out-of-range", "SELECT beyond DatabaseCount is refused", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        object reply = await Pipeline.SendOneAsync(c, "SELECT", "16");
                        Check.True(reply is RespError, "error reply");
                    });
                }),

                Cases.Async(suiteId, "reset-selects-db0", "RESET returns the connection to database 0", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "SELECT", "5" },
                            new[] { "SET", "k", "five" },
                            new[] { "RESET" },
                            new[] { "GET", "k" }
                        });
                        Check.Equal("RESET", (string)replies[2]);
                        Check.Null(replies[3]);
                    });
                })
            };

            return new TestSuiteDescriptor(suiteId, mode == StorageModeEnum.Ram ? "Redish logical databases" : "Redish logical databases (SQLite)", cases);
        }

        #endregion


        #region Private-Methods

        private static async Task WithClient(StorageModeEnum mode, Func<RespRawClient, Task> body)
        {
            using (ServerFixture server = await ServerFixture.StartAsync(mode))
            using (RespRawClient client = await server.ConnectAsync())
            {
                await body(client);
            }
        }

        #endregion

    }
}
