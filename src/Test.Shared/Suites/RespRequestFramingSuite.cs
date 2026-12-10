namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// RRS-INL-16 to 25: library-only request framing cases: every split point, the configurable limits, the
    /// unauthenticated limits, host-handled and default protocol errors, the security log rate limit, and DataReceived.
    /// </summary>
    public static class RespRequestFramingSuite
    {

        #region Private-Members

        private const string SuiteId = "RespRequestFraming";
        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(10);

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
                Cases.Sync(SuiteId, "RRS-INL-16", "RRS-INL-16: Every split point gives the same requests as one write", () =>
                {
                    RespListenerSettings settings = new RespListenerSettings { Framing = RespFramingEnum.Redis };
                    foreach (string payload in RespInlineProtocolSuite.OpenPayloads())
                    {
                        byte[] bytes = Encoding.Latin1.GetBytes(payload);
                        if (bytes.Length > 16384) continue;
                        List<List<byte[]>> whole = Feed(settings, bytes, new int[0]);
                        Check.True(whole.Count > 0 || payload.Trim().Length == 0, "requests parsed from " + WireRunner.Show(payload));

                        for (int at = 1; at < bytes.Length; at++)
                        {
                            AssertSame(whole, Feed(settings, bytes, new int[] { at }), payload, "split at " + at);
                        }

                        AssertSame(whole, Feed(settings, bytes, Enumerable.Range(1, Math.Max(0, bytes.Length - 1)).ToArray()), payload, "one byte per write");
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-16-wire", "RRS-INL-16: One byte per write over the wire gives the same replies", async ct =>
                {
                    using (CommandHost host = await CommandHost.StartAsync())
                    {
                        RespListenerSettings settings = new RespListenerSettings { Framing = RespFramingEnum.Redis };
                        foreach (string payload in RespInlineProtocolSuite.OpenPayloads())
                        {
                            byte[] bytes = Encoding.Latin1.GetBytes(payload);
                            if (bytes.Length > 2048) continue;
                            MemoryStream expected = new MemoryStream();
                            foreach (List<byte[]> request in Feed(settings, bytes, new int[0]))
                            {
                                byte[] reply = CommandHost.Reply(request);
                                expected.Write(reply, 0, reply.Length);
                            }

                            using (TcpClient tcp = new TcpClient())
                            {
                                tcp.NoDelay = true;
                                await tcp.ConnectAsync("127.0.0.1", host.Port, ct);
                                NetworkStream stream = tcp.GetStream();
                                for (int i = 0; i < bytes.Length; i++) await stream.WriteAsync(bytes, i, 1, ct);
                                byte[] got = await ReadExactlyAsync(stream, (int)expected.Length, ct);
                                Check.Equal(WireRunner.Show(Encoding.Latin1.GetString(expected.ToArray())), WireRunner.Show(Encoding.Latin1.GetString(got)),
                                    "replies for " + WireRunner.Show(payload));
                            }
                        }

                        Check.Equal(0, host.ProtocolErrors.Count, "no protocol errors");
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-17", "RRS-INL-17: MaxBulkLength and MaxBulkLengthProvider, read on every header", async ct =>
                {
                    RespListenerSettings settings = new RespListenerSettings { Framing = RespFramingEnum.Redis, MaxBulkLength = 1048576 };
                    using (CommandHost host = await CommandHost.StartAsync(settings))
                    {
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Closed("*1\r\n$1048577\r\n", "-ERR Protocol error: invalid bulk length\r\n"), "over the limit", ct);
                        string big = new string('a', 1048576);
                        await WireRunner.RunStepAsync(host.Endpoint,
                            WireStep.Open("*2\r\n$4\r\nECHO\r\n$1048576\r\n" + big + "\r\n", "$1048576\r\n" + big + "\r\n"), "at the limit", ct);

                        host.Listener.Settings.MaxBulkLength = 1024;
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Closed("*1\r\n$1025\r\n", "-ERR Protocol error: invalid bulk length\r\n"), "after lowering", ct);
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Open("*2\r\n$4\r\nECHO\r\n$1024\r\n" + new string('b', 1024) + "\r\n",
                            "$1024\r\n" + new string('b', 1024) + "\r\n"), "at the lowered limit", ct);

                        long limit = 10;
                        host.Listener.Settings.MaxBulkLengthProvider = () => limit;
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Closed("*1\r\n$11\r\n", "-ERR Protocol error: invalid bulk length\r\n"), "provider", ct);
                        limit = 20;
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Open("*2\r\n$4\r\nECHO\r\n$11\r\nhello world\r\n", "$11\r\nhello world\r\n"), "provider raised", ct);
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-18", "RRS-INL-18: MaxMultibulkLength", async ct =>
                {
                    RespListenerSettings settings = new RespListenerSettings { Framing = RespFramingEnum.Redis, MaxMultibulkLength = 3 };
                    using (CommandHost host = await CommandHost.StartAsync(settings))
                    {
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Closed("*4\r\n", "-ERR Protocol error: invalid multibulk length\r\n"), "over", ct);
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Open("*3\r\n$4\r\nPING\r\n$1\r\na\r\n$1\r\nb\r\n",
                            "-ERR wrong number of arguments for 'ping' command\r\n"), "at", ct);
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-19", "RRS-INL-19: Unauthenticated multibulk and bulk limits", async ct =>
                {
                    bool required = true;
                    RespListenerSettings settings = new RespListenerSettings { Framing = RespFramingEnum.Redis, AuthenticationRequired = g => required };
                    string ten = "*10\r\n$4\r\nPING\r\n" + String.Concat(Enumerable.Repeat("$1\r\na\r\n", 9));
                    string eleven = "*11\r\n$4\r\nPING\r\n" + String.Concat(Enumerable.Repeat("$1\r\na\r\n", 10));
                    string wrongArgs = "-ERR wrong number of arguments for 'ping' command\r\n";
                    string echo16384 = "*2\r\n$4\r\nECHO\r\n$16384\r\n" + new string('z', 16384) + "\r\n";
                    string echo16385 = "*2\r\n$4\r\nECHO\r\n$16385\r\n" + new string('z', 16385) + "\r\n";
                    using (CommandHost host = await CommandHost.StartAsync(settings))
                    {
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Closed(eleven, "-ERR Protocol error: unauthenticated multibulk length\r\n"), "11 elements", ct);
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Closed(echo16385, "-ERR Protocol error: unauthenticated bulk length\r\n"), "16385 bytes", ct);
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Open(ten, wrongArgs), "10 elements", ct);
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Open(echo16384, "$16384\r\n" + new string('z', 16384) + "\r\n"), "16384 bytes", ct);

                        required = false;
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Open(eleven, wrongArgs), "11 elements authenticated", ct);
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Open(echo16385, "$16385\r\n" + new string('z', 16385) + "\r\n"), "16385 bytes authenticated", ct);
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-20", "RRS-INL-20: A host-handled protocol error keeps pipeline order", async ct =>
                {
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port, new RespListenerSettings { Framing = RespFramingEnum.Redis }))
                    {
                        BlockingCollection<Func<Task>> queue = new BlockingCollection<Func<Task>>();
                        Task worker = Task.Run(async () =>
                        {
                            foreach (Func<Task> work in queue.GetConsumingEnumerable())
                            {
                                await Task.Delay(50);
                                try { await work(); } catch { }
                            }
                        });

                        listener.ArrayReceived += (s, e) =>
                        {
                            ClientInfo client = listener.RetrieveClientByGuid(e.ClientGUID);
                            byte[] reply = CommandHost.Reply(e.Arguments);
                            queue.Add(() => client.Stream.WriteAsync(reply, 0, reply.Length));
                        };
                        listener.ProtocolError += (s, e) =>
                        {
                            e.Handled = true;
                            ClientInfo client = listener.RetrieveClientByGuid(e.ClientGUID);
                            byte[] reply = e.Reply;
                            Guid guid = e.ClientGUID;
                            queue.Add(async () =>
                            {
                                await client.Stream.WriteAsync(reply, 0, reply.Length);
                                listener.DisconnectClientByGuid(guid);
                            });
                        };

                        await listener.StartAsync();
                        await WireRunner.RunStepAsync("127.0.0.1:" + port, WireStep.Closed("PING\r\nPING\r\nPING\r\n*x\r\n",
                            "+PONG\r\n+PONG\r\n+PONG\r\n-ERR Protocol error: invalid multibulk length\r\n"), "queued replies", ct);
                        queue.CompleteAdding();
                        await worker;
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-21", "RRS-INL-21: Default protocol error handling replies, closes, and raises one disconnect", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        List<ClientDisconnectedEventArgs> disconnects = new List<ClientDisconnectedEventArgs>();
                        harness.Listener.ClientDisconnected += (s, e) => { lock (disconnects) disconnects.Add(e); };
                        await WireRunner.RunStepAsync("127.0.0.1:" + harness.Port,
                            WireStep.Closed("*x\r\n", "-ERR Protocol error: invalid multibulk length\r\n"), "default", ct);
                        Check.True(await harness.WaitForDisconnectedEventsAsync(1, _Timeout), "disconnected");
                        await Task.Delay(200);
                        lock (disconnects)
                        {
                            Check.Equal(1, disconnects.Count, "exactly one ClientDisconnected");
                            Check.Equal("Protocol error", disconnects[0].Reason, "reason");
                        }
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-22", "RRS-INL-22: Handled but never closed: the listener closes after ProtocolErrorCloseTimeout", async ct =>
                {
                    RespListenerSettings settings = new RespListenerSettings { ProtocolErrorCloseTimeout = TimeSpan.FromMilliseconds(500) };
                    using (ListenerHarness harness = await ListenerHarness.StartAsync(settings))
                    {
                        harness.Listener.ProtocolError += (s, e) => e.Handled = true;
                        Stopwatch sw = Stopwatch.StartNew();
                        await WireRunner.RunStepAsync("127.0.0.1:" + harness.Port, WireStep.Closed("*x\r\n", ""), "handled", ct);
                        sw.Stop();
                        Check.True(sw.ElapsedMilliseconds >= 400 && sw.ElapsedMilliseconds < 3000, "closed after about 500 ms, took " + sw.ElapsedMilliseconds);
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-23", "RRS-INL-23: Bytes after a protocol error are ignored", async ct =>
                {
                    using (CommandHost host = await CommandHost.StartAsync())
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync("127.0.0.1", host.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] first = Encoding.ASCII.GetBytes("*x\r\nPING\r\n");
                        await stream.WriteAsync(first, 0, first.Length, ct);
                        byte[] garbage = new byte[65536];
                        new Random(7).NextBytes(garbage);
                        try
                        {
                            for (int i = 0; i < 16; i++) await stream.WriteAsync(garbage, 0, garbage.Length, ct);
                        }
                        catch (IOException)
                        {
                            // Closed while writing.
                        }

                        MemoryStream got = new MemoryStream();
                        byte[] buffer = new byte[4096];
                        try
                        {
                            using (CancellationTokenSource cts = new CancellationTokenSource(_Timeout))
                            {
                                while (true)
                                {
                                    int n = await stream.ReadAsync(buffer, 0, buffer.Length, cts.Token);
                                    if (n <= 0) break;
                                    got.Write(buffer, 0, n);
                                }
                            }
                        }
                        catch (IOException)
                        {
                            // Reset after the close: the reply may still have arrived.
                        }

                        string reply = Encoding.Latin1.GetString(got.ToArray());
                        Check.True(reply.Length == 0 || reply == "-ERR Protocol error: invalid multibulk length\r\n", "at most the one error reply, got " + WireRunner.Show(reply));
                        Check.True(await host.WaitForDisconnectsAsync(1, _Timeout), "closed");
                        Check.Equal(0, host.Requests.Count, "no dispatch");
                        Check.Equal(1, host.ProtocolErrors.Count, "one protocol error");
                        Check.Equal(0, host.Errors.Count, "no ErrorOccurred");
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-24", "RRS-INL-24: The security warning is logged at most once a minute; every POST raises ProtocolError", async ct =>
                {
                    using (CommandHost host = await CommandHost.StartAsync())
                    {
                        List<string> warnings = new List<string>();
                        host.Listener.Logger = (sev, msg) =>
                        {
                            if (sev == SeverityEnum.Warn) lock (warnings) warnings.Add(msg);
                        };
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Closed("POST / HTTP/1.1\r\n", ""), "first", ct);
                        await WireRunner.RunStepAsync(host.Endpoint, WireStep.Closed("POST / HTTP/1.1\r\n", ""), "second", ct);
                        lock (warnings)
                        {
                            Check.Equal(1, warnings.Count, "one warning");
                            Check.StringContains("Possible SECURITY ATTACK detected. It looks like somebody is sending POST or Host: commands to Redis.", warnings[0]);
                        }

                        Check.Equal(2, host.ProtocolErrors.Count(e => e.Kind == RespProtocolErrorEnum.SecurityWarning), "two ProtocolError events");
                    }
                }),

                Cases.Async(SuiteId, "RRS-INL-25", "RRS-INL-25: DataReceived is raised once per dispatched request, after the typed event", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        List<string> order = new List<string>();
                        harness.Listener.ArrayReceived += (s, e) => { lock (order) order.Add("array"); };
                        harness.Listener.DataReceived += (s, e) => { lock (order) order.Add("data:" + e.IsInline); };
                        await client.SendAsync("PING\r\n*1\r\n$4\r\nPING\r\n");
                        DateTime deadline = DateTime.UtcNow + _Timeout;
                        while (DateTime.UtcNow < deadline)
                        {
                            lock (order) { if (order.Count >= 4) break; }
                            await Task.Delay(10);
                        }

                        await Task.Delay(100);
                        lock (order)
                        {
                            Check.SequenceEqual(new string[] { "array", "data:True", "array", "data:False" }, order, "event order");
                        }
                    }
                }),

                Cases.Sync(SuiteId, "reader-api", "RespRequestReader reads requests, keeps state across calls, and reports errors", () =>
                {
                    RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
                    byte[] bytes = Encoding.ASCII.GetBytes("*2\r\n$3\r\nGET\r\n$1\r\nk\r\nPING\r\n*x\r\n");
                    int offset = 0;
                    RespParseStatusEnum status = reader.TryRead(new ReadOnlySpan<byte>(bytes, 0, 10), out List<byte[]> args, out int consumed, out RespProtocolErrorEnum error);
                    Check.Equal(RespParseStatusEnum.Incomplete, status, "partial");
                    Check.True(reader.InRequest, "InRequest");
                    offset += consumed;
                    status = reader.TryRead(new ReadOnlySpan<byte>(bytes, offset, bytes.Length - offset), out args, out consumed, out error);
                    Check.Equal(RespParseStatusEnum.Complete, status, "complete");
                    Check.Equal(2, args.Count);
                    Check.Equal("GET", Encoding.ASCII.GetString(args[0]));
                    Check.Equal(20L, reader.RequestBytes, "RequestBytes");
                    Check.False(reader.IsInline, "multibulk");
                    offset += consumed;
                    status = reader.TryRead(new ReadOnlySpan<byte>(bytes, offset, bytes.Length - offset), out args, out consumed, out error);
                    Check.Equal(RespParseStatusEnum.Complete, status);
                    Check.True(reader.IsInline, "inline");
                    Check.Equal("PING", Encoding.ASCII.GetString(args[0]));
                    offset += consumed;
                    status = reader.TryRead(new ReadOnlySpan<byte>(bytes, offset, bytes.Length - offset), out args, out consumed, out error);
                    Check.Equal(RespParseStatusEnum.Error, status);
                    Check.Equal(RespProtocolErrorEnum.InvalidMultibulkLength, error);
                    Check.Equal("Protocol error: invalid multibulk length", reader.ErrorMessage);
                    reader.Reset();
                    Check.False(reader.InRequest, "reset");
                }),

                Cases.Sync(SuiteId, "reader-large-bulk", "RespRequestReader fills a large bulk in place through PendingBulk", () =>
                {
                    RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
                    byte[] payload = new byte[100000];
                    new Random(3).NextBytes(payload);
                    byte[] header = Encoding.ASCII.GetBytes("*2\r\n$3\r\nSET\r\n$100000\r\n");
                    RespParseStatusEnum status = reader.TryRead(header, out List<byte[]> args, out int consumed, out RespProtocolErrorEnum error);
                    Check.Equal(RespParseStatusEnum.Incomplete, status);
                    Check.Equal(header.Length, consumed, "header consumed");
                    Check.True(reader.HasPendingBulk, "pending bulk");
                    Check.True(reader.PendingBulkIsOwned, "owned array");
                    Check.Equal(100000, reader.PendingBulk.Length);
                    payload.AsSpan(0, 60000).CopyTo(reader.PendingBulk.Span);
                    reader.AdvanceBulk(60000);
                    Check.Equal(40000, reader.PendingBulk.Length);
                    payload.AsSpan(60000).CopyTo(reader.PendingBulk.Span);
                    reader.AdvanceBulk(40000);
                    status = reader.TryRead(Encoding.ASCII.GetBytes("\r\n"), out args, out consumed, out error);
                    Check.Equal(RespParseStatusEnum.Complete, status);
                    Check.True(args[1].AsSpan().SequenceEqual(payload), "payload");
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP request framing (library)", cases);
        }

        #endregion


        #region Private-Methods

        private static List<List<byte[]>> Feed(RespListenerSettings settings, byte[] bytes, int[] splits)
        {
            RespRequestReader reader = new RespRequestReader(settings);
            List<List<byte[]>> requests = new List<List<byte[]>>();
            List<byte> pending = new List<byte>();
            int start = 0;
            List<int> ends = splits.ToList();
            ends.Add(bytes.Length);
            foreach (int end in ends)
            {
                pending.AddRange(new ArraySegment<byte>(bytes, start, end - start));
                start = end;
                while (true)
                {
                    if (reader.HasPendingBulk && pending.Count > 0)
                    {
                        Memory<byte> target = reader.PendingBulk;
                        int n = Math.Min(target.Length, pending.Count);
                        pending.GetRange(0, n).ToArray().CopyTo(target.Span);
                        pending.RemoveRange(0, n);
                        reader.AdvanceBulk(n);
                        continue;
                    }

                    byte[] window = pending.ToArray();
                    RespParseStatusEnum status = reader.TryRead(window, out List<byte[]> args, out int consumed, out RespProtocolErrorEnum error);
                    pending.RemoveRange(0, consumed);
                    if (status == RespParseStatusEnum.Error) throw new InvalidOperationException("unexpected error " + error);
                    if (status == RespParseStatusEnum.Complete)
                    {
                        if (args != null && args.Count > 0) requests.Add(args);
                        continue;
                    }

                    if (consumed == 0 && !(reader.HasPendingBulk && pending.Count > 0)) break;
                }
            }

            return requests;
        }

        private static void AssertSame(List<List<byte[]>> expected, List<List<byte[]>> actual, string payload, string how)
        {
            string label = WireRunner.Show(payload) + " " + how;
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
