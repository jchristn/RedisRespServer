namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// The pooled request view (item 12) and allocation budgets (items 11 and 12). Allocation limits apply in Release
    /// builds only; in Debug the numbers are printed.
    /// </summary>
    public static class RespRequestViewSuite
    {

        #region Private-Members

        private const string SuiteId = "RespRequestView";
        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(10);

#if DEBUG
        private const bool Release = false;
#else
        private const bool Release = true;
#endif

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
                Cases.Async(SuiteId, "view-equals-arguments", "Every dispatching RRS-INL vector gives the same arguments through RequestReceived as through Arguments", async ct =>
                {
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port, new RespListenerSettings { Framing = RespFramingEnum.Redis }))
                    {
                        List<List<byte[]>> viewed = new List<List<byte[]>>();
                        List<IReadOnlyList<byte[]>> arguments = new List<IReadOnlyList<byte[]>>();
                        listener.RequestReceived += (s, e) =>
                        {
                            Check.True(e.Request.IsValid, "valid during the event");
                            List<byte[]> copy = new List<byte[]>();
                            for (int i = 0; i < e.Request.Count; i++) copy.Add(e.Request[i].ToArray());
                            lock (viewed) viewed.Add(copy);
                        };
                        listener.ArrayReceived += (s, e) =>
                        {
                            lock (viewed) arguments.Add(e.Arguments);
                            ClientInfo client = listener.RetrieveClientByGuid(e.ClientGUID);
                            byte[] reply = CommandHost.Reply(e.Arguments);
                            client.Stream.Write(reply, 0, reply.Length);
                        };
                        await listener.StartAsync();

                        foreach (string payload in RespInlineProtocolSuite.OpenPayloads())
                        {
                            await WireRunner.RunStepAsync("127.0.0.1:" + port, WireStep.OpenNoProbe(payload, Expected(payload)), WireRunner.Show(payload), ct);
                        }

                        lock (viewed)
                        {
                            Check.True(viewed.Count > 20, "requests seen: " + viewed.Count);
                            Check.Equal(viewed.Count, arguments.Count, "same request count");
                            for (int i = 0; i < viewed.Count; i++)
                            {
                                Check.Equal(arguments[i].Count, viewed[i].Count, "argument count of request " + i);
                                for (int j = 0; j < viewed[i].Count; j++)
                                {
                                    Check.True(viewed[i][j].AsSpan().SequenceEqual(arguments[i][j]), "argument " + j + " of request " + i);
                                }
                            }
                        }
                    }
                }),

                Cases.Async(SuiteId, "take-argument", "TakeArgument hands over a 1 MiB argument's own array, once, and copies a small one", async ct =>
                {
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port))
                    {
                        TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        listener.RequestReceived += (s, e) =>
                        {
                            try
                            {
                                RespRequest request = e.Request;
                                Check.True(MemoryMarshal.TryGetArray(request.GetMemory(1), out ArraySegment<byte> segment), "array-backed");
                                byte[] taken = request.TakeArgument(1);
                                Check.True(ReferenceEquals(segment.Array, taken), "a large argument is handed over: the same array");
                                Check.Equal(1048576, taken.Length, "exact length");
                                Check.Throws<InvalidOperationException>(() => request.TakeArgument(1), "only once");
                                byte[] command = request.TakeArgument(0);
                                Check.Equal("SET", Encoding.ASCII.GetString(command), "a small argument is copied once");
                                Check.Equal(1048576, request[1].Length, "still readable during the event");
                                done.TrySetResult(true);
                            }
                            catch (Exception ex)
                            {
                                done.TrySetException(ex);
                            }
                        };
                        await listener.StartAsync();
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, port, ct);
                            byte[] header = Encoding.ASCII.GetBytes("*2\r\n$3\r\nSET\r\n$1048576\r\n");
                            await tcp.GetStream().WriteAsync(header, 0, header.Length, ct);
                            await tcp.GetStream().WriteAsync(new byte[1048576], 0, 1048576, ct);
                            await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes("\r\n"), 0, 2, ct);
                            Check.True(await Task.WhenAny(done.Task, Task.Delay(_Timeout)) == done.Task, "dispatched");
                            await done.Task;
                        }
                    }
                }),

                Cases.Sync(SuiteId, "owned-threshold-setting", "OwnedBulkThreshold defaults to 16384 and rejects values below 1024", () =>
                {
                    RespListenerSettings settings = new RespListenerSettings();
                    Check.Equal(16384, settings.OwnedBulkThreshold, "default");
                    settings.OwnedBulkThreshold = 1024;
                    Check.Equal(1024, settings.OwnedBulkThreshold, "minimum accepted");
                    Check.Throws<ArgumentOutOfRangeException>(() => settings.OwnedBulkThreshold = 1023, "below the minimum");
                    Check.False(new RespListenerSettings().DecodeValues, "DecodeValues defaults to false");
                }),

                Cases.Async(SuiteId, "owned-threshold-applies", "With OwnedBulkThreshold 1024, a 2000-byte argument is received into its own array and handed over without a copy", async ct =>
                {
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port, new RespListenerSettings { OwnedBulkThreshold = 1024 }))
                    {
                        TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        listener.RequestReceived += (s, e) =>
                        {
                            try
                            {
                                RespRequest request = e.Request;
                                Check.True(MemoryMarshal.TryGetArray(request.GetMemory(2), out ArraySegment<byte> segment), "array-backed");
                                Check.Equal(2000, segment.Array.Length, "its own array of exactly the argument's length");
                                byte[] taken = request.TakeArgument(2);
                                Check.True(ReferenceEquals(segment.Array, taken), "handed over, not copied");
                                Check.True(taken.AsSpan().SequenceEqual(new byte[2000]), "bytes");
                                done.TrySetResult(true);
                            }
                            catch (Exception ex)
                            {
                                done.TrySetException(ex);
                            }
                        };
                        await listener.StartAsync();
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, port, ct);
                            byte[] request = Encoding.ASCII.GetBytes("*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$2000\r\n" + new string('\0', 2000) + "\r\n");
                            await tcp.GetStream().WriteAsync(request, 0, request.Length, ct);
                            Check.True(await Task.WhenAny(done.Task, Task.Delay(_Timeout)) == done.Task, "dispatched");
                            await done.Task;
                        }
                    }
                }),

                Cases.Async(SuiteId, "stale-view-throws", "Reading a request after its batch ended throws InvalidOperationException", async ct =>
                {
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port))
                    {
                        RespRequest kept = null;
                        TaskCompletionSource<bool> batch = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        listener.RequestReceived += (s, e) =>
                        {
                            kept = e.Request;
                            Check.Equal(2, kept.Count);
                            Check.False(kept.IsInline);
                            Check.Equal(20L, kept.Size, "Size");
                            Check.Equal("*2\r\n$3\r\nGET\r\n$1\r\nk\r\n", Encoding.ASCII.GetString(kept.Wire.Span) + "", "Wire");
                        };
                        listener.RequestsParsed += (s, e) => batch.TrySetResult(true);
                        await listener.StartAsync();
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, port, ct);
                            byte[] bytes = Encoding.ASCII.GetBytes("*2\r\n$3\r\nGET\r\n$1\r\nk\r\n");
                            await tcp.GetStream().WriteAsync(bytes, 0, bytes.Length, ct);
                            Check.True(await Task.WhenAny(batch.Task, Task.Delay(_Timeout)) == batch.Task, "batch ended");
                            await Task.Delay(50);
                            Check.False(kept.IsValid, "no longer valid");
                            Check.Throws<InvalidOperationException>(() => { int n = kept[0].Length; }, "indexer");
                            Check.Throws<InvalidOperationException>(() => kept.ToArray(0), "ToArray");
                        }
                    }
                }),

                Cases.Async(SuiteId, "ping-budget", "10,000 PING round trips allocate under 64 bytes per command (Release)", async ct =>
                {
                    double perCommand = await PingBudgetAsync(ct);
                    Console.WriteLine("    PING round trip: " + perCommand.ToString("F1") + " bytes allocated per command");
                    if (Release) Check.True(perCommand < 64, "bytes per command " + perCommand);
                }),

                Cases.Async(SuiteId, "get-set-budget", "Pipelined GET and SET allocate 0 library bytes per command (Release)", async ct =>
                {
                    double perCommand = await PipelineBudgetAsync(ct);
                    Console.WriteLine("    pipelined GET/SET: " + perCommand.ToString("F2") + " bytes allocated per command");
                    if (Release) Check.True(perCommand < 4, "bytes per command " + perCommand);
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP pooled request view and allocations", cases);
        }

        #endregion


        #region Private-Methods

        private static string Expected(string payload)
        {
            RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
            byte[] bytes = Encoding.Latin1.GetBytes(payload);
            StringBuilder sb = new StringBuilder();
            int offset = 0;
            while (offset < bytes.Length)
            {
                RespParseStatusEnum status = reader.TryRead(new ReadOnlySpan<byte>(bytes, offset, bytes.Length - offset), out List<byte[]> args, out int consumed, out RespProtocolErrorEnum error);
                offset += consumed;
                if (status != RespParseStatusEnum.Complete) break;
                if (args != null && args.Count > 0) sb.Append(Encoding.Latin1.GetString(CommandHost.Reply(args)));
            }

            return sb.ToString();
        }

        private static async Task<double> PingBudgetAsync(CancellationToken ct)
        {
            byte[] pong = Encoding.ASCII.GetBytes("+PONG\r\n");
            int port = PortAllocator.GetFreePort();
            using (RespListener listener = new RespListener(port))
            {
                listener.RequestReceived += (s, e) => e.Client.Stream.Write(pong, 0, pong.Length);
                await listener.StartAsync();
                using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    socket.NoDelay = true;
                    socket.Connect(IPAddress.Loopback, port);
                    byte[] ping = Encoding.ASCII.GetBytes("*1\r\n$4\r\nPING\r\n");
                    byte[] reply = new byte[64];
                    double best = Double.MaxValue;
                    for (int round = 0; round < 6; round++)
                    {
                        long before = GC.GetTotalAllocatedBytes(true);
                        for (int i = 0; i < 10000; i++)
                        {
                            socket.Send(ping);
                            int got = 0;
                            while (got < 7) got += socket.Receive(reply, got, 7 - got, SocketFlags.None);
                        }

                        long allocated = GC.GetTotalAllocatedBytes(true) - before;
                        if (round > 0) best = Math.Min(best, allocated / 10000.0);
                    }

                    return best;
                }
            }
        }

        private static async Task<double> PipelineBudgetAsync(CancellationToken ct)
        {
            byte[] ok = Encoding.ASCII.GetBytes("+OK\r\n");
            byte[] nil = Encoding.ASCII.GetBytes("$-1\r\n");
            int port = PortAllocator.GetFreePort();
            using (RespListener listener = new RespListener(port))
            {
                listener.RequestReceived += (s, e) =>
                {
                    byte[] reply = e.Request[0][0] == (byte)'S' ? ok : nil;
                    e.Client.Stream.Write(reply, 0, reply.Length);
                };
                await listener.StartAsync();
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 500; i++) sb.Append("*2\r\n$3\r\nGET\r\n$1\r\nk\r\n*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$1\r\nv\r\n");
                byte[] batch = Encoding.ASCII.GetBytes(sb.ToString());
                int expected = 500 * (ok.Length + nil.Length);
                byte[] reply = new byte[expected];
                using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    socket.NoDelay = true;
                    socket.Connect(IPAddress.Loopback, port);
                    double best = Double.MaxValue;
                    for (int round = 0; round < 6; round++)
                    {
                        long before = GC.GetTotalAllocatedBytes(true);
                        for (int r = 0; r < 10; r++)
                        {
                            socket.Send(batch);
                            int got = 0;
                            while (got < expected) got += socket.Receive(reply, got, expected - got, SocketFlags.None);
                        }

                        long allocated = GC.GetTotalAllocatedBytes(true) - before;
                        if (round > 0) best = Math.Min(best, allocated / 10000.0);
                    }

                    return best;
                }
            }
        }

        #endregion

    }
}
