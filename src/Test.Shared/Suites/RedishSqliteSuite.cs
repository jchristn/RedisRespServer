namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading.Tasks;
    using Microsoft.Data.Sqlite;
    using RedisResp;
    using Redish.Server.Models;
    using Redish.Server.Settings;
    using Redish.Server.Storage.Sqlite;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// SQLite storage: values of every type survive a restart byte for byte, TTLs survive and then expire, a cache far
    /// smaller than the data still serves every key, acknowledged writes are in the database file, and a second server
    /// cannot open the same file.
    /// </summary>
    public static class RedishSqliteSuite
    {

        #region Private-Members

        private const string SuiteId = "RedishSqlite";
        private const string Binary = "a\0b\r\nÿ\u0080z";

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds the suite.
        /// </summary>
        /// <returns>The suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Cases.Async(SuiteId, "restart-every-type", "Every type survives a restart byte for byte", async ct =>
                {
                    List<string[]> reads = new List<string[]>
                    {
                        new[] { "GET", "str" },
                        new[] { "GET", "bin" },
                        new[] { "LRANGE", "list", "0", "-1" },
                        new[] { "SISMEMBER", "set", "x" },
                        new[] { "SCARD", "set" },
                        new[] { "ZRANGE", "zset", "0", "-1", "WITHSCORES" },
                        new[] { "HGET", "hash", "f1" },
                        new[] { "HGET", "hash", Binary },
                        new[] { "HLEN", "hash" },
                        new[] { "XRANGE", "stream", "-", "+" },
                        new[] { "JSON.GET", "json" },
                        new[] { "TYPE", "list" },
                        new[] { "DBSIZE" },
                        new[] { "SELECT", "4" },
                        new[] { "GET", "in4" }
                    };

                    await WithRestartAsync(async before =>
                    {
                        await Pipeline.SendAsync(before, new List<string[]>
                        {
                            new[] { "SET", "str", "hello" },
                            new[] { "SET", "bin", Binary },
                            new[] { "RPUSH", "list", "a", Binary, "c" },
                            new[] { "SADD", "set", "x", "y", "z" },
                            new[] { "ZADD", "zset", "1.5", "one", "-2", "two" },
                            new[] { "HSET", "hash", "f1", "v1", Binary, Binary },
                            new[] { "XADD", "stream", "1-1", "field", "value" },
                            new[] { "JSON.SET", "json", "$", "{\"a\":[1,2,{\"b\":\"c\"}]}" },
                            new[] { "SELECT", "4" },
                            new[] { "SET", "in4", "four" },
                            new[] { "SELECT", "0" }
                        });
                        return await Pipeline.SendAsync(before, reads);
                    },
                    async (after, expected) =>
                    {
                        List<object> actual = await Pipeline.SendAsync(after, reads);
                        for (int i = 0; i < reads.Count; i++)
                        {
                            Check.Equal(Show(expected[i]), Show(actual[i]), string.Join(" ", reads[i]));
                        }

                        Check.Equal(Binary, (string)actual[1], "binary value");
                    });
                }),

                Cases.Async(SuiteId, "ttl-survives-restart", "A TTL survives a restart and the key then expires", async ct =>
                {
                    await WithRestartAsync(async before =>
                    {
                        await Pipeline.SendAsync(before, new List<string[]>
                        {
                            new[] { "SET", "short", "v" },
                            new[] { "EXPIRE", "short", "2" },
                            new[] { "SET", "long", "v" },
                            new[] { "EXPIRE", "long", "1000" }
                        });
                        return new List<object>();
                    },
                    async (after, expected) =>
                    {
                        long ttl = (long)await Pipeline.SendOneAsync(after, "TTL", "short");
                        Check.True(ttl >= 1 && ttl <= 2, "TTL after restart: " + ttl);
                        Check.True((long)await Pipeline.SendOneAsync(after, "TTL", "long") > 990, "long TTL kept");
                        await Task.Delay(2300);
                        Check.Null(await Pipeline.SendOneAsync(after, "GET", "short"), "expired");
                        Check.Equal("v", (string)await Pipeline.SendOneAsync(after, "GET", "long"));
                    });
                }),

                Cases.Async(SuiteId, "dispose-keeps-data", "Stopping the server keeps the data (dispose does not clear SQLite)", async ct =>
                {
                    await WithRestartAsync(async before =>
                    {
                        await Pipeline.SendOneAsync(before, "SET", "k", "v");
                        return new List<object>();
                    },
                    async (after, expected) =>
                    {
                        Check.Equal("v", (string)await Pipeline.SendOneAsync(after, "GET", "k"));
                        Check.Equal(1L, (long)await Pipeline.SendOneAsync(after, "DBSIZE"));
                    });
                }),

                Cases.Async(SuiteId, "small-cache", "A cache far smaller than the data still reads every key correctly", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(StorageModeEnum.Sqlite, s =>
                    {
                        s.Storage.Sqlite.CacheMaxBytes = 1024 * 1024;
                        s.Storage.Sqlite.CacheShards = 4;
                    }))
                    using (RespRawClient client = await server.ConnectAsync())
                    {
                        string filler = new string('x', 1000);
                        List<string[]> writes = new List<string[]>();
                        for (int i = 0; i < 4000; i++) writes.Add(new[] { "SET", "key:" + i, i + ":" + filler });
                        await Pipeline.SendAsync(client, writes);

                        List<string[]> reads = new List<string[]>();
                        for (int i = 0; i < 4000; i++) reads.Add(new[] { "GET", "key:" + i });
                        List<object> values = await Pipeline.SendAsync(client, reads);
                        for (int i = 0; i < 4000; i++) Check.Equal(i + ":" + filler, (string)values[i], "key:" + i);

                        Check.Equal(4000L, (long)await Pipeline.SendOneAsync(client, "DBSIZE"));
                    }
                }),

                Cases.Async(SuiteId, "concurrent-set-no-deadlock", "32 connections sending SET, GET and INCR on shared keys at once all complete (no lock-order deadlock)", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(StorageModeEnum.Sqlite))
                    {
                        List<Task> workers = new List<Task>();
                        for (int w = 0; w < 32; w++)
                        {
                            int worker = w;
                            workers.Add(Task.Run(async () =>
                            {
                                using (RespRawClient client = await server.ConnectAsync())
                                {
                                    for (int round = 0; round < 25; round++)
                                    {
                                        List<string[]> batch = new List<string[]>();
                                        for (int k = 0; k < 8; k++)
                                        {
                                            batch.Add(new[] { "SET", "shared:" + ((worker + k + round) % 16), "w" + worker });
                                            batch.Add(new[] { "GET", "shared:" + ((worker * 3 + k) % 16) });
                                        }

                                        batch.Add(new[] { "INCR", "counter" });
                                        await Pipeline.SendAsync(client, batch);
                                        await Pipeline.SendOneAsync(client, "SET", "solo:" + worker, round.ToString());
                                    }
                                }
                            }));
                        }

                        Task all = Task.WhenAll(workers);
                        Check.True(await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(30), ct)) == all, "every worker finished within 30 s (a deadlock hangs here)");
                        await all;
                        using (RespRawClient client = await server.ConnectAsync())
                        {
                            Check.Equal("800", (string)await Pipeline.SendOneAsync(client, "GET", "counter"), "every INCR applied");
                            Check.Equal(1L, CountRows(server, 0, "counter"), "counter saved");
                        }
                    }
                }),

                Cases.Async(SuiteId, "acknowledged-write-in-file", "An acknowledged write is in the database file before the reply arrives", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(StorageModeEnum.Sqlite))
                    using (RespRawClient client = await server.ConnectAsync())
                    {
                        Check.Equal("OK", (string)await Pipeline.SendOneAsync(client, "SET", "durable", "yes"));
                        Check.Equal(1L, CountRows(server, 0, "durable"), "row after SET");
                        Check.Equal(1L, (long)await Pipeline.SendOneAsync(client, "DEL", "durable"));
                        Check.Equal(0L, CountRows(server, 0, "durable"), "row after DEL");
                        await Pipeline.SendOneAsync(client, "HSET", "h", "f", "v");
                        await Pipeline.SendOneAsync(client, "HSET", "h", "g", "w");
                        Check.Equal(1L, CountRows(server, 0, "h"), "hash row");
                    }
                }),

                Cases.Async(SuiteId, "flush-persists", "FLUSHDB and FLUSHALL are saved", async ct =>
                {
                    await WithRestartAsync(async before =>
                    {
                        await Pipeline.SendAsync(before, new List<string[]>
                        {
                            new[] { "SET", "a", "1" },
                            new[] { "SELECT", "1" },
                            new[] { "SET", "b", "1" },
                            new[] { "FLUSHDB" },
                            new[] { "SELECT", "2" },
                            new[] { "SET", "c", "1" },
                            new[] { "SELECT", "0" }
                        });
                        return new List<object>();
                    },
                    async (after, expected) =>
                    {
                        List<object> replies = await Pipeline.SendAsync(after, new List<string[]>
                        {
                            new[] { "DBSIZE" },
                            new[] { "SELECT", "1" },
                            new[] { "DBSIZE" },
                            new[] { "SELECT", "2" },
                            new[] { "DBSIZE" },
                            new[] { "FLUSHALL" }
                        });
                        Check.Equal(1L, (long)replies[0], "db0");
                        Check.Equal(0L, (long)replies[2], "db1 flushed");
                        Check.Equal(1L, (long)replies[4], "db2");
                    });
                }),

                Cases.Async(SuiteId, "pending-visible", "KEYS and DBSIZE see writes made earlier in the same batch", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(StorageModeEnum.Sqlite))
                    using (RespRawClient client = await server.ConnectAsync())
                    {
                        List<object> replies = await Pipeline.SendAsync(client, new List<string[]>
                        {
                            new[] { "SET", "p1", "1" },
                            new[] { "SET", "p2", "1" },
                            new[] { "DEL", "p1" },
                            new[] { "SET", "p3", "1" },
                            new[] { "KEYS", "*" },
                            new[] { "DBSIZE" },
                            new[] { "EXISTS", "p1", "p2", "p3" }
                        });
                        List<object> keys = (List<object>)replies[4];
                        Check.Equal(2, keys.Count, "KEYS");
                        Check.Equal(2L, (long)replies[5], "DBSIZE");
                        Check.Equal(2L, (long)replies[6], "EXISTS");
                    }
                }),

                Cases.Async(SuiteId, "lock-file", "A second server cannot open the same database file", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(StorageModeEnum.Sqlite))
                    {
                        ServerSettings second = new ServerSettings { Port = PortAllocator.GetFreePort(), EnableConsole = false };
                        second.Storage.Mode = StorageModeEnum.Sqlite;
                        second.Storage.Sqlite.DatabaseFile = server.Settings.Storage.Sqlite.DatabaseFile;
                        bool refused = false;
                        try
                        {
                            using (ServerFixture other = await ServerFixture.StartAsync(second, null)) { }
                        }
                        catch (Exception)
                        {
                            refused = true;
                        }

                        Check.True(refused, "second server refused");
                    }
                }),

                Cases.Sync(SuiteId, "codec-round-trip", "The value codec round-trips every type, including expiry", () =>
                {
                    StringValue latin = new StringValue(Binary);
                    StringValue wide = new StringValue("snow ☃ and 😀");
                    wide.ExpiresAt = new DateTime(2030, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc);
                    ListValue list = new ListValue();
                    list.RPush("a", Binary, "");
                    SetValue set = new SetValue();
                    set.SAdd("x", "y");
                    SortedSetValue zset = new SortedSetValue();
                    zset.ZAdd(1.5, "one", double.NegativeInfinity, "low");
                    HashValue hash = new HashValue();
                    hash.SetField("f", "v");
                    hash.SetField(Binary, Binary);
                    StreamValue stream = new StreamValue();
                    stream.XAdd("5-1", "field", "value", "k2", Binary);
                    JsonValue json = new JsonValue("{\"a\":[1,2,{\"b\":null}]}");

                    foreach (RedisValue value in new RedisValue[] { latin, wide, list, set, zset, hash, stream, json })
                    {
                        byte[] encoded = RedisValueCodec.Encode(value);
                        RedisValue decoded = RedisValueCodec.Decode(encoded, value.ExpiresAt);
                        Check.Equal(value.Type, decoded.Type, value.Type + " type");
                        Check.Equal(Convert.ToBase64String(encoded), Convert.ToBase64String(RedisValueCodec.Encode(decoded)), value.Type + " bytes");
                        Check.Equal(value.ExpiresAt, decoded.ExpiresAt, value.Type + " expiry");
                    }

                    Check.Equal(Binary, ((StringValue)RedisValueCodec.Decode(RedisValueCodec.Encode(latin), null)).Data, "binary string");
                })
            };

            return new TestSuiteDescriptor(SuiteId, "Redish SQLite storage", cases);
        }

        #endregion


        #region Private-Methods

        // Runs the first body against a server, stops it, starts a second server on the same file, and runs the
        // second body with the replies the first returned.
        private static async Task WithRestartAsync(Func<RespRawClient, Task<List<object>>> before, Func<RespRawClient, List<object>, Task> after)
        {
            string directory = ServerFixture.NewTemporaryDirectory();
            try
            {
                List<object> captured;
                using (ServerFixture first = await ServerFixture.StartAsync(Settings(directory), null))
                using (RespRawClient client = await first.ConnectAsync())
                {
                    captured = await before(client);
                }

                using (ServerFixture second = await ServerFixture.StartAsync(Settings(directory), null))
                using (RespRawClient client = await second.ConnectAsync())
                {
                    await after(client, captured);
                }
            }
            finally
            {
                ServerFixture.DeleteDirectory(directory);
            }
        }

        private static ServerSettings Settings(string directory)
        {
            ServerSettings settings = new ServerSettings { Port = PortAllocator.GetFreePort(), EnableConsole = false };
            settings.Storage.Mode = StorageModeEnum.Sqlite;
            settings.Storage.Sqlite.DatabaseFile = Path.Combine(directory, "redish.db");
            return settings;
        }

        private static long CountRows(ServerFixture server, int database, string key)
        {
            string file = server.Settings.Storage.Sqlite.DatabaseFile;
            using (SqliteConnection connection = new SqliteConnection("Data Source=" + file + ";Mode=ReadOnly;Pooling=False"))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT COUNT(*) FROM keyspace WHERE db = $db AND key = $key";
                    command.Parameters.AddWithValue("$db", database);
                    command.Parameters.AddWithValue("$key", Encoding.Latin1.GetBytes(key));
                    return (long)command.ExecuteScalar();
                }
            }
        }

        private static string Show(object value)
        {
            if (value == null) return "(null)";
            if (value is List<object> items)
            {
                List<string> parts = new List<string>();
                foreach (object item in items) parts.Add(Show(item));
                return "[" + string.Join(", ", parts) + "]";
            }

            return value.ToString();
        }

        #endregion

    }
}
