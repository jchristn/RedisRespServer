namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading.Tasks;
    using Redish.Server.Settings;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Values as bytes end to end in Redish: every byte value through every type, large values, the embedder API,
    /// stored arrays never changed while a pending reply holds them, and the allocation of large SETs.
    /// </summary>
    public static class RedishBinarySuite
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private const string SuiteId = "RedishBinary";

#if DEBUG
        private const bool Release = false;
#else
        private const bool Release = true;
#endif

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds the suite for a storage mode.
        /// </summary>
        /// <param name="mode">The storage mode; the SQLite copy has a <c>.Sqlite</c> id suffix.</param>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build(StorageModeEnum mode = StorageModeEnum.Ram)
        {
            string suiteId = mode == StorageModeEnum.Ram ? SuiteId : SuiteId + ".Sqlite";
            string all = Latin1.AllBytes();

            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Cases.Async(suiteId, "every-byte-every-type", "Bytes 0x00 to 0xFF round-trip through strings, hashes, lists, sets, sorted sets, and streams", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "SET", "s", all },
                            new[] { "GET", "s" },
                            new[] { "HSET", "h", all, all },
                            new[] { "HGET", "h", all },
                            new[] { "HGETALL", "h" },
                            new[] { "LPUSH", "l", all, "x" },
                            new[] { "LRANGE", "l", "0", "-1" },
                            new[] { "SADD", "set", all },
                            new[] { "SMEMBERS", "set" },
                            new[] { "SISMEMBER", "set", all },
                            new[] { "ZADD", "z", "1", all, "0", "ÿ\u0000" },
                            new[] { "ZRANGE", "z", "0", "-1" },
                            new[] { "XADD", "x", "1-1", all, all },
                            new[] { "XRANGE", "x", "-", "+" },
                            new[] { "STRLEN", "s" },
                            new[] { "ECHO", all }
                        });

                        Check.Equal(all, (string)replies[1], "GET");
                        Check.Equal(all, (string)replies[3], "HGET");
                        Check.Equal(Show(new List<object> { all, all }), Show(replies[4]), "HGETALL");
                        Check.Equal(Show(new List<object> { "x", all }), Show(replies[6]), "LRANGE");
                        Check.Equal(Show(new List<object> { all }), Show(replies[8]), "SMEMBERS");
                        Check.Equal(1L, (long)replies[9], "SISMEMBER");
                        Check.Equal(Show(new List<object> { "ÿ\u0000", all }), Show(replies[11]), "ZRANGE");
                        Check.Equal(Show(new List<object> { new List<object> { "1-1", new List<object> { all, all } } }), Show(replies[13]), "XRANGE");
                        Check.Equal(256L, (long)replies[14], "STRLEN counts bytes");
                        Check.Equal(all, (string)replies[15], "ECHO");
                    });
                }),

                Cases.Async(suiteId, "large-round-trip", "A 64 KiB and a 1 MiB value round-trip through SET and GET, and GETRANGE reads into them", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        foreach (int size in new[] { 65536, 1048576 })
                        {
                            string value = Pattern(size);
                            Check.Equal("OK", (string)await Pipeline.SendOneAsync(c, "SET", "big", value), "SET " + size);
                            Check.Equal(value, (string)await Pipeline.SendOneAsync(c, "GET", "big"), "GET " + size);
                            Check.Equal((long)size, (long)await Pipeline.SendOneAsync(c, "STRLEN", "big"), "STRLEN " + size);
                            Check.Equal(value.Substring(size - 3), (string)await Pipeline.SendOneAsync(c, "GETRANGE", "big", "-3", "-1"), "GETRANGE " + size);
                        }
                    });
                }),

                Cases.Async(suiteId, "pending-reply-not-mutated", "APPEND, SETRANGE, INCR, and HSET after a GET in the same batch leave the GET's reply unchanged", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        string original = Pattern(100 * 1024);
                        await Pipeline.SendOneAsync(c, "SET", "big", original);
                        await Pipeline.SendOneAsync(c, "HSET", "h", "f", original);
                        await Pipeline.SendOneAsync(c, "SET", "n", "10");

                        // One write, so one batch: the first GET's reply holds the stored 100 KiB array by reference
                        // until the batch is flushed, after APPEND and SETRANGE have run.
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "GET", "big" },
                            new[] { "APPEND", "big", "XYZ" },
                            new[] { "GET", "big" },
                            new[] { "SETRANGE", "big", "0", "Q" },
                            new[] { "GET", "big" },
                            new[] { "HGET", "h", "f" },
                            new[] { "HSET", "h", "f", "short" },
                            new[] { "HGET", "h", "f" },
                            new[] { "GET", "n" },
                            new[] { "INCR", "n" },
                            new[] { "GET", "n" }
                        });

                        Check.Equal(original, (string)replies[0], "GET before APPEND");
                        Check.Equal((long)original.Length + 3, (long)replies[1], "APPEND length");
                        Check.Equal(original + "XYZ", (string)replies[2], "GET after APPEND");
                        Check.Equal((long)original.Length + 3, (long)replies[3], "SETRANGE length");
                        Check.Equal("Q" + original.Substring(1) + "XYZ", (string)replies[4], "GET after SETRANGE");
                        Check.Equal(original, (string)replies[5], "HGET before HSET");
                        Check.Equal("short", (string)replies[7], "HGET after HSET");
                        Check.Equal("10", (string)replies[8], "GET before INCR");
                        Check.Equal(11L, (long)replies[9], "INCR");
                        Check.Equal("11", (string)replies[10], "GET after INCR");
                    });
                }),

                Cases.Async(suiteId, "append-setrange", "APPEND and SETRANGE follow Redis: create, pad with zero bytes, errors", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "APPEND", "a", "\u0000x" },
                            new[] { "APPEND", "a", "ÿ" },
                            new[] { "GET", "a" },
                            new[] { "SETRANGE", "r", "3", "ab" },
                            new[] { "GET", "r" },
                            new[] { "SETRANGE", "empty", "5", "" },
                            new[] { "EXISTS", "empty" },
                            new[] { "SETRANGE", "r", "-1", "x" },
                            new[] { "SETRANGE", "r", "one", "x" },
                            new[] { "RPUSH", "list", "v" },
                            new[] { "APPEND", "list", "x" },
                            new[] { "SETRANGE", "list", "0", "x" }
                        });

                        Check.Equal(2L, (long)replies[0]);
                        Check.Equal(3L, (long)replies[1]);
                        Check.Equal("\u0000xÿ", (string)replies[2]);
                        Check.Equal(5L, (long)replies[3]);
                        Check.Equal("\u0000\u0000\u0000ab", (string)replies[4]);
                        Check.Equal(0L, (long)replies[5]);
                        Check.Equal(0L, (long)replies[6], "SETRANGE with an empty value creates nothing");
                        Check.Equal("ERR offset is out of range", ((RespError)replies[7]).Message);
                        Check.Equal("ERR value is not an integer or out of range", ((RespError)replies[8]).Message);
                        Check.StringContains("WRONGTYPE", ((RespError)replies[10]).Message);
                        Check.StringContains("WRONGTYPE", ((RespError)replies[11]).Message);
                    });
                }),

                Cases.Async(suiteId, "numbers-redis-rules", "Counters and scores are parsed from bytes with Redis's rules and error texts", async ct =>
                {
                    await WithClient(mode, async c =>
                    {
                        List<object> replies = await Pipeline.SendAsync(c, new List<string[]>
                        {
                            new[] { "INCRBY", "n", "+5" },
                            new[] { "INCRBY", "n", " 5" },
                            new[] { "INCRBY", "n", "05" },
                            new[] { "INCRBY", "n", "-9223372036854775808" },
                            new[] { "DECR", "n" },
                            new[] { "SET", "m", "9223372036854775807" },
                            new[] { "INCR", "m" },
                            new[] { "INCRBYFLOAT", "f", "1.5" },
                            new[] { "INCRBYFLOAT", "f", "abc" },
                            new[] { "INCRBYFLOAT", "f", " 1" },
                            new[] { "ZADD", "z", "1e2", "a", "-inf", "b" },
                            new[] { "ZADD", "z", "nan", "c" },
                            new[] { "ZSCORE", "z", "a" },
                            new[] { "ZCARD", "z" }
                        });

                        Check.Equal("ERR value is not an integer or out of range", ((RespError)replies[0]).Message, "plus sign");
                        Check.Equal("ERR value is not an integer or out of range", ((RespError)replies[1]).Message, "space");
                        Check.Equal("ERR value is not an integer or out of range", ((RespError)replies[2]).Message, "leading zero");
                        Check.Equal(long.MinValue, (long)replies[3], "minimum");
                        Check.Equal("ERR increment or decrement would overflow", ((RespError)replies[4]).Message, "underflow");
                        Check.Equal("ERR increment or decrement would overflow", ((RespError)replies[6]).Message, "overflow");
                        Check.Equal("1.5", (string)replies[7], "INCRBYFLOAT");
                        Check.Equal("ERR value is not a valid float", ((RespError)replies[8]).Message, "not a float");
                        Check.Equal("ERR value is not a valid float", ((RespError)replies[9]).Message, "leading space");
                        Check.Equal(2L, (long)replies[10], "ZADD exponent and -inf");
                        Check.Equal("ERR value is not a valid float", ((RespError)replies[11]).Message, "nan");
                        Check.Equal("100", (string)replies[12], "ZSCORE");
                        Check.Equal(2L, (long)replies[13], "a rejected ZADD adds nothing");
                    });
                }),

                Cases.Async(suiteId, "resp3-replies", "After HELLO 3, null, map, and double replies use RESP3 types; RESP2 replies are unchanged", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    using (RespRawClient c = await server.ConnectAsync())
                    {
                        await ServerFixture.SendCommandAsync(c, "HSET", "h", "f", "v");
                        Check.Equal("$-1\r\n", await ServerFixture.SendCommandAsync(c, "GET", "missing"));
                        Check.Equal("*2\r\n$1\r\nf\r\n$1\r\nv\r\n", await ServerFixture.SendCommandAsync(c, "HGETALL", "h"));
                        Check.Equal("*2\r\n$-1\r\n$-1\r\n", await ServerFixture.SendCommandAsync(c, "MGET", "a", "b"));
                        Check.Equal("$3\r\n1.5\r\n", await ServerFixture.SendCommandAsync(c, "INCRBYFLOAT", "f", "1.5"));
                        await ServerFixture.SendCommandAsync(c, "HELLO", "3");
                        Check.Equal("_\r\n", await ServerFixture.SendCommandAsync(c, "GET", "missing"));
                        Check.Equal("%1\r\n$1\r\nf\r\n$1\r\nv\r\n", await ServerFixture.SendCommandAsync(c, "HGETALL", "h"));
                        Check.Equal("%0\r\n", await ServerFixture.SendCommandAsync(c, "HGETALL", "none"));
                        Check.Equal("*2\r\n_\r\n_\r\n", await ServerFixture.SendCommandAsync(c, "MGET", "a", "b"));
                        Check.Equal(",3\r\n", await ServerFixture.SendCommandAsync(c, "INCRBYFLOAT", "f", "1.5"));
                        Check.Equal("$-1\r\n", await ServerFixture.SendCommandAsync(c, "HGET", "h", "none"), "HGET null stays a null bulk string");
                        await ServerFixture.SendCommandAsync(c, "RESET");
                        Check.Equal("$-1\r\n", await ServerFixture.SendCommandAsync(c, "GET", "missing"), "RESET returns to RESP2");
                    }
                }),

                Cases.Async(suiteId, "embedder-api", "The embedder API stores and returns bytes; the string overloads use UTF-8", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    using (RespRawClient c = await server.ConnectAsync())
                    {
                        byte[] bytes = Latin1.Bytes(all);
                        server.Server.Set("bytes", bytes);
                        Check.True(ReferenceEquals(bytes, server.Server.Get("bytes")), "the array is stored without a copy");
                        Check.Equal(all, (string)await Pipeline.SendOneAsync(c, "GET", "bytes"), "served over the wire");

                        server.Server.Set("text", "héllo ☃");
                        Check.Equal("héllo ☃", server.Server.GetString("text"), "GetString");
                        Check.Equal(Latin1.Text(Encoding.UTF8.GetBytes("héllo ☃")), (string)await Pipeline.SendOneAsync(c, "GET", "text"), "UTF-8 on the wire");

                        await Pipeline.SendOneAsync(c, "SET", "wire", "ÿ\u0000");
                        Check.Equal("FF-00", BitConverter.ToString(server.Server.Get("wire")), "Get returns what a client set");
                        Check.Null(server.Server.Get("missing"));
                        Check.Null(server.Server.GetString("missing"));
                        await Pipeline.SendOneAsync(c, "RPUSH", "list", "v");
                        Check.Null(server.Server.Get("list"), "not a string");
                        Check.Throws<ArgumentNullException>(() => server.Server.Set("k", (byte[])null));
                    }
                })
            };

            if (mode == StorageModeEnum.Ram)
            {
                cases.Add(Cases.Async(suiteId, "set-64k-allocation", "1,000 SETs of a 64 KiB value allocate at most about 1.2 x the value bytes (Release)", async ct =>
                {
                    const int size = 65536;
                    const int count = 1000;
                    using (ServerFixture server = await ServerFixture.StartAsync(mode))
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync("127.0.0.1", server.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] payload = new byte[size];
                        new Random(1).NextBytes(payload);
                        byte[] header = Encoding.ASCII.GetBytes("*3\r\n$3\r\nSET\r\n$3\r\nbig\r\n$" + size + "\r\n");
                        byte[] command = new byte[header.Length + size + 2];
                        header.CopyTo(command, 0);
                        payload.CopyTo(command, header.Length);
                        command[command.Length - 2] = (byte)'\r';
                        command[command.Length - 1] = (byte)'\n';
                        byte[] reply = new byte[5];

                        // Warm up: connection state, JIT, and pools.
                        for (int i = 0; i < 20; i++) await SendAndReadOkAsync(stream, command, reply);

                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        long before = GC.GetTotalAllocatedBytes(true);
                        for (int i = 0; i < count; i++) await SendAndReadOkAsync(stream, command, reply);
                        long allocated = GC.GetTotalAllocatedBytes(true) - before;

                        double ratio = allocated / (double)((long)size * count);
                        Console.WriteLine("    RedishBinary: 1,000 SETs of 64 KiB allocated " + (allocated / 1048576.0).ToString("F1")
                            + " MiB in the process, " + ratio.ToString("F3") + " x the value bytes (" + (allocated / count) + " bytes per SET)");
                        Check.Equal(Convert.ToBase64String(payload), Convert.ToBase64String(server.Server.Get("big")), "stored value");
                        if (Release) Check.True(ratio <= 1.2, "allocated " + ratio.ToString("F3") + " x the value bytes");
                    }
                }));
            }

            return new TestSuiteDescriptor(
                suiteId: suiteId,
                displayName: "Redish binary-safe values (" + mode + ")",
                cases: cases);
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

        private static async Task SendAndReadOkAsync(NetworkStream stream, byte[] command, byte[] reply)
        {
            await stream.WriteAsync(command, 0, command.Length);
            int read = 0;
            while (read < reply.Length)
            {
                int n = await stream.ReadAsync(reply, read, reply.Length - read);
                if (n == 0) throw new InvalidOperationException("connection closed");
                read += n;
            }

            if (reply[0] != (byte)'+' || reply[1] != (byte)'O' || reply[2] != (byte)'K') throw new InvalidOperationException("unexpected reply");
        }

        // Every byte value, repeated, so a value of any size covers 0x00 to 0xFF.
        private static string Pattern(int size)
        {
            char[] chars = new char[size];
            for (int i = 0; i < size; i++) chars[i] = (char)((i * 7 + i / 256) & 0xFF);
            return new string(chars);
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
