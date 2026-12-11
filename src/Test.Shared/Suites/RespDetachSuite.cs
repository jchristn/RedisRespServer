namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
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
    /// <see cref="RespRequest.Detach"/> and <see cref="OwnedRespRequest"/>: a whole request kept after its batch, with
    /// byte-identical arguments and wire bytes, large arguments moved rather than copied, use after dispose, and no
    /// per-command arrays after warm-up (Release builds only).
    /// </summary>
    public static class RespDetachSuite
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private const string SuiteId = "RespDetach";
        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(10);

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
        /// Builds the suite.
        /// </summary>
        /// <returns>The suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Cases.Async(SuiteId, "survives-batch", "Detached requests keep their arguments and wire after the batch ends and the receive buffer is reused", async ct =>
                {
                    List<string> first = Requests('a');
                    List<string> second = Requests('z');
                    List<OwnedRespRequest> owned = new List<OwnedRespRequest>();
                    List<Exception> failures = new List<Exception>();
                    int batches = 0;
                    SemaphoreSlim batchEnded = new SemaphoreSlim(0);

                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port, new RespListenerSettings { Framing = RespFramingEnum.Redis }))
                    {
                        listener.RequestReceived += (s, e) =>
                        {
                            try
                            {
                                OwnedRespRequest o = e.Request.Detach();
                                lock (owned) owned.Add(o);
                            }
                            catch (Exception ex)
                            {
                                lock (failures) failures.Add(ex);
                            }
                        };
                        listener.RequestsParsed += (s, e) =>
                        {
                            Interlocked.Increment(ref batches);
                            batchEnded.Release();
                        };
                        await listener.StartAsync();

                        using (TcpClient tcp = new TcpClient())
                        {
                            tcp.NoDelay = true;
                            await tcp.ConnectAsync(IPAddress.Loopback, port, ct);
                            NetworkStream stream = tcp.GetStream();
                            await SendAndWaitAsync(stream, first, owned, ct);
                            int firstCount;
                            lock (owned) firstCount = owned.Count;
                            Check.Equal(first.Count, firstCount, "first batch detached");

                            // The same shapes with other bytes: the receive buffer is overwritten at the same offsets.
                            await SendAndWaitAsync(stream, second, owned, ct);
                        }

                        lock (failures) Check.Equal(0, failures.Count, failures.Count > 0 ? failures[0].ToString() : "no failures");
                        Check.True(Volatile.Read(ref batches) >= 2, "at least two batches ended");

                        lock (owned)
                        {
                            Check.Equal(first.Count + second.Count, owned.Count, "every request detached");
                            List<string> all = new List<string>(first);
                            all.AddRange(second);
                            for (int i = 0; i < all.Count; i++)
                            {
                                AssertMatches(all[i], owned[i], "request " + i);
                            }

                            foreach (OwnedRespRequest o in owned) o.Dispose();
                        }
                    }
                }),

                Cases.Async(SuiteId, "identical-to-view", "For every dispatching RRS-INL vector, the detached arguments, Wire, Size, and IsInline equal the view's", async ct =>
                {
                    List<OwnedRespRequest> owned = new List<OwnedRespRequest>();
                    List<List<byte[]>> viewed = new List<List<byte[]>>();
                    List<byte[]> wires = new List<byte[]>();
                    List<Exception> failures = new List<Exception>();
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port, new RespListenerSettings { Framing = RespFramingEnum.Redis }))
                    {
                        listener.RequestReceived += (s, e) =>
                        {
                            try
                            {
                                RespRequest view = e.Request;
                                OwnedRespRequest o = view.Detach();
                                Check.Equal(view.Count, o.Count, "Count");
                                Check.Equal(view.Size, o.Size, "Size");
                                Check.Equal(view.IsInline, o.IsInline, "IsInline");
                                Check.True(view.Wire.Span.SequenceEqual(o.Wire.Span), "Wire");
                                Check.Equal(view.Wire.Length, o.Wire.Length, "Wire length");
                                List<byte[]> copy = new List<byte[]>();
                                for (int i = 0; i < view.Count; i++)
                                {
                                    Check.True(view[i].SequenceEqual(o[i]), "argument " + i);
                                    Check.True(view.GetMemory(i).Span.SequenceEqual(o.GetMemory(i).Span), "GetMemory " + i);
                                    copy.Add(view[i].ToArray());
                                }

                                lock (owned)
                                {
                                    owned.Add(o);
                                    viewed.Add(copy);
                                    wires.Add(view.Wire.ToArray());
                                }
                            }
                            catch (Exception ex)
                            {
                                lock (failures) failures.Add(ex);
                            }
                        };
                        listener.ArrayReceived += (s, e) =>
                        {
                            ClientInfo client = listener.RetrieveClientByGuid(e.ClientGUID);
                            byte[] reply = CommandHost.Reply(e.Arguments);
                            client.Stream.Write(reply, 0, reply.Length);
                        };
                        await listener.StartAsync();

                        foreach (string payload in RespInlineProtocolSuite.OpenPayloads())
                        {
                            await WireRunner.RunStepAsync("127.0.0.1:" + port, WireStep.OpenNoProbe(payload, ExpectedReplies(payload)), WireRunner.Show(payload), ct);
                        }

                        lock (failures) Check.Equal(0, failures.Count, failures.Count > 0 ? failures[0].ToString() : "no failures");
                        lock (owned)
                        {
                            Check.True(owned.Count > 20, "requests seen: " + owned.Count);
                            for (int i = 0; i < owned.Count; i++)
                            {
                                Check.Equal(viewed[i].Count, owned[i].Count, "count of request " + i);
                                for (int j = 0; j < viewed[i].Count; j++)
                                {
                                    Check.True(viewed[i][j].AsSpan().SequenceEqual(owned[i][j]), "argument " + j + " of request " + i + " after its batch");
                                }

                                Check.True(wires[i].AsSpan().SequenceEqual(owned[i].Wire.Span), "wire of request " + i + " after its batch");
                                if (wires[i].Length > 0) Check.Equal((long)wires[i].Length, owned[i].Size, "a contiguous wire is the whole request");
                                owned[i].Dispose();
                            }
                        }
                    }
                }),

                Cases.Async(SuiteId, "large-moved", "Arguments of 16 KiB and more are moved into the detached request, not copied", async ct =>
                {
                    byte[] big = new byte[1048576];
                    new Random(11).NextBytes(big);
                    byte[] second = new byte[20000];
                    new Random(12).NextBytes(second);
                    TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    int seen = 0;
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port, new RespListenerSettings { Framing = RespFramingEnum.Redis }))
                    {
                        listener.RequestReceived += (s, e) =>
                        {
                            try
                            {
                                RespRequest view = e.Request;
                                int n = Interlocked.Increment(ref seen);
                                if (n == 1)
                                {
                                    Check.True(MemoryMarshal.TryGetArray(view.GetMemory(3), out ArraySegment<byte> segment), "the view's argument is array-backed");
                                    OwnedRespRequest o = view.Detach();
                                    Check.True(MemoryMarshal.TryGetArray(o.GetMemory(3), out ArraySegment<byte> moved), "the detached argument is array-backed");
                                    Check.True(ReferenceEquals(segment.Array, moved.Array), "the same array: moved, not copied");
                                    Check.Equal(0, moved.Offset, "whole array");
                                    Check.Equal(big.Length, moved.Count, "whole array length");
                                    Check.Throws<InvalidOperationException>(() => view.TakeArgument(3), "the view no longer hands the array out");
                                    Check.Equal("SET", Encoding.ASCII.GetString(o[0]), "small argument before");
                                    Check.Equal("key", Encoding.ASCII.GetString(o[2]), "small argument between");
                                    Check.Equal("EX", Encoding.ASCII.GetString(o[4]), "small argument after");
                                    Check.Equal(view.Wire.Length, o.Wire.Length, "Wire as the view's (split by the owned argument)");
                                    Check.True(o[3].SequenceEqual(big), "payload");
                                    byte[] taken = o.TakeArgument(3);
                                    Check.True(ReferenceEquals(segment.Array, taken), "the owned request hands the same array out");
                                    Check.Throws<InvalidOperationException>(() => o.TakeArgument(3), "only once");
                                    byte[] small = o.TakeArgument(4);
                                    Check.Equal("EX", Encoding.ASCII.GetString(small), "a small argument is copied");
                                    Check.False(MemoryMarshal.TryGetArray(o.GetMemory(4), out ArraySegment<byte> pooled) && ReferenceEquals(pooled.Array, small), "a copy, not the pooled buffer");
                                    o.Dispose();
                                }
                                else
                                {
                                    // The host took the array first: Detach copies it instead.
                                    byte[] hostArray = view.TakeArgument(1);
                                    OwnedRespRequest o = view.Detach();
                                    Check.True(MemoryMarshal.TryGetArray(o.GetMemory(1), out ArraySegment<byte> copied), "array-backed");
                                    Check.False(ReferenceEquals(hostArray, copied.Array), "copied, since the host owns the original");
                                    Check.True(o[1].SequenceEqual(second), "same bytes");
                                    o.Dispose();
                                    done.TrySetResult(true);
                                }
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
                            NetworkStream stream = tcp.GetStream();
                            byte[] head = Encoding.ASCII.GetBytes("*5\r\n$3\r\nSET\r\n$0\r\n\r\n$3\r\nkey\r\n$1048576\r\n");
                            await stream.WriteAsync(head, 0, head.Length, ct);
                            await stream.WriteAsync(big, 0, big.Length, ct);
                            byte[] tail = Encoding.ASCII.GetBytes("\r\n$2\r\nEX\r\n*2\r\n$4\r\nECHO\r\n$20000\r\n");
                            await stream.WriteAsync(tail, 0, tail.Length, ct);
                            await stream.WriteAsync(second, 0, second.Length, ct);
                            await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"), 0, 2, ct);
                            Check.True(await Task.WhenAny(done.Task, Task.Delay(_Timeout)) == done.Task, "dispatched");
                            await done.Task;
                        }
                    }
                }),

                Cases.Async(SuiteId, "dispose", "Use after Dispose throws InvalidOperationException; TryDetach honours its limit; a stale view cannot be detached", async ct =>
                {
                    OwnedRespRequest kept = null;
                    RespRequest stale = null;
                    List<Exception> failures = new List<Exception>();
                    TaskCompletionSource<bool> batch = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port))
                    {
                        listener.RequestReceived += (s, e) =>
                        {
                            try
                            {
                                RespRequest view = e.Request;
                                Check.Throws<ArgumentOutOfRangeException>(() => view.TryDetach(-1, out OwnedRespRequest x), "negative limit");
                                Check.False(view.TryDetach((int)view.Size - 1, out OwnedRespRequest refused), "one byte over the limit");
                                Check.Null(refused, "nothing detached");
                                Check.True(view.TryDetach((int)view.Size, out kept), "at the limit");
                                stale = view;
                            }
                            catch (Exception ex)
                            {
                                lock (failures) failures.Add(ex);
                            }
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
                        }

                        lock (failures) Check.Equal(0, failures.Count, failures.Count > 0 ? failures[0].ToString() : "no failures");
                        Check.Throws<InvalidOperationException>(() => stale.Detach(), "a stale view cannot be detached");

                        Check.True(kept.IsValid, "valid after the batch");
                        Check.Equal(2, kept.Count);
                        Check.Equal("GET", Encoding.ASCII.GetString(kept[0]));
                        Check.Equal("*2\r\n$3\r\nGET\r\n$1\r\nk\r\n", Encoding.ASCII.GetString(kept.Wire.Span), "Wire");
                        Check.Throws<ArgumentOutOfRangeException>(() => { int n = kept[2].Length; }, "index out of range");

                        kept.Dispose();
                        Check.False(kept.IsValid, "not valid after Dispose");
                        Check.Throws<InvalidOperationException>(() => { int n = kept.Count; }, "Count");
                        Check.Throws<InvalidOperationException>(() => { int n = kept[0].Length; }, "indexer");
                        Check.Throws<InvalidOperationException>(() => kept.GetMemory(0), "GetMemory");
                        Check.Throws<InvalidOperationException>(() => { ReadOnlyMemory<byte> w = kept.Wire; }, "Wire");
                        Check.Throws<InvalidOperationException>(() => { long n = kept.Size; }, "Size");
                        Check.Throws<InvalidOperationException>(() => { bool b = kept.IsInline; }, "IsInline");
                        Check.Throws<InvalidOperationException>(() => kept.ToArray(0), "ToArray");
                        Check.Throws<InvalidOperationException>(() => kept.TakeArgument(0), "TakeArgument");
                        kept.Dispose();
                    }
                }),

                Cases.Async(SuiteId, "allocation", "A host that detaches and later disposes every request allocates no per-command arrays after warm-up (Release)", async ct =>
                {
                    double perCommand = await DetachBudgetAsync(ct);
                    Console.WriteLine("    Detach and Dispose: " + perCommand.ToString("F1") + " bytes allocated per command (3 x 1000-byte arguments)");
                    if (Release) Check.True(perCommand < 128, "bytes per command " + perCommand + ": more than the owned request object");
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP detached requests", cases);
        }

        #endregion


        #region Private-Methods

        private static List<string> Requests(char fill)
        {
            string small = new string(fill, 5);
            string medium = new string(fill, 3000);
            List<string> requests = new List<string>
            {
                "*3\r\n$3\r\nSET\r\n$5\r\n" + small + "\r\n$3000\r\n" + medium + "\r\n",
                "ECHO \"" + small + " \\x41\" '" + small + "' plain" + fill + "\r\n",
                "*2\r\n$3\r\nGET\r\n$5\r\n" + small + "\r\n",
                "PING " + small + "\n",
                "*4\r\n$4\r\nHSET\r\n$1\r\n" + fill + "\r\n$0\r\n\r\n$2\r\n" + fill + fill + "\r\n",
            };

            for (int i = 0; i < 40; i++)
            {
                string value = new string(fill, i * 37 % 500);
                requests.Add("*3\r\n$3\r\nSET\r\n$" + (i < 10 ? 1 : 2) + "\r\n" + i + "\r\n$" + value.Length + "\r\n" + value + "\r\n");
            }

            return requests;
        }

        private static async Task SendAndWaitAsync(NetworkStream stream, List<string> requests, List<OwnedRespRequest> owned, CancellationToken ct)
        {
            int before;
            lock (owned) before = owned.Count;
            byte[] bytes = Encoding.Latin1.GetBytes(String.Concat(requests));
            await stream.WriteAsync(bytes, 0, bytes.Length, ct);

            DateTime deadline = DateTime.UtcNow + _Timeout;
            while (DateTime.UtcNow < deadline)
            {
                lock (owned) { if (owned.Count >= before + requests.Count) break; }
                await Task.Delay(10);
            }

            // Let the batch end so its views are invalidated before the next write.
            await Task.Delay(100);
        }

        private static void AssertMatches(string request, OwnedRespRequest owned, string label)
        {
            byte[] bytes = Encoding.Latin1.GetBytes(request);
            RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
            RespParseStatusEnum status = reader.TryRead(bytes, out List<byte[]> expected, out int consumed, out RespProtocolErrorEnum error);
            Check.Equal(RespParseStatusEnum.Complete, status, label + ": reference parse");
            Check.True(owned.IsValid, label + ": valid");
            Check.Equal(expected.Count, owned.Count, label + ": count");
            for (int i = 0; i < expected.Count; i++)
            {
                Check.True(expected[i].AsSpan().SequenceEqual(owned[i]), label + ": argument " + i);
            }

            Check.True(bytes.AsSpan().SequenceEqual(owned.Wire.Span), label + ": Wire equals the original bytes");
            Check.Equal((long)bytes.Length, owned.Size, label + ": Size");
            Check.Equal(reader.IsInline, owned.IsInline, label + ": IsInline");
        }

        private static string ExpectedReplies(string payload)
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

        private static async Task<double> DetachBudgetAsync(CancellationToken ct)
        {
            const int PerBatch = 50;
            const int Rounds = 40;
            byte[] ok = Encoding.ASCII.GetBytes("+OK\r\n");
            OwnedRespRequest[] queue = new OwnedRespRequest[PerBatch * 4];
            int queued = 0;
            long allocated = 0;
            bool measuring = false;
            long measuredCommands = 0;

            int port = PortAllocator.GetFreePort();
            using (RespListener listener = new RespListener(port, new RespListenerSettings { Framing = RespFramingEnum.Redis }))
            {
                listener.RequestReceived += (s, e) =>
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    OwnedRespRequest o = e.Request.Detach();
                    long after = GC.GetAllocatedBytesForCurrentThread();
                    if (measuring)
                    {
                        allocated += after - before;
                        measuredCommands++;
                    }

                    queue[queued++] = o;
                    e.Client.Stream.Write(ok, 0, ok.Length);
                };
                listener.RequestsParsed += (s, e) =>
                {
                    // The queue is drained at the end of the batch, as a worker would after the requests were handed off.
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < queued; i++)
                    {
                        queue[i].Dispose();
                        queue[i] = null;
                    }

                    long after = GC.GetAllocatedBytesForCurrentThread();
                    if (measuring) allocated += after - before;
                    queued = 0;
                };
                await listener.StartAsync();

                string value = new string('v', 1000);
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < PerBatch; i++)
                {
                    sb.Append("*4\r\n$4\r\nHSET\r\n$1000\r\n").Append(value).Append("\r\n$1000\r\n").Append(value).Append("\r\n$1000\r\n").Append(value).Append("\r\n");
                }

                byte[] batch = Encoding.ASCII.GetBytes(sb.ToString());
                byte[] reply = new byte[PerBatch * ok.Length];
                using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    socket.NoDelay = true;
                    socket.Connect(IPAddress.Loopback, port);
                    for (int round = 0; round < Rounds; round++)
                    {
                        // Warm-up for the first half: the pool fills and the code paths are compiled.
                        if (round == Rounds / 2)
                        {
                            Volatile.Write(ref measuring, true);
                        }

                        socket.Send(batch);
                        int got = 0;
                        while (got < reply.Length) got += socket.Receive(reply, got, reply.Length - got, SocketFlags.None);
                    }
                }

                // Every reply arrived, so every request of the measured rounds was detached.
                await Task.Delay(50);
                return measuredCommands == 0 ? Double.MaxValue : allocated / (double)measuredCommands;
            }
        }

        #endregion

    }
}
