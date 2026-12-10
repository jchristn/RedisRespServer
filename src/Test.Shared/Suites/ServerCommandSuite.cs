namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading.Tasks;
    using Redish.Server.Settings;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// End-to-end tests that drive a real in-process <see cref="Redish.Server.RedishServer"/> over TCP
    /// using RESP command frames, verifying the full parse-dispatch-respond pipeline for core commands.
    /// </summary>
    /// <remarks>
    /// Every case boots its own isolated server instance so the suite behaves identically whether run
    /// through the console runner (which honors suite lifecycle hooks) or through the per-case xUnit and
    /// NUnit adapters (which execute each descriptor independently).
    /// </remarks>
    public static class ServerCommandSuite
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private const string SuiteId = "ServerCommands";

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds the end-to-end server command test suite.
        /// </summary>
        /// <param name="mode">The storage mode the server runs with; SQLite suites get a <c>.Sqlite</c> id suffix.</param>
        /// <returns>A configured <see cref="TestSuiteDescriptor"/>.</returns>
        public static TestSuiteDescriptor Build(StorageModeEnum mode = StorageModeEnum.Ram)
        {
            string suiteId = mode == StorageModeEnum.Ram ? SuiteId : SuiteId + ".Sqlite";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Cases.Async(suiteId, "ping", "PING returns +PONG", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        Check.Equal("+PONG\r\n", await ServerFixture.SendCommandAsync(c, "PING"));
                    });
                }),

                Cases.Async(suiteId, "set-returns-ok", "SET returns +OK", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        Check.Equal("+OK\r\n", await ServerFixture.SendCommandAsync(c, "SET", "k1", "hello"));
                    });
                }),

                Cases.Async(suiteId, "get-existing", "GET returns the stored bulk string", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await ServerFixture.SendCommandAsync(c, "SET", "k2", "hello");
                        Check.Equal("$5\r\nhello\r\n", await ServerFixture.SendCommandAsync(c, "GET", "k2"));
                    });
                }),

                Cases.Async(suiteId, "get-missing-null", "GET on a missing key returns a null bulk string", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        Check.Equal("$-1\r\n", await ServerFixture.SendCommandAsync(c, "GET", "does-not-exist"));
                    });
                }),

                Cases.Async(suiteId, "set-get-roundtrip-value", "A SET value round-trips through GET", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await ServerFixture.SendCommandAsync(c, "SET", "rt", "world");
                        string resp = await ServerFixture.SendCommandAsync(c, "GET", "rt");
                        Check.StringContains("world", resp);
                    });
                }),

                Cases.Async(suiteId, "del", "DEL returns 1 for an existing key and 0 for a missing one", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await ServerFixture.SendCommandAsync(c, "SET", "d", "v");
                        Check.Equal(":1\r\n", await ServerFixture.SendCommandAsync(c, "DEL", "d"));
                        Check.Equal(":0\r\n", await ServerFixture.SendCommandAsync(c, "DEL", "d"));
                    });
                }),

                Cases.Async(suiteId, "exists", "EXISTS returns 1 when present and 0 when absent", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await ServerFixture.SendCommandAsync(c, "SET", "e", "v");
                        Check.Equal(":1\r\n", await ServerFixture.SendCommandAsync(c, "EXISTS", "e"));
                        Check.Equal(":0\r\n", await ServerFixture.SendCommandAsync(c, "EXISTS", "missing"));
                    });
                }),

                Cases.Async(suiteId, "echo", "ECHO returns the payload as a bulk string", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        Check.Equal("$5\r\nhello\r\n", await ServerFixture.SendCommandAsync(c, "ECHO", "hello"));
                    });
                }),

                Cases.Async(suiteId, "keys", "KEYS returns all matching keys as an array", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await ServerFixture.SendCommandAsync(c, "SET", "a", "1");
                        await ServerFixture.SendCommandAsync(c, "SET", "b", "2");
                        string resp = await ServerFixture.SendCommandAsync(c, "KEYS", "*");
                        Check.True(resp.StartsWith("*2\r\n"), "expected a 2-element array, got [" + Readable(resp) + "]");
                        Check.StringContains("a", resp);
                        Check.StringContains("b", resp);
                    });
                }),

                Cases.Async(suiteId, "flushdb", "FLUSHDB clears the keyspace", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        await ServerFixture.SendCommandAsync(c, "SET", "x", "1");
                        Check.Equal("+OK\r\n", await ServerFixture.SendCommandAsync(c, "FLUSHDB"));
                        Check.Equal("*0\r\n", await ServerFixture.SendCommandAsync(c, "KEYS", "*"));
                    });
                }),

                Cases.Async(suiteId, "set-wrong-args", "SET with too few arguments returns an error", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        string resp = await ServerFixture.SendCommandAsync(c, "SET", "only-key");
                        Check.True(resp.StartsWith("-ERR"), "expected an error, got [" + Readable(resp) + "]");
                    });
                }),

                Cases.Async(suiteId, "unknown-command", "An unknown command returns an unknown-command error", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        string resp = await ServerFixture.SendCommandAsync(c, "NOSUCHCMD", "arg");
                        Check.StringContains("unknown command", resp);
                    });
                }),

                Cases.Async(suiteId, "multiple-clients", "The server serves multiple concurrent clients", async ct =>
                {
                    using (ServerFixture fixture = await ServerFixture.StartAsync(mode))
                    using (RespRawClient c1 = await fixture.ConnectAsync())
                    using (RespRawClient c2 = await fixture.ConnectAsync())
                    {
                        await ServerFixture.SendCommandAsync(c1, "SET", "mc", "fromC1");
                        Check.Equal("$6\r\nfromC1\r\n", await ServerFixture.SendCommandAsync(c2, "GET", "mc"));
                    }
                }),

                Cases.Async(suiteId, "pipelined-replies-ordered", "Pipelined commands with large and small replies are answered in order without interleaving", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        string big = new string('x', 64 * 1024);
                        StringBuilder request = new StringBuilder(ServerFixture.BuildCommand("SET", "pipe-big", big));
                        StringBuilder expected = new StringBuilder("+OK\r\n");
                        for (int i = 0; i < 200; i++)
                        {
                            if (i % 20 == 0)
                            {
                                request.Append(ServerFixture.BuildCommand("GET", "pipe-big"));
                                expected.Append("$" + big.Length + "\r\n" + big + "\r\n");
                            }
                            else
                            {
                                string payload = "m" + i;
                                request.Append(ServerFixture.BuildCommand("ECHO", payload));
                                expected.Append("$" + payload.Length + "\r\n" + payload + "\r\n");
                            }
                        }

                        await c.SendAsync(request.ToString());

                        StringBuilder received = new StringBuilder();
                        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
                        while (received.Length < expected.Length && DateTime.UtcNow < deadline)
                        {
                            received.Append(await c.ReadAvailableAsync(TimeSpan.FromSeconds(2)));
                        }

                        Check.Equal(expected.Length, received.Length, "total reply length");
                        Check.True(expected.ToString() == received.ToString(), "pipelined replies arrived out of order or interleaved");
                    });
                })
            };

            return new TestSuiteDescriptor(
                suiteId: suiteId,
                displayName: mode == StorageModeEnum.Ram ? "Server end-to-end commands" : "Server end-to-end commands (SQLite)",
                cases: cases);
        }

        #endregion


        #region Private-Methods

        /// <summary>
        /// Boots an isolated in-process server, connects a single client, runs the body, then tears down.
        /// </summary>
        /// <param name="mode">The storage mode of the server.</param>
        /// <param name="body">The test body that receives the connected client.</param>
        /// <returns>A task that completes when the body and teardown finish.</returns>
        private static async Task WithClient(StorageModeEnum mode, Func<RespRawClient, Task> body)
        {
            using (ServerFixture fixture = await ServerFixture.StartAsync(mode))
            using (RespRawClient client = await fixture.ConnectAsync())
            {
                await body(client);
            }
        }

        /// <summary>
        /// Produces a readable form of a response for failure messages.
        /// </summary>
        /// <param name="value">The response.</param>
        /// <returns>A CRLF-escaped representation.</returns>
        private static string Readable(string value)
        {
            return value == null ? "null" : value.Replace("\r", "\\r").Replace("\n", "\\n");
        }

        #endregion

    }
}
