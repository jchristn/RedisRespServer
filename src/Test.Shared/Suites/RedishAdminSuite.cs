namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Redish.Server.Settings;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Operator-facing commands the dashboard depends on: INFO sections (clients, stats, persistence) and CLIENT KILL.
    /// </summary>
    public static class RedishAdminSuite
    {

        #region Private-Members

        private const string SuiteId = "RedishAdmin";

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
                Cases.Async(suiteId, "info-default-sections", "INFO with no section returns every section", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await Pipeline.SendOneAsync(c, "SET", "k", "v");
                        string info = (string)await Pipeline.SendOneAsync(c, "INFO");
                        foreach (string section in new[] { "# Server", "# Clients", "# Memory", "# Persistence", "# Stats", "# Replication", "# CPU", "# Keyspace" })
                        {
                            Check.StringContains(section, info);
                        }

                        Check.StringContains("redish_version:", info);
                        Check.StringContains("connected_clients:1", info);
                        Check.StringContains("db0:keys=1,", info);
                    });
                }),

                Cases.Async(suiteId, "info-multiple-sections", "INFO accepts several sections and ignores unknown ones", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        string info = (string)await Pipeline.SendOneAsync(c, "INFO", "clients", "nonsense", "stats");
                        Check.StringContains("# Clients", info);
                        Check.StringContains("# Stats", info);
                        Check.False(info.Contains("# Server"), "server section not requested");
                    });
                }),

                Cases.Async(suiteId, "info-commands-processed", "INFO stats counts processed commands", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await Pipeline.SendAsync(c, new List<string[]> { new[] { "PING" }, new[] { "PING" }, new[] { "PING" } });
                        string info = (string)await Pipeline.SendOneAsync(c, "INFO", "stats");
                        long processed = ReadField(info, "total_commands_processed");
                        Check.True(processed >= 4, "at least the three PINGs and this INFO, got " + processed);
                    });
                }),

                Cases.Async(suiteId, "info-persistence", "INFO persistence reports the storage mode", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await Pipeline.SendOneAsync(c, "SET", "k", "v");
                        string info = (string)await Pipeline.SendOneAsync(c, "INFO", "persistence");
                        if (mode == StorageModeEnum.Ram)
                        {
                            Check.StringContains("redish_storage_mode:ram", info);
                            Check.False(info.Contains("redish_sqlite_path"), "no SQLite fields in RAM mode");
                        }
                        else
                        {
                            Check.StringContains("redish_storage_mode:sqlite", info);
                            Check.StringContains("redish_sqlite_path:", info);
                            Check.True(ReadField(info, "redish_sqlite_file_bytes") > 0, "database file has a size");
                            Check.Equal(1L, ReadField(info, "redish_sqlite_stored_keys"), "the committed key");
                            Check.StringContains("redish_cache_hit_ratio:", info);
                        }
                    });
                }),

                Cases.Async(suiteId, "client-kill-id", "CLIENT KILL ID closes that client and returns 1", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    using (RespRawClient admin = await server.ConnectAsync())
                    using (RespRawClient victim = await server.ConnectAsync())
                    {
                        long victimId = (long)await Pipeline.SendOneAsync(victim, "CLIENT", "ID");
                        object reply = await Pipeline.SendOneAsync(admin, "CLIENT", "KILL", "ID", victimId.ToString());
                        Check.Equal(1L, (long)reply);
                        await WaitUntilGone(admin, victimId);
                    }
                }),

                Cases.Async(suiteId, "client-kill-skipme", "CLIENT KILL skips the caller unless SKIPME no", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        long selfId = (long)await Pipeline.SendOneAsync(c, "CLIENT", "ID");
                        object skipped = await Pipeline.SendOneAsync(c, "CLIENT", "KILL", "ID", selfId.ToString());
                        Check.Equal(0L, (long)skipped, "default SKIPME yes");
                        Check.Equal("PONG", (string)await Pipeline.SendOneAsync(c, "PING"));
                    });
                }),

                Cases.Async(suiteId, "client-kill-addr", "CLIENT KILL ip:port (old form) closes the client", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    using (RespRawClient admin = await server.ConnectAsync())
                    using (RespRawClient victim = await server.ConnectAsync())
                    {
                        long victimId = (long)await Pipeline.SendOneAsync(victim, "CLIENT", "ID");
                        string list = (string)await Pipeline.SendOneAsync(admin, "CLIENT", "LIST");
                        string addr = AddressOf(list, victimId);
                        Check.Equal("OK", (string)await Pipeline.SendOneAsync(admin, "CLIENT", "KILL", addr));
                        await WaitUntilGone(admin, victimId);
                    }
                }),

                Cases.Async(suiteId, "client-laddr", "CLIENT LIST and CLIENT INFO report laddr, and CLIENT KILL LADDR closes clients on that address", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    using (RespRawClient admin = await server.ConnectAsync())
                    using (RespRawClient victim = await server.ConnectAsync())
                    {
                        string info = (string)await Pipeline.SendOneAsync(admin, "CLIENT", "INFO");
                        Check.StringContains("laddr=127.0.0.1:" + server.Port + " ", info, "CLIENT INFO laddr");
                        string list = (string)await Pipeline.SendOneAsync(admin, "CLIENT", "LIST");
                        Check.StringContains("laddr=127.0.0.1:" + server.Port + " ", list, "CLIENT LIST laddr");
                        long victimId = (long)await Pipeline.SendOneAsync(victim, "CLIENT", "ID");
                        Check.Equal(0L, (long)await Pipeline.SendOneAsync(admin, "CLIENT", "KILL", "LADDR", "127.0.0.1:1"), "no client on another address");
                        Check.Equal(1L, (long)await Pipeline.SendOneAsync(admin, "CLIENT", "KILL", "LADDR", "127.0.0.1:" + server.Port), "the other client, not the caller");
                        await WaitUntilGone(admin, victimId);
                    }
                }),

                Cases.Async(suiteId, "client-kill-errors", "CLIENT KILL rejects unknown clients and bad filters", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        object noSuch = await Pipeline.SendOneAsync(c, "CLIENT", "KILL", "203.0.113.1:1");
                        Check.True(noSuch is RespError, "no such client");
                        object badFilter = await Pipeline.SendOneAsync(c, "CLIENT", "KILL", "BOGUS", "1");
                        Check.True(badFilter is RespError, "unknown filter");
                        object badId = await Pipeline.SendOneAsync(c, "CLIENT", "KILL", "ID", "0");
                        Check.True(badId is RespError, "id must be positive");
                        object none = await Pipeline.SendOneAsync(c, "CLIENT", "KILL", "ID", "999999");
                        Check.Equal(0L, (long)none, "no match");
                    });
                })
            };

            return new TestSuiteDescriptor(suiteId, mode == StorageModeEnum.Ram ? "Redish admin commands" : "Redish admin commands (SQLite)", cases);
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

        private static long ReadField(string info, string field)
        {
            foreach (string line in info.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith(field + ":", StringComparison.Ordinal)) return long.Parse(line.Substring(field.Length + 1));
            }

            throw new TestAssertionException("INFO has no field " + field);
        }

        private static string AddressOf(string clientList, long id)
        {
            foreach (string line in clientList.Split('\n'))
            {
                if (!line.StartsWith("id=" + id + " ", StringComparison.Ordinal)) continue;
                foreach (string pair in line.Split(' '))
                {
                    if (pair.StartsWith("addr=", StringComparison.Ordinal)) return pair.Substring(5);
                }
            }

            throw new TestAssertionException("CLIENT LIST has no client " + id);
        }

        private static async Task WaitUntilGone(RespRawClient admin, long id)
        {
            for (int i = 0; i < 40; i++)
            {
                string list = (string)await Pipeline.SendOneAsync(admin, "CLIENT", "LIST");
                if (!list.Contains("id=" + id + " ")) return;
                await Task.Delay(50);
            }

            throw new TestAssertionException("client " + id + " is still connected");
        }

        #endregion

    }
}
