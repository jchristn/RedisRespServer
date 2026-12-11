namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// <see cref="RespReplyBuffer"/> as a reply writer (0.5.0): RESP3 types and their RESP2 encodings byte for byte
    /// against frames captured from Redis 8.12.1 (<c>DEBUG PROTOCOL</c>, <c>HELLO</c>, Lua replies), Redis's double
    /// formatting, <see cref="System.Buffers.IBufferWriter{T}"/>, <see cref="RespReplyBuffer.BeginBulk"/> with
    /// <see cref="Utf8JsonWriter"/>, copy-out and synchronous flush, and no allocation per reply (Release only).
    /// </summary>
    public static class RespReplyWriterSuite
    {

        #region Private-Members

        private const string SuiteId = "RespReplyWriter";

#if DEBUG
        private const bool Release = false;
#else
        private const bool Release = true;
#endif

        private const string AttributeReply = "Some real reply following the attribute";

        // Redis 8.12.1: ZADD, then ZSCORE (RESP3), or EVAL "redis.setresp(3); return {double=...}".
        private static readonly double[] _DoubleValues = new double[]
        {
            1.5, Double.PositiveInfinity, Double.NegativeInfinity, Double.NaN, 0.0, -0.0, 0.1, 0.5, 3.14, 3.141, 1e-6, 1e-7,
            1.5e-7, 1e15, 1e18, 4611686018427387904.0, 1e19, 1e20, 1e21, 1e22, 123456789012345678901.0,
            1.7976931348623157e308, 5e-324, 2.2250738585072014e-308, -1.5, 0.3, 100.25, 1e-5, 0.0001234, 12345678.9,
            1.23e-10, 1e100, 123456.0001, 0.0001, 9007199254740993.0, 3.0000000000000004, 1e23, 2.5e-5
        };

        private static readonly string[] _DoubleTexts = new string[]
        {
            "1.5", "inf", "-inf", "nan", "0", "-0", "0.1", "0.5", "3.14", "3.141", "0.000001", "1e-7",
            "1.5e-7", "1000000000000000", "1000000000000000000", "4611686018427387904", "1e+19", "1e+20", "1e+21", "1e+22", "123456789012345680000",
            "1.7976931348623157e+308", "5e-324", "2.2250738585072014e-308", "-1.5", "0.3", "100.25", "0.00001", "1.234e-4", "12345678.9",
            "1.23e-10", "1e+100", "123456.0001", "0.0001", "9007199254740992", "3.0000000000000004", "99999999999999990000000", "0.000025"
        };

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
                Cases.Sync(SuiteId, "resp3-frames", "Each RESP3 writer gives Redis 8's RESP3 frame", () =>
                {
                    RespVersionEnum p = RespVersionEnum.RESP3;
                    Check.Equal("%3\r\n:0\r\n#f\r\n:1\r\n#t\r\n:2\r\n#f\r\n", Write(p, DebugMap), "DEBUG PROTOCOL map");
                    Check.Equal("~3\r\n:0\r\n:1\r\n:2\r\n", Write(p, b => { b.AppendSetHeader(3); b.AppendInteger(0); b.AppendInteger(1); b.AppendInteger(2); }), "set");
                    Check.Equal(",3.141\r\n", Write(p, b => b.AppendDouble(3.141)), "double");
                    Check.Equal(",1.5\r\n,inf\r\n,-inf\r\n,nan\r\n", Write(p, b => { b.AppendDouble(1.5); b.AppendDouble(Double.PositiveInfinity); b.AppendDouble(Double.NegativeInfinity); b.AppendDouble(Double.NaN); }), "special doubles");
                    Check.Equal("(1234567999999999999999999999999999999\r\n", Write(p, b => b.AppendBigNumber(Ascii("1234567999999999999999999999999999999"))), "bignum");
                    Check.Equal("(-123\r\n", Write(p, b => b.AppendBigNumber(Ascii("-123"))), "negative bignum");
                    Check.Equal("_\r\n", Write(p, b => b.AppendNull()), "null");
                    Check.Equal("_\r\n", Write(p, b => b.AppendNullArray()), "null array");
                    Check.Equal("#t\r\n#f\r\n", Write(p, b => { b.AppendBoolean(true); b.AppendBoolean(false); }), "booleans");
                    Check.Equal("|1\r\n$14\r\nkey-popularity\r\n*2\r\n$7\r\nkey:123\r\n:90\r\n$39\r\n" + AttributeReply + "\r\n", Write(p, DebugAttribute), "attribute");
                    Check.Equal(">2\r\n$16\r\nserver-cpu-usage\r\n:42\r\n", Write(p, DebugPush), "push");
                    Check.Equal("=29\r\ntxt:This is a verbatim\nstring\r\n", Write(p, b => b.AppendVerbatim(Ascii("txt"), Ascii("This is a verbatim\nstring"))), "verbatim");
                    Check.Equal("=15\r\ntxt:Some string\r\n", Write(p, b => b.AppendVerbatim(Ascii("txt"), Ascii("Some string"))), "verbatim (Lua)");
                    Check.Equal(Hello3, Write(p, WriteHello), "HELLO 3");
                    Check.Equal("*3\r\n:0\r\n:1\r\n:2\r\n$11\r\nHello World\r\n:12345\r\n", Write(p, DebugCommon), "array, bulk, integer");
                }),

                Cases.Sync(SuiteId, "resp2-frames", "The same writers in RESP2 give Redis 8's RESP2 frames", () =>
                {
                    RespVersionEnum p = RespVersionEnum.RESP2;
                    Check.Equal("*6\r\n:0\r\n:0\r\n:1\r\n:1\r\n:2\r\n:0\r\n", Write(p, DebugMap), "DEBUG PROTOCOL map");
                    Check.Equal("*3\r\n:0\r\n:1\r\n:2\r\n", Write(p, b => { b.AppendSetHeader(3); b.AppendInteger(0); b.AppendInteger(1); b.AppendInteger(2); }), "set");
                    Check.Equal("$5\r\n3.141\r\n", Write(p, b => b.AppendDouble(3.141)), "double");
                    Check.Equal("$2\r\n-0\r\n$3\r\nnan\r\n$23\r\n99999999999999990000000\r\n", Write(p, b => { b.AppendDouble(-0.0); b.AppendDouble(Double.NaN); b.AppendDouble(1e23); }), "Lua doubles");
                    Check.Equal("$37\r\n1234567999999999999999999999999999999\r\n", Write(p, b => b.AppendBigNumber(Ascii("1234567999999999999999999999999999999"))), "bignum");
                    Check.Equal("$-1\r\n", Write(p, b => b.AppendNull()), "null");
                    Check.Equal("*-1\r\n", Write(p, b => b.AppendNullArray()), "null array");
                    Check.Equal(":1\r\n:0\r\n", Write(p, b => { b.AppendBoolean(true); b.AppendBoolean(false); }), "booleans");
                    Check.Equal("$39\r\n" + AttributeReply + "\r\n", Write(p, DebugAttribute), "attribute omitted");
                    Check.Equal("*2\r\n$16\r\nserver-cpu-usage\r\n:42\r\n", Write(p, DebugPush), "push as array");
                    Check.Equal("$25\r\nThis is a verbatim\nstring\r\n", Write(p, b => b.AppendVerbatim(Ascii("txt"), Ascii("This is a verbatim\nstring"))), "verbatim");
                    Check.Equal("$11\r\nSome string\r\n", Write(p, b => b.AppendVerbatim(Ascii("txt"), Ascii("Some string"))), "verbatim (Lua)");
                    Check.Equal("*14" + Hello3.Substring(2), Write(p, WriteHello), "HELLO map as an array");
                    Check.Equal("*3\r\n:0\r\n:1\r\n:2\r\n$11\r\nHello World\r\n:12345\r\n", Write(p, DebugCommon), "array, bulk, integer");
                }),

                Cases.Sync(SuiteId, "doubles", "AppendDouble spells doubles as Redis 8 does, including Grisu2's digits", () =>
                {
                    for (int i = 0; i < _DoubleValues.Length; i++)
                    {
                        double value = _DoubleValues[i];
                        string expected = _DoubleTexts[i];
                        Check.Equal("," + expected + "\r\n", Write(RespVersionEnum.RESP3, b => b.AppendDouble(value)), "RESP3 " + expected);
                        Check.Equal("$" + expected.Length + "\r\n" + expected + "\r\n", Write(RespVersionEnum.RESP2, b => b.AppendDouble(value)), "RESP2 " + expected);
                    }

                    // Every text reads back as the same double.
                    Random random = new Random(11);
                    for (int i = 0; i < 20000; i++)
                    {
                        double value = RandomDouble(random);
                        string text = Write(RespVersionEnum.RESP3, b => b.AppendDouble(value));
                        double back = Double.Parse(text.Substring(1, text.Length - 3), CultureInfo.InvariantCulture);
                        Check.True(back.Equals(value), "round trip of " + value.ToString("R", CultureInfo.InvariantCulture) + " as " + text);
                    }
                }),

                Cases.Async(SuiteId, "doubles-vs-redis", "Random doubles format as the reference Redis formats them (skipped when it is not reachable)", async ct =>
                {
                    if (!RedisReference.IsAvailable()) return;
                    await CompareDoublesWithRedisAsync(ct).ConfigureAwait(false);
                }),

                Cases.Sync(SuiteId, "span-overloads", "Simple strings and errors from UTF-8 bytes; CR and LF are rejected", () =>
                {
                    Check.Equal("+OK\r\n-ERR bad\r\n+cafÃ©\r\n+\r\n", Write(RespVersionEnum.RESP2, b =>
                    {
                        b.AppendSimpleString(Ascii("OK"));
                        b.AppendError(Ascii("ERR bad"));
                        b.AppendSimpleString(Encoding.UTF8.GetBytes("café"));
                        b.AppendSimpleString(ReadOnlySpan<byte>.Empty);
                    }));

                    using (RespReplyBuffer buffer = new RespReplyBuffer())
                    {
                        Check.Throws<ArgumentException>(() => buffer.AppendSimpleString(Ascii("a\rb")));
                        Check.Throws<ArgumentException>(() => buffer.AppendError(Ascii("a\nb")));
                        Check.Throws<ArgumentException>(() => buffer.AppendBigNumber(Ascii("1\r\n")));
                        Check.Throws<ArgumentException>(() => buffer.AppendBigNumber(ReadOnlySpan<byte>.Empty));
                        Check.Throws<ArgumentException>(() => buffer.AppendVerbatim(Ascii("tx"), Ascii("x")));
                        Check.Throws<ArgumentException>(() => buffer.AppendVerbatim(Ascii("t:t"), Ascii("x")));
                        Check.Throws<ArgumentOutOfRangeException>(() => buffer.AppendMapHeader(-1));
                        Check.Throws<ArgumentOutOfRangeException>(() => buffer.AppendSetHeader(-1));
                        Check.Throws<ArgumentOutOfRangeException>(() => buffer.AppendPushHeader(-1));
                        Check.Throws<ArgumentOutOfRangeException>(() => buffer.AppendAttributeHeader(-1));
                        Check.Throws<ArgumentOutOfRangeException>(() => buffer.Protocol = (RespVersionEnum)4);
                        Check.Equal(0, buffer.Length, "nothing written by the rejected calls");
                        Check.Equal(RespVersionEnum.RESP2, buffer.Protocol, "RESP2 by default");
                    }
                }),

                Cases.Sync(SuiteId, "buffer-writer", "IBufferWriter, WrittenSpan, WrittenMemory, CopyTo, TryCopyTo, and Flush", () =>
                {
                    using (RespReplyBuffer buffer = new RespReplyBuffer(16))
                    {
                        Span<byte> span = buffer.GetSpan();
                        Check.True(span.Length >= 256, "GetSpan(0) gives a useful span");
                        span[0] = (byte)'+';
                        span[1] = (byte)'A';
                        span[2] = (byte)'\r';
                        span[3] = (byte)'\n';
                        buffer.Advance(4);
                        Memory<byte> memory = buffer.GetMemory(5000);
                        Check.True(memory.Length >= 5000, "GetMemory honours sizeHint");
                        Ascii(":7\r\n").CopyTo(memory.Span);
                        buffer.Advance(4);
                        buffer.AppendInteger(8);
                        Check.Equal("+A\r\n:7\r\n:8\r\n", Encoding.Latin1.GetString(buffer.WrittenSpan));
                        Check.Equal("+A\r\n:7\r\n:8\r\n", Encoding.Latin1.GetString(buffer.WrittenMemory.Span));
                        Check.Throws<ArgumentOutOfRangeException>(() => buffer.Advance(-1));
                        Check.Throws<ArgumentOutOfRangeException>(() => buffer.Advance(Int32.MaxValue));
                        Check.Throws<ArgumentOutOfRangeException>(() => buffer.GetSpan(-1));

                        byte[] small = new byte[5];
                        Check.False(buffer.TryCopyTo(small), "too short");
                        Check.Throws<ArgumentException>(() => buffer.CopyTo(small));
                        byte[] exact = new byte[buffer.Length];
                        Check.True(buffer.TryCopyTo(exact));
                        Check.Equal("+A\r\n:7\r\n:8\r\n", Encoding.Latin1.GetString(exact));
                        byte[] copy = new byte[64];
                        buffer.CopyTo(copy);
                        Check.Equal(12, buffer.Length, "copying does not clear");

                        using (MemoryStream stream = new MemoryStream())
                        {
                            buffer.Flush(stream);
                            Check.Equal("+A\r\n:7\r\n:8\r\n", Encoding.Latin1.GetString(stream.ToArray()));
                            Check.Equal(0, buffer.Length, "Flush clears");
                            Check.Equal(0, buffer.WrittenSpan.Length);
                            buffer.Flush(stream);
                            Check.Equal(12L, stream.Length, "flushing nothing writes nothing");
                        }

                        Check.Throws<ArgumentNullException>(() => buffer.Flush(null));
                    }

                    RespReplyBuffer disposed = new RespReplyBuffer();
                    disposed.Dispose();
                    Check.Equal(0, disposed.WrittenSpan.Length);
                    Check.Equal(0, disposed.WrittenMemory.Length);
                    Check.Throws<ObjectDisposedException>(() => disposed.GetSpan());
                    Check.Throws<ObjectDisposedException>(() => disposed.Flush(Stream.Null));
                    Check.Throws<ObjectDisposedException>(() => disposed.BeginBulk());
                }),

                Cases.Sync(SuiteId, "begin-bulk", "BeginBulk writes the same bytes as AppendBulk at every length-digit boundary", () =>
                {
                    Random random = new Random(3);
                    foreach (int size in new int[] { 0, 1, 9, 10, 99, 100, 255, 256, 257, 999, 1000, 9999, 10000, 65536, 100000, 1048577 })
                    {
                        byte[] payload = new byte[size];
                        random.NextBytes(payload);
                        string expected = Write(RespVersionEnum.RESP2, b => { b.AppendInteger(1); b.AppendBulk(payload.AsSpan()); b.AppendInteger(2); });
                        string actual = Write(RespVersionEnum.RESP2, b =>
                        {
                            b.AppendInteger(1);
                            using (RespBulkScope bulk = b.BeginBulk())
                            {
                                int written = 0;
                                while (written < size)
                                {
                                    Span<byte> span = bulk.GetSpan(Math.Min(4096, size - written));
                                    int n = Math.Min(span.Length, Math.Min(size - written, 1 + random.Next(7000)));
                                    payload.AsSpan(written, n).CopyTo(span);
                                    bulk.Advance(n);
                                    written += n;
                                }

                                Check.Equal(size, bulk.Length, "scope length");
                            }

                            b.AppendInteger(2);
                        });
                        Check.True(expected == actual, "size " + size);
                    }
                }),

                Cases.Sync(SuiteId, "begin-bulk-state", "While a bulk is open the buffer's writers throw; Clear and Dispose end it; disposing twice is harmless", () =>
                {
                    using (RespReplyBuffer buffer = new RespReplyBuffer())
                    {
                        buffer.AppendInteger(5);
                        RespBulkScope bulk = buffer.BeginBulk();
                        Ascii("abc").CopyTo(bulk.GetSpan(3));
                        bulk.Advance(3);
                        Check.Equal(":5\r\n", Encoding.Latin1.GetString(buffer.WrittenSpan), "WrittenSpan excludes the open bulk");
                        Check.Throws<InvalidOperationException>(() => buffer.AppendInteger(1));
                        Check.Throws<InvalidOperationException>(() => buffer.AppendBulk(Ascii("x")));
                        Check.Throws<InvalidOperationException>(() => buffer.AppendDouble(1));
                        Check.Throws<InvalidOperationException>(() => buffer.GetSpan());
                        Check.Throws<InvalidOperationException>(() => buffer.BeginBulk());
                        Check.Throws<InvalidOperationException>(() => buffer.Flush(Stream.Null));
                        bulk.Dispose();
                        bulk.Dispose();
                        Check.Throws<ObjectDisposedException>(() => bulk.GetSpan());
                        Check.Throws<ObjectDisposedException>(() => bulk.Advance(0));
                        Check.Equal(0, bulk.Length);
                        Check.Equal(":5\r\n$3\r\nabc\r\n", Encoding.Latin1.GetString(buffer.WrittenSpan));

                        RespBulkScope again = buffer.BeginBulk();
                        Check.True(Object.ReferenceEquals(bulk, again), "one scope instance per buffer");
                        again.Advance(0);
                        buffer.Clear();
                        Check.Equal(0, buffer.Length);
                        Check.Throws<ObjectDisposedException>(() => again.GetSpan());
                        again.Dispose();
                        Check.Equal(0, buffer.Length, "disposing an abandoned scope writes nothing");
                        buffer.AppendInteger(1);
                        Check.Equal(":1\r\n", Encoding.Latin1.GetString(buffer.WrittenSpan));

                        RespBulkScope open = buffer.BeginBulk();
                        buffer.Dispose();
                        open.Dispose();
                        Check.Throws<ObjectDisposedException>(() => open.GetMemory());
                    }
                }),

                Cases.Sync(SuiteId, "json-bulk", "Utf8JsonWriter writes a bulk payload straight into BeginBulk", () =>
                {
                    Dictionary<string, object> document = new Dictionary<string, object>
                    {
                        { "name", "redish" },
                        { "values", new int[] { 1, 2, 3 } },
                        { "text", new string('x', 70000) },
                    };
                    byte[] expectedJson = JsonSerializer.SerializeToUtf8Bytes(document);
                    foreach (RespVersionEnum protocol in new RespVersionEnum[] { RespVersionEnum.RESP2, RespVersionEnum.RESP3 })
                    {
                        string actual = Write(protocol, b =>
                        {
                            b.AppendArrayHeader(2);
                            using (RespBulkScope bulk = b.BeginBulk())
                            using (Utf8JsonWriter json = new Utf8JsonWriter(bulk))
                            {
                                JsonSerializer.Serialize(json, document);
                            }

                            b.AppendInteger(7);
                        });
                        string expected = "*2\r\n$" + expectedJson.Length + "\r\n" + Encoding.Latin1.GetString(expectedJson) + "\r\n:7\r\n";
                        Check.True(expected == actual, "JSON bulk frame, " + protocol);
                    }
                }),

                Cases.Sync(SuiteId, "allocation", "Building and flushing typical replies allocates nothing after warm-up (Release)", () =>
                {
                    using (RespReplyBuffer buffer = new RespReplyBuffer())
                    using (MemoryStream sink = new MemoryStream(1 << 20))
                    {
                        byte[] value = Encoding.ASCII.GetBytes("some value of moderate length for a reply");
                        Utf8JsonWriter json = new Utf8JsonWriter(buffer.BeginBulk());
                        buffer.Clear();
                        for (int i = 0; i < 200; i++) BuildTypicalReplies(buffer, json, value, sink, i);
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        for (int i = 0; i < 5000; i++) BuildTypicalReplies(buffer, json, value, sink, i);
                        long after = GC.GetAllocatedBytesForCurrentThread();
                        Console.WriteLine("    5000 typical reply batches: " + (after - before) + " bytes allocated");
                        if (Release) Check.Equal(0L, after - before, "bytes allocated");
                        json.Dispose();
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP reply writer", cases);
        }

        #endregion


        #region Private-Methods

        private static string Hello3
        {
            get
            {
                return "%7\r\n$6\r\nserver\r\n$5\r\nredis\r\n$7\r\nversion\r\n$6\r\n8.12.1\r\n$5\r\nproto\r\n:3\r\n$2\r\nid\r\n:63\r\n"
                    + "$4\r\nmode\r\n$10\r\nstandalone\r\n$4\r\nrole\r\n$6\r\nmaster\r\n$7\r\nmodules\r\n*0\r\n";
            }
        }

        private static byte[] Ascii(string text)
        {
            return Encoding.ASCII.GetBytes(text);
        }

        private static string Write(RespVersionEnum protocol, Action<RespReplyBuffer> write)
        {
            using (RespReplyBuffer buffer = new RespReplyBuffer(16))
            {
                buffer.Protocol = protocol;
                write(buffer);
                return Encoding.Latin1.GetString(buffer.WrittenSpan);
            }
        }

        private static void DebugMap(RespReplyBuffer b)
        {
            b.AppendMapHeader(3);
            b.AppendInteger(0);
            b.AppendBoolean(false);
            b.AppendInteger(1);
            b.AppendBoolean(true);
            b.AppendInteger(2);
            b.AppendBoolean(false);
        }

        private static void DebugAttribute(RespReplyBuffer b)
        {
            if (b.AppendAttributeHeader(1))
            {
                b.AppendBulk(Ascii("key-popularity"));
                b.AppendArrayHeader(2);
                b.AppendBulk(Ascii("key:123"));
                b.AppendInteger(90);
            }

            b.AppendBulk(Ascii(AttributeReply));
        }

        private static void DebugPush(RespReplyBuffer b)
        {
            b.AppendPushHeader(2);
            b.AppendBulk(Ascii("server-cpu-usage"));
            b.AppendInteger(42);
        }

        private static void DebugCommon(RespReplyBuffer b)
        {
            b.AppendArrayHeader(3);
            b.AppendInteger(0);
            b.AppendInteger(1);
            b.AppendInteger(2);
            b.AppendBulk(Ascii("Hello World"));
            b.AppendInteger(12345);
        }

        private static void WriteHello(RespReplyBuffer b)
        {
            b.AppendMapHeader(7);
            b.AppendBulk(Ascii("server"));
            b.AppendBulk(Ascii("redis"));
            b.AppendBulk(Ascii("version"));
            b.AppendBulk(Ascii("8.12.1"));
            b.AppendBulk(Ascii("proto"));
            b.AppendInteger(3);
            b.AppendBulk(Ascii("id"));
            b.AppendInteger(63);
            b.AppendBulk(Ascii("mode"));
            b.AppendBulk(Ascii("standalone"));
            b.AppendBulk(Ascii("role"));
            b.AppendBulk(Ascii("master"));
            b.AppendBulk(Ascii("modules"));
            b.AppendArrayHeader(0);
        }

        private static void BuildTypicalReplies(RespReplyBuffer buffer, Utf8JsonWriter json, byte[] value, Stream sink, int i)
        {
            buffer.Protocol = (i & 1) == 0 ? RespVersionEnum.RESP3 : RespVersionEnum.RESP2;
            buffer.AppendSimpleString("OK");
            buffer.AppendSimpleString("QUEUED"u8);
            buffer.AppendError("ERR wrong number of arguments"u8);
            buffer.AppendInteger(i);
            buffer.AppendBulk(value);
            buffer.AppendNull();
            buffer.AppendNullArray();
            buffer.AppendMapHeader(2);
            buffer.AppendBulk("score"u8);
            buffer.AppendDouble(i * 0.37);
            buffer.AppendBulk("flag"u8);
            buffer.AppendBoolean((i & 2) == 0);
            buffer.AppendSetHeader(1);
            buffer.AppendBigNumber("3492890328409238509324850943850943825024385"u8);
            buffer.AppendPushHeader(1);
            buffer.AppendVerbatim("txt"u8, value);
            if (buffer.AppendAttributeHeader(1))
            {
                buffer.AppendBulk("ttl"u8);
                buffer.AppendInteger(10);
            }

            buffer.AppendArrayHeader(1);
            using (RespBulkScope bulk = buffer.BeginBulk())
            {
                json.Reset(bulk);
                json.WriteStartObject();
                json.WriteNumber("id"u8, i);
                json.WriteString("name"u8, "redish"u8);
                json.WriteEndObject();
                json.Flush();
            }

            sink.Position = 0;
            buffer.Flush(sink);
        }

        private static double RandomDouble(Random random)
        {
            switch (random.Next(4))
            {
                case 0:
                    {
                        // Any finite double.
                        while (true)
                        {
                            double d = BitConverter.Int64BitsToDouble(random.NextInt64());
                            if (!Double.IsNaN(d) && !Double.IsInfinity(d)) return d;
                        }
                    }
                case 1:
                    return Math.Round(random.NextDouble() * 1000, random.Next(6)) * (random.Next(2) == 0 ? 1 : -1);
                case 2:
                    return random.NextDouble() * Math.Pow(10, random.Next(-30, 30));
                default:
                    return random.Next(-100000, 100000) / Math.Pow(10, random.Next(0, 12));
            }
        }

        private static async Task CompareDoublesWithRedisAsync(CancellationToken ct)
        {
            List<double> values = new List<double>(_DoubleValues);
            Random random = new Random(29);
            for (int i = 0; i < 4000; i++) values.Add(RandomDouble(random));

            string[] parts = RedisReference.Endpoint.Split(':');
            using (TcpClient client = new TcpClient())
            {
                await client.ConnectAsync(parts[0], Int32.Parse(parts[1]), ct).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                using (RespReplyBuffer request = new RespReplyBuffer())
                {
                    request.AppendArrayHeader(2);
                    request.AppendBulk("HELLO"u8);
                    request.AppendBulk("3"u8);
                    foreach (double value in values)
                    {
                        // Lua's tonumber is strtod, so the "R" text is the exact double; NaN and infinities by arithmetic.
                        string expression = Double.IsNaN(value) ? "0/0" : Double.IsPositiveInfinity(value) ? "1/0" : Double.IsNegativeInfinity(value) ? "-1/0" : "tonumber(ARGV[1])";
                        request.AppendArrayHeader(4);
                        request.AppendBulk("EVAL"u8);
                        request.AppendBulk(Encoding.ASCII.GetBytes("redis.setresp(3); return {double=" + expression + "}"));
                        request.AppendBulk("0"u8);
                        request.AppendBulk(Encoding.ASCII.GetBytes(value.ToString("R", CultureInfo.InvariantCulture)));
                    }

                    await request.FlushAsync(stream, ct).ConfigureAwait(false);
                }

                RespReplyReader reader = new RespReplyReader();
                byte[] received = new byte[1 << 20];
                int length = 0;
                int replies = 0;
                using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    while (replies < values.Count + 1)
                    {
                        int n = await stream.ReadAsync(received.AsMemory(length), timeout.Token).ConfigureAwait(false);
                        if (n <= 0) Check.Fail("Redis closed the connection");
                        length += n;
                        int offset = 0;
                        while (true)
                        {
                            RespReplyStatusEnum status = reader.TryRead(received.AsSpan(offset, length - offset), out RespReplyValue reply, out int consumed);
                            if (status == RespReplyStatusEnum.Incomplete) break;
                            Check.Equal(RespReplyStatusEnum.Complete, status, "Redis's reply reads");
                            if (replies == 0)
                            {
                                Check.Equal(RespDataType.Map, reply.Type, "HELLO 3 is a map");
                            }
                            else
                            {
                                double value = values[replies - 1];
                                Check.Equal(RespDataType.Double, reply.Type, "double reply");
                                string mine = Write(RespVersionEnum.RESP3, b => b.AppendDouble(value));
                                Check.Equal("," + reply.Text + "\r\n", mine, value.ToString("R", CultureInfo.InvariantCulture));
                            }

                            replies++;
                            offset += consumed;
                        }

                        Buffer.BlockCopy(received, offset, received, 0, length - offset);
                        length -= offset;
                    }
                }

                Console.WriteLine("    compared " + values.Count + " doubles with Redis at " + RedisReference.Endpoint);
            }
        }

        #endregion

    }
}
