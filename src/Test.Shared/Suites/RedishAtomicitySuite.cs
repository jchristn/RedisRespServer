namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Redish.Server.Settings;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Commands are atomic with respect to other commands on the same keys: concurrent read-modify-write commands from
    /// many connections lose no updates.
    /// </summary>
    public static class RedishAtomicitySuite
    {

        #region Private-Members

        private const string SuiteId = "RedishAtomicity";
        private const int Connections = 8;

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
                Cases.Async(suiteId, "incr", Connections + " connections x 1,000 INCR on one key gives exactly 8,000", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    {
                        await RunConcurrentlyAsync(server, i =>
                        {
                            List<string[]> commands = new List<string[]>();
                            for (int n = 0; n < 1000; n++) commands.Add(new[] { "INCR", "counter" });
                            return commands;
                        });

                        using (RespRawClient client = await server.ConnectAsync())
                        {
                            Check.Equal("8000", (string)await Pipeline.SendOneAsync(client, "GET", "counter"));
                        }
                    }
                }),

                Cases.Async(suiteId, "hset", "Concurrent HSET of distinct fields loses none", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    {
                        await RunConcurrentlyAsync(server, i =>
                        {
                            List<string[]> commands = new List<string[]>();
                            for (int n = 0; n < 250; n++) commands.Add(new[] { "HSET", "h", "f" + i + "-" + n, "v" });
                            return commands;
                        });

                        using (RespRawClient client = await server.ConnectAsync())
                        {
                            Check.Equal((long)(Connections * 250), (long)await Pipeline.SendOneAsync(client, "HLEN", "h"));
                        }
                    }
                }),

                Cases.Async(suiteId, "rpush", "Concurrent RPUSH to one list loses no elements", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    {
                        await RunConcurrentlyAsync(server, i =>
                        {
                            List<string[]> commands = new List<string[]>();
                            for (int n = 0; n < 250; n++) commands.Add(new[] { "RPUSH", "l", i + "-" + n });
                            return commands;
                        });

                        using (RespRawClient client = await server.ConnectAsync())
                        {
                            Check.Equal((long)(Connections * 250), (long)await Pipeline.SendOneAsync(client, "LLEN", "l"));
                        }
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId, mode == StorageModeEnum.Ram ? "Redish command atomicity" : "Redish command atomicity (SQLite)", cases);
        }

        #endregion


        #region Private-Methods

        private static async Task RunConcurrentlyAsync(ServerFixture server, Func<int, List<string[]>> commandsFor)
        {
            List<Task> tasks = new List<Task>();
            for (int i = 0; i < Connections; i++)
            {
                int index = i;
                tasks.Add(Task.Run(async () =>
                {
                    using (RespRawClient client = await server.ConnectAsync())
                    {
                        List<object> replies = await Pipeline.SendAsync(client, commandsFor(index));
                        foreach (object reply in replies) Check.False(reply is RespError, "error reply: " + reply);
                    }
                }));
            }

            await Task.WhenAll(tasks);
        }

        #endregion

    }
}
