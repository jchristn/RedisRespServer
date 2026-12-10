namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Redish.Server.Settings;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// SCAN: a cursor walk returns every key, MATCH, COUNT, and TYPE filter pages, and the walk ends at cursor 0.
    /// </summary>
    public static class RedishScanSuite
    {

        #region Private-Members

        private const string SuiteId = "RedishScan";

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
                Cases.Async(suiteId, "every-key-once", "A walk with no changes returns every key exactly once", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await AddKeysAsync(c, "k", 500);
                        List<string> seen = await WalkAsync(c, "COUNT", "37");
                        Check.Equal(500, seen.Count, "keys returned");
                        Check.Equal(500, new HashSet<string>(seen).Count, "distinct keys");
                    });
                }),

                Cases.Async(suiteId, "pages-bounded", "COUNT bounds the page size, and pages before the last are non-empty", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await AddKeysAsync(c, "k", 100);
                        List<object> page = (List<object>)await Pipeline.SendOneAsync(c, "SCAN", "0", "COUNT", "10");
                        List<object> keys = (List<object>)page[1];
                        Check.True(keys.Count >= 1 && keys.Count <= 11, "page of " + keys.Count);
                        Check.NotEqual("0", (string)page[0], "more pages follow");
                    });
                }),

                Cases.Async(suiteId, "match", "MATCH returns only matching keys", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await AddKeysAsync(c, "a:", 40);
                        await AddKeysAsync(c, "b:", 60);
                        List<string> seen = await WalkAsync(c, "MATCH", "a:*", "COUNT", "15");
                        Check.Equal(40, new HashSet<string>(seen).Count);
                        foreach (string key in seen) Check.True(key.StartsWith("a:"), key);
                    });
                }),

                Cases.Async(suiteId, "type", "TYPE returns only keys of that type", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await AddKeysAsync(c, "s", 20);
                        List<string[]> hashes = new List<string[]>();
                        for (int i = 0; i < 15; i++) hashes.Add(new[] { "HSET", "h" + i, "f", "v" });
                        await Pipeline.SendAsync(c, hashes);
                        List<string> seen = await WalkAsync(c, "TYPE", "hash");
                        Check.Equal(15, new HashSet<string>(seen).Count);
                        foreach (string key in seen) Check.True(key.StartsWith("h"), key);
                    });
                }),

                Cases.Async(suiteId, "empty", "SCAN of an empty database returns cursor 0 and no keys", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> page = (List<object>)await Pipeline.SendOneAsync(c, "SCAN", "0");
                        Check.Equal("0", (string)page[0]);
                        Check.Equal(0, ((List<object>)page[1]).Count);
                    });
                }),

                Cases.Async(suiteId, "invalid-cursor", "A non-numeric cursor is an error", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        object reply = await Pipeline.SendOneAsync(c, "SCAN", "abc");
                        Check.Equal("ERR invalid cursor", ((RespError)reply).Message);
                    });
                }),

                Cases.Async(suiteId, "concurrent-changes", "Keys present for the whole walk are returned while others change", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    using (RespRawClient scanner = await server.ConnectAsync())
                    using (RespRawClient writer = await server.ConnectAsync())
                    {
                        await AddKeysAsync(scanner, "stable:", 300);
                        using (CancellationTokenSource stop = new CancellationTokenSource())
                        {
                            Task churn = Task.Run(async () =>
                            {
                                int n = 0;
                                while (!stop.IsCancellationRequested)
                                {
                                    await Pipeline.SendAsync(writer, new List<string[]>
                                    {
                                        new[] { "SET", "churn:" + n, "v" },
                                        new[] { "DEL", "churn:" + (n - 5) }
                                    });
                                    n++;
                                }
                            });

                            List<string> seen = await WalkAsync(scanner, "COUNT", "20");
                            stop.Cancel();
                            await churn;

                            HashSet<string> distinct = new HashSet<string>(seen);
                            for (int i = 0; i < 300; i++) Check.True(distinct.Contains("stable:" + i), "missing stable:" + i);
                        }
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId, mode == StorageModeEnum.Ram ? "Redish SCAN" : "Redish SCAN (SQLite)", cases);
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

        private static async Task AddKeysAsync(RespRawClient client, string prefix, int count)
        {
            List<string[]> commands = new List<string[]>();
            for (int i = 0; i < count; i++) commands.Add(new[] { "SET", prefix + i, "v" + i });
            await Pipeline.SendAsync(client, commands);
        }

        private static async Task<List<string>> WalkAsync(RespRawClient client, params string[] options)
        {
            List<string> seen = new List<string>();
            string cursor = "0";
            int pages = 0;
            do
            {
                List<string> args = new List<string> { "SCAN", cursor };
                args.AddRange(options);
                List<object> page = (List<object>)await Pipeline.SendOneAsync(client, args.ToArray());
                cursor = (string)page[0];
                foreach (object key in (List<object>)page[1]) seen.Add((string)key);
                pages++;
                if (pages > 10000) throw new InvalidOperationException("SCAN did not end.");
            }
            while (cursor != "0");

            return seen;
        }

        #endregion

    }
}
