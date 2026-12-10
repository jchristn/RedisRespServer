namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// The incremental reader and large values, ported from PepperX's RespWireSuite: binary values, every prefix,
    /// every chunking (directly received or buffered), buffer boundaries, malformed input, and large values over the
    /// wire. PepperX checked bulk terminators; Redis does not, so the terminator cases here set
    /// <see cref="RespListenerSettings.ValidateBulkTerminator"/>.
    /// </summary>
    public static class RespWireSuite
    {

        #region Private-Members

        private const string SuiteId = "RespWire";
        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(30);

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
                Cases.Sync(SuiteId, "ParseBinary", "Bulk strings carry any byte, including CR, LF, and zero", () =>
                {
                    byte[] value = new byte[256];
                    for (int i = 0; i < value.Length; i++) value[i] = (byte)i;
                    byte[] wire = Frame(Ascii("SET"), Ascii("k"), value);
                    List<List<byte[]>> got = ReadAll(new RespListenerSettings(), wire, wire.Length, false, out long total, out string error);
                    Check.Null(error, "no error");
                    Check.Equal(1, got.Count);
                    Check.True(got[0][2].AsSpan().SequenceEqual(value), "binary value round-trips");
                    Check.Equal((long)wire.Length, total, "request bytes");
                }),

                Cases.Sync(SuiteId, "ParseEveryPrefix", "Every strict prefix of a request is incomplete", () =>
                {
                    byte[] wire = Frame(Ascii("SET"), Ascii("key"), new byte[100]);
                    for (int n = 0; n < wire.Length; n++)
                    {
                        RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
                        RespParseStatusEnum status = reader.TryRead(new ReadOnlySpan<byte>(wire, 0, n), out List<byte[]> args, out int consumed, out RespProtocolErrorEnum error);
                        Check.Equal(RespParseStatusEnum.Incomplete, status, "prefix of " + n + " bytes (" + error + ")");
                    }
                }),

                Cases.Sync(SuiteId, "ReaderSplitReads", "The reader gives the same requests however the bytes are split, directly received or buffered", () =>
                {
                    byte[] wire = Concat(
                        Frame(Ascii("SET"), Ascii("k"), Pattern(100000, 3)),
                        Frame(Ascii("PING")),
                        Ascii("*0\r\n"),
                        Frame(Ascii("SET"), Ascii("e"), Array.Empty<byte>()),
                        Ascii("PING inline\r\n"),
                        Frame(Ascii("APPEND"), Ascii("k"), Pattern(8193, 5)));
                    RespListenerSettings settings = new RespListenerSettings();
                    List<List<byte[]>> expected = ReadAll(settings, wire, wire.Length, false, out long _, out string _);
                    Check.Equal(5, expected.Count, "requests in the pipeline (*0 is empty and dropped)");
                    foreach (int chunk in new int[] { 1, 2, 3, 7, 13, 1024, 8191, 8192, 8193, 65536, wire.Length })
                    {
                        foreach (bool direct in new bool[] { false, true })
                        {
                            string label = "chunk " + chunk + (direct ? " direct" : " buffered");
                            List<List<byte[]>> got = ReadAll(settings, wire, chunk, direct, out long total, out string error);
                            Check.Null(error, label + ": no error");
                            Same(expected, got, label);
                            Check.Equal((long)wire.Length, total, label + ": request bytes add up to the wire");
                        }
                    }
                }),

                Cases.Sync(SuiteId, "ReaderBoundaries", "Bulk strings at and around the buffer, direct-read, and 1 MiB boundaries arrive intact", () =>
                {
                    int[] sizes = new int[] { 0, 1, 8191, 8192, 8193, 16383, 16384, 16385, 65535, 65536, 65537, 1048575, 1048576, 1048577, 2 * 1048576 + 3 };
                    RespListenerSettings settings = new RespListenerSettings();
                    foreach (int size in sizes)
                    {
                        byte[] value = Pattern(size, size);
                        byte[] wire = Frame(Ascii("SET"), Ascii("key"), value);
                        foreach (int chunk in new int[] { 16384, 65536, 4096 + 17 })
                        {
                            foreach (bool direct in new bool[] { false, true })
                            {
                                string label = size + " bytes, chunk " + chunk + (direct ? " direct" : " buffered");
                                List<List<byte[]>> got = ReadAll(settings, wire, chunk, direct, out long total, out string error);
                                Check.Null(error, label + ": no error");
                                Check.Equal(1, got.Count, label + ": one request");
                                Check.Equal(3, got[0].Count, label + ": three arguments");
                                Check.True(got[0][2].AsSpan().SequenceEqual(value), label + ": value intact");
                                Check.Equal((long)wire.Length, total, label + ": request bytes");
                            }
                        }
                    }
                }),

                Cases.Sync(SuiteId, "ReaderMalformed", "Malformed lengths are protocol errors from the reader too, whole or split", () =>
                {
                    RespListenerSettings redis = new RespListenerSettings();
                    RespListenerSettings strict = new RespListenerSettings { ValidateBulkTerminator = true };
                    ReaderError(redis, "*x\r\n", "Protocol error: invalid multibulk length");
                    ReaderError(redis, "*1\r\n+PING\r\n", "Protocol error: expected '$', got '+'");
                    ReaderError(redis, "*1\r\n$-5\r\n", "Protocol error: invalid bulk length");
                    ReaderError(redis, "*1\r\n$-1\r\n", "Protocol error: invalid bulk length");
                    ReaderError(redis, "*1\r\n$abc\r\n", "Protocol error: invalid bulk length");
                    ReaderError(redis, "*1\r\n$\r\n", "Protocol error: invalid bulk length");
                    ReaderError(redis, "*1\r\n$536870913\r\n", "Protocol error: invalid bulk length");
                    ReaderError(redis, "*1\r\n$99999999999999999999\r\n", "Protocol error: invalid bulk length");
                    ReaderError(strict, "*1\r\n$4\r\nPINGxx", "Protocol error: invalid bulk length");
                    ReaderError(strict, "*1\r\n$4\r\nPING\rx", "Protocol error: invalid bulk length");
                    ReaderError(strict, "*2\r\n$4\r\nECHO\r\n$1\r\nab\r\n", "Protocol error: invalid bulk length");

                    byte[] bad = Frame(Ascii("SET"), Ascii("k"), Pattern(1048576, 9));
                    bad[bad.Length - 2] = (byte)'x';
                    foreach (bool direct in new bool[] { false, true })
                    {
                        List<List<byte[]>> got = ReadAll(strict, bad, 65536, direct, out long _, out string error);
                        Check.Equal(0, got.Count, "no request before the error");
                        Check.Equal("Protocol error: invalid bulk length", error, "error after a 1 MiB payload" + (direct ? " (direct)" : ""));
                        got = ReadAll(redis, bad, 65536, direct, out long _, out error);
                        Check.Null(error, "Redis framing does not check the terminator");
                        Check.Equal(1, got.Count, "dispatched as Redis does");
                    }

                    RespRequestReader reader = new RespRequestReader(redis);
                    byte[] head = Ascii("*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$1048576\r\n");
                    Check.Equal(RespParseStatusEnum.Incomplete, reader.TryRead(head, out List<byte[]> none, out int used, out RespProtocolErrorEnum _), "length line only");
                    Check.Null(none, "no arguments yet");
                    Check.Equal(head.Length, used, "the length lines are consumed");
                    Check.True(reader.HasPendingBulk && reader.PendingBulk.Length == 1048576, "the whole payload is pending");
                    Check.True(reader.InRequest, "in a request");
                    reader.Reset();
                    Check.False(reader.InRequest || reader.HasPendingBulk, "reset drops it");
                }),

                Cases.Async(SuiteId, "LargeValueSplit", "A 4 MiB value sent in small writes arrives intact", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync())
                    using (TcpClient tcp = new TcpClient())
                    {
                        tcp.NoDelay = true;
                        await tcp.ConnectAsync(IPAddress.Loopback, host.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] value = Pattern(4 * 1048576, 7);
                        byte[] wire = Frame(Ascii("ECHO"), value);
                        for (int at = 0; at < wire.Length; at += 3001) await stream.WriteAsync(wire, at, Math.Min(3001, wire.Length - at), ct);
                        string header = "$" + value.Length + "\r\n";
                        byte[] got = await ReadExactlyAsync(stream, header.Length + value.Length + 2, ct);
                        Check.Equal(header, Encoding.ASCII.GetString(got, 0, header.Length));
                        Check.True(got.AsSpan(header.Length, value.Length).SequenceEqual(value), "value intact");
                    }
                }),

                Cases.Async(SuiteId, "LargeValuesPipelined", "Large values around 1 MiB, pipelined in one write and in uneven writes, are stored and read back intact", async ct =>
                {
                    int[] sizes = new int[] { 16383, 16384, 16385, 65536, 1048575, 1048576, 1048577, 3 * 1048576 };
                    using (BatchingHost host = await BatchingHost.StartAsync())
                    {
                        foreach (bool uneven in new bool[] { false, true })
                        {
                            MemoryStream ms = new MemoryStream();
                            for (int i = 0; i < sizes.Length; i++)
                            {
                                byte[] f = Frame(Ascii("SET"), Ascii("pv" + uneven + i), Pattern(sizes[i], i + (uneven ? 31 : 11)));
                                ms.Write(f, 0, f.Length);
                            }

                            byte[] ping = Frame(Ascii("PING"));
                            ms.Write(ping, 0, ping.Length);
                            byte[] frame = ms.ToArray();
                            using (TcpClient tcp = new TcpClient())
                            {
                                tcp.NoDelay = true;
                                await tcp.ConnectAsync(IPAddress.Loopback, host.Port, ct);
                                NetworkStream stream = tcp.GetStream();
                                Random random = new Random(17);
                                int offset = 0;
                                while (offset < frame.Length)
                                {
                                    int n = uneven ? Math.Min(frame.Length - offset, random.Next(3) == 0 ? random.Next(1, 4) : random.Next(1, 200000)) : frame.Length;
                                    await stream.WriteAsync(frame, offset, n, ct);
                                    offset += n;
                                }

                                string expected = String.Concat(Enumerable.Repeat("+OK\r\n", sizes.Length)) + "+PONG\r\n";
                                Check.Equal(expected, Encoding.ASCII.GetString(await ReadExactlyAsync(stream, expected.Length, ct)), "replies" + (uneven ? " to uneven writes" : ""));
                                for (int i = 0; i < sizes.Length; i++)
                                {
                                    byte[] get = Frame(Ascii("GET"), Ascii("pv" + uneven + i));
                                    await stream.WriteAsync(get, 0, get.Length, ct);
                                    string header = "$" + sizes[i] + "\r\n";
                                    byte[] got = await ReadExactlyAsync(stream, header.Length + sizes[i] + 2, ct);
                                    Check.Equal(header, Encoding.ASCII.GetString(got, 0, header.Length), "GET " + sizes[i]);
                                    Check.True(got.AsSpan(header.Length, sizes[i]).SequenceEqual(Pattern(sizes[i], i + (uneven ? 31 : 11))), "value " + sizes[i]);
                                }
                            }
                        }
                    }
                }),

                Cases.Async(SuiteId, "LargeValueBadTerminator", "With ValidateBulkTerminator, a 1 MiB value with a bad terminator gets a protocol error after the earlier replies", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync(new RespListenerSettings { ValidateBulkTerminator = true }))
                    using (TcpClient tcp = new TcpClient())
                    {
                        byte[] bad = Frame(Ascii("SET"), Ascii("k"), Pattern(1048576, 2));
                        bad[bad.Length - 1] = (byte)'x';
                        byte[] wire = Concat(Frame(Ascii("PING")), bad);
                        await tcp.ConnectAsync(IPAddress.Loopback, host.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        await stream.WriteAsync(wire, 0, wire.Length, ct);
                        MemoryStream got = new MemoryStream();
                        byte[] buffer = new byte[4096];
                        using (CancellationTokenSource cts = new CancellationTokenSource(_Timeout))
                        {
                            while (true)
                            {
                                int n = await stream.ReadAsync(buffer, 0, buffer.Length, cts.Token);
                                if (n <= 0) break;
                                got.Write(buffer, 0, n);
                            }
                        }

                        Check.Equal("+PONG\r\n-ERR Protocol error: invalid bulk length\r\n", Encoding.ASCII.GetString(got.ToArray()), "replies, then close");
                        Check.Equal(1, host.Requests, "the SET was not dispatched");
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP reader and large values", cases);
        }

        #endregion


        #region Private-Methods

        private static byte[] Ascii(string text)
        {
            return Encoding.ASCII.GetBytes(text);
        }

        private static byte[] Pattern(int size, int seed)
        {
            byte[] value = new byte[size];
            new Random(seed).NextBytes(value);
            return value;
        }

        private static byte[] Concat(params byte[][] parts)
        {
            MemoryStream ms = new MemoryStream();
            foreach (byte[] p in parts) ms.Write(p, 0, p.Length);
            return ms.ToArray();
        }

        private static byte[] Frame(params byte[][] args)
        {
            MemoryStream ms = new MemoryStream();
            byte[] head = Ascii("*" + args.Length + "\r\n");
            ms.Write(head, 0, head.Length);
            foreach (byte[] a in args)
            {
                byte[] len = Ascii("$" + a.Length + "\r\n");
                ms.Write(len, 0, len.Length);
                ms.Write(a, 0, a.Length);
                ms.WriteByte((byte)'\r');
                ms.WriteByte((byte)'\n');
            }

            return ms.ToArray();
        }

        /// <summary>
        /// Feeds the wire to a reader in chunks, as a read loop does: buffered (every byte through TryRead) or direct
        /// (pending bulk payloads received straight into PendingBulk).
        /// </summary>
        private static List<List<byte[]>> ReadAll(RespListenerSettings settings, byte[] wire, int chunk, bool direct, out long total, out string error)
        {
            RespRequestReader reader = new RespRequestReader(settings);
            List<List<byte[]>> requests = new List<List<byte[]>>();
            byte[] buffer = new byte[Math.Max(chunk, 16) * 2 + 65536];
            int start = 0;
            int end = 0;
            int offset = 0;
            total = 0;
            error = null;
            while (true)
            {
                if (direct && start == end && reader.HasPendingBulk && offset < wire.Length)
                {
                    Memory<byte> target = reader.PendingBulk;
                    int n = Math.Min(Math.Min(chunk, target.Length), wire.Length - offset);
                    wire.AsSpan(offset, n).CopyTo(target.Span);
                    offset += n;
                    reader.AdvanceBulk(n);
                    continue;
                }

                while (start < end)
                {
                    RespParseStatusEnum status = reader.TryRead(new ReadOnlySpan<byte>(buffer, start, end - start), out List<byte[]> args, out int consumed, out RespProtocolErrorEnum kind);
                    start += consumed;
                    if (status == RespParseStatusEnum.Error)
                    {
                        error = reader.ErrorMessage;
                        return requests;
                    }

                    if (status == RespParseStatusEnum.Incomplete) break;
                    total += reader.RequestBytes;
                    if (args != null && args.Count > 0) requests.Add(args);
                }

                if (offset >= wire.Length) break;
                if (start > 0)
                {
                    Buffer.BlockCopy(buffer, start, buffer, 0, end - start);
                    end -= start;
                    start = 0;
                }

                if (end + chunk > buffer.Length) Array.Resize(ref buffer, (end + chunk) * 2);
                int take = Math.Min(chunk, wire.Length - offset);
                Buffer.BlockCopy(wire, offset, buffer, end, take);
                end += take;
                offset += take;
            }

            return requests;
        }

        private static void ReaderError(RespListenerSettings settings, string wire, string expected)
        {
            byte[] bytes = Encoding.Latin1.GetBytes(wire);
            foreach (int chunk in new int[] { bytes.Length, 1, 3 })
            {
                foreach (bool direct in new bool[] { false, true })
                {
                    ReadAll(settings, bytes, chunk, direct, out long _, out string error);
                    Check.Equal(expected, error, WireRunner.Show(wire) + " chunk " + chunk + (direct ? " direct" : ""));
                }
            }
        }

        private static void Same(List<List<byte[]>> expected, List<List<byte[]>> actual, string label)
        {
            Check.Equal(expected.Count, actual.Count, label + ": request count");
            for (int i = 0; i < expected.Count; i++)
            {
                Check.Equal(expected[i].Count, actual[i].Count, label + ": argument count of request " + i);
                for (int j = 0; j < expected[i].Count; j++)
                {
                    Check.True(expected[i][j].AsSpan().SequenceEqual(actual[i][j]), label + ": argument " + j + " of request " + i);
                }
            }
        }

        private static async Task<byte[]> ReadExactlyAsync(NetworkStream stream, int count, CancellationToken ct)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(_Timeout);
                while (read < count)
                {
                    int n = await stream.ReadAsync(buffer, read, count - read, cts.Token);
                    if (n <= 0) break;
                    read += n;
                }
            }

            return buffer.AsSpan(0, read).ToArray();
        }

        #endregion

    }
}
