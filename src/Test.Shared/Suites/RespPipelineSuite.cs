namespace Test.Shared.Suites
{
    using System;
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
    /// Pipelines, batches, and performance: RequestsParsed per read, a 10,000-deep pipeline answered in order through
    /// <see cref="RespReplyBuffer"/>, and RRS-PERF-01 to 05 (time limits apply in Release builds only).
    /// </summary>
    public static class RespPipelineSuite
    {

        #region Private-Members

        private const string SuiteId = "RespPipeline";
        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(30);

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
                Cases.Async(SuiteId, "deep-pipeline", "10,000 pipelined commands in one write are answered in order, one flush per batch", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync())
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync("127.0.0.1", host.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        StringBuilder request = new StringBuilder();
                        StringBuilder expected = new StringBuilder();
                        for (int i = 0; i < 10000; i++)
                        {
                            string v = "v" + i;
                            request.Append("*2\r\n$4\r\nECHO\r\n$").Append(v.Length).Append("\r\n").Append(v).Append("\r\n");
                            expected.Append('$').Append(v.Length).Append("\r\n").Append(v).Append("\r\n");
                        }

                        byte[] bytes = Encoding.ASCII.GetBytes(request.ToString());
                        await stream.WriteAsync(bytes, 0, bytes.Length, ct);
                        byte[] got = await ReadExactlyAsync(stream, expected.Length, ct);
                        Check.Equal(expected.ToString(), Encoding.ASCII.GetString(got), "replies in order");
                        Check.True(host.Flushes < 10000, "flushes are per batch, not per request: " + host.Flushes);
                        Check.Equal(10000, host.Requests, "requests");
                    }
                }),

                Cases.Async(SuiteId, "requests-parsed-one-write", "16 requests in one write raise RequestsParsed once with Count 16", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync())
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync("127.0.0.1", host.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] bytes = Encoding.ASCII.GetBytes(String.Concat(Enumerable.Repeat("*1\r\n$4\r\nPING\r\n", 16)));
                        await stream.WriteAsync(bytes, 0, bytes.Length, ct);
                        await ReadExactlyAsync(stream, 16 * 7, ct);
                        Check.SequenceEqual(new int[] { 16 }, host.BatchCounts, "one batch of 16");
                    }
                }),

                Cases.Async(SuiteId, "requests-parsed-many-writes", "16 writes 50 ms apart raise RequestsParsed 16 times", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync())
                    using (TcpClient tcp = new TcpClient())
                    {
                        tcp.NoDelay = true;
                        await tcp.ConnectAsync("127.0.0.1", host.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] bytes = Encoding.ASCII.GetBytes("PING\r\n");
                        for (int i = 0; i < 16; i++)
                        {
                            await stream.WriteAsync(bytes, 0, bytes.Length, ct);
                            await Task.Delay(50, ct);
                        }

                        await ReadExactlyAsync(stream, 16 * 7, ct);
                        Check.Equal(16, host.BatchCounts.Count, "16 batches");
                        Check.True(host.BatchCounts.All(c => c == 1), "one request each");
                    }
                }),

                Cases.Async(SuiteId, "requests-parsed-split", "A request split across two reads raises RequestsParsed once, after it completes", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync())
                    using (TcpClient tcp = new TcpClient())
                    {
                        tcp.NoDelay = true;
                        await tcp.ConnectAsync("127.0.0.1", host.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] first = Encoding.ASCII.GetBytes("*2\r\n$4\r\nECHO\r\n$5\r\nhel");
                        byte[] second = Encoding.ASCII.GetBytes("lo\r\n");
                        await stream.WriteAsync(first, 0, first.Length, ct);
                        await Task.Delay(100, ct);
                        Check.Equal(0, host.BatchCounts.Count, "no batch before the request completes");
                        await stream.WriteAsync(second, 0, second.Length, ct);
                        byte[] got = await ReadExactlyAsync(stream, 11, ct);
                        Check.Equal("$5\r\nhello\r\n", Encoding.ASCII.GetString(got));
                        Check.SequenceEqual(new int[] { 1 }, host.BatchCounts, "one batch");
                    }
                }),

                Cases.Async(SuiteId, "RRS-PERF-01", "RRS-PERF-01: 100,000 arguments in one write parse in under 500 ms (Release)", async ct =>
                {
                    double best = await BestOfThreeAsync(100000, 0, ct);
                    Console.WriteLine("    RRS-PERF-01: 100,000 arguments: best " + best.ToString("F1") + " ms");
                    if (Release) Check.True(best < 500, "took " + best + " ms");
                }),

                Cases.Async(SuiteId, "RRS-PERF-02", "RRS-PERF-02: Parse time is linear in the argument count (Release)", async ct =>
                {
                    double small = await BestOfThreeAsync(10000, 0, ct);
                    double large = await BestOfThreeAsync(100000, 0, ct);
                    double ratio = large / Math.Max(small, 0.5);
                    Console.WriteLine("    RRS-PERF-02: 10,000 " + small.ToString("F1") + " ms, 100,000 " + large.ToString("F1") + " ms, ratio " + ratio.ToString("F1"));
                    if (Release) Check.True(ratio <= 20, "ratio " + ratio);
                }),

                Cases.Async(SuiteId, "RRS-PERF-03", "RRS-PERF-03: 100,000 arguments in 1,000-byte writes parse in under 1 s (Release)", async ct =>
                {
                    double best = await BestOfThreeAsync(100000, 1000, ct);
                    Console.WriteLine("    RRS-PERF-03: 100,000 arguments in 1,000-byte writes: best " + best.ToString("F1") + " ms");
                    if (Release) Check.True(best < 1000, "took " + best + " ms");
                }),

                Cases.Async(SuiteId, "RRS-PERF-04", "RRS-PERF-04: One 64 MiB bulk argument allocates under 3 x 64 MiB", async ct =>
                {
                    const int size = 64 * 1024 * 1024;
                    RespListenerSettings settings = new RespListenerSettings { DecodeValues = false, RetainMessageBytes = false };
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port, settings))
                    {
                        TaskCompletionSource<int> done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                        listener.ArrayReceived += (s, e) => done.TrySetResult(e.Arguments[1].Length);
                        await listener.StartAsync();
                        byte[] payload = new byte[size];
                        new Random(1).NextBytes(payload);
                        byte[] header = Encoding.ASCII.GetBytes("*2\r\n$3\r\nSET\r\n$" + size + "\r\n");
                        byte[] crlf = Encoding.ASCII.GetBytes("\r\n");
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync("127.0.0.1", port, ct);
                            NetworkStream stream = tcp.GetStream();
                            GC.Collect();
                            long before = GC.GetTotalAllocatedBytes(true);
                            await stream.WriteAsync(header, 0, header.Length, ct);
                            await stream.WriteAsync(payload, 0, payload.Length, ct);
                            await stream.WriteAsync(crlf, 0, crlf.Length, ct);
                            Task finished = await Task.WhenAny(done.Task, Task.Delay(_Timeout, ct));
                            Check.True(finished == done.Task, "dispatched");
                            long allocated = GC.GetTotalAllocatedBytes(true) - before;
                            Console.WriteLine("    RRS-PERF-04: 64 MiB argument: " + (allocated / 1048576.0).ToString("F1") + " MiB allocated in the process");
                            Check.Equal(size, done.Task.Result, "argument length");
                            Check.True(allocated < 3L * size, "allocated " + allocated);
                        }
                    }
                }),

                Cases.Async(SuiteId, "RRS-PERF-05", "RRS-PERF-05: 100,000 inline PINGs in one write dispatch in under 500 ms (Release)", async ct =>
                {
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port))
                    {
                        int count = 0;
                        TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        listener.RequestReceived += (s, e) =>
                        {
                            if (Interlocked.Increment(ref count) == 100000) done.TrySetResult(true);
                        };
                        await listener.StartAsync();
                        byte[] bytes = Encoding.ASCII.GetBytes(String.Concat(Enumerable.Repeat("PING\r\n", 100000)));
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync("127.0.0.1", port, ct);
                            NetworkStream stream = tcp.GetStream();
                            Stopwatch sw = Stopwatch.StartNew();
                            await stream.WriteAsync(bytes, 0, bytes.Length, ct);
                            Task finished = await Task.WhenAny(done.Task, Task.Delay(_Timeout, ct));
                            sw.Stop();
                            Check.True(finished == done.Task, "all dispatched, saw " + count);
                            Console.WriteLine("    RRS-PERF-05: 100,000 inline PINGs: " + sw.Elapsed.TotalMilliseconds.ToString("F1") + " ms");
                            if (Release) Check.True(sw.ElapsedMilliseconds < 500, "took " + sw.ElapsedMilliseconds + " ms");
                        }
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP pipelines and performance", cases);
        }

        #endregion


        #region Private-Methods

        private static async Task<double> BestOfThreeAsync(int arguments, int chunk, CancellationToken ct)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('*').Append(arguments).Append("\r\n");
            for (int i = 0; i < arguments; i++)
            {
                string a = "arg" + i;
                sb.Append('$').Append(a.Length).Append("\r\n").Append(a).Append("\r\n");
            }

            byte[] bytes = Encoding.ASCII.GetBytes(sb.ToString());
            double best = Double.MaxValue;
            int port = PortAllocator.GetFreePort();
            using (RespListener listener = new RespListener(port))
            {
                TaskCompletionSource<int> done = null;
                listener.ArrayReceived += (s, e) => done.TrySetResult(e.Arguments.Count);
                await listener.StartAsync();
                for (int run = 0; run < 3; run++)
                {
                    done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (TcpClient tcp = new TcpClient())
                    {
                        tcp.NoDelay = true;
                        await tcp.ConnectAsync("127.0.0.1", port, ct);
                        NetworkStream stream = tcp.GetStream();
                        Stopwatch sw = Stopwatch.StartNew();
                        if (chunk <= 0)
                        {
                            await stream.WriteAsync(bytes, 0, bytes.Length, ct);
                        }
                        else
                        {
                            for (int at = 0; at < bytes.Length; at += chunk)
                            {
                                await stream.WriteAsync(bytes, at, Math.Min(chunk, bytes.Length - at), ct);
                            }
                        }

                        Task finished = await Task.WhenAny(done.Task, Task.Delay(_Timeout, ct));
                        sw.Stop();
                        Check.True(finished == done.Task, "dispatched");
                        Check.Equal(arguments, done.Task.Result, "argument count");
                        best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                    }
                }
            }

            return best;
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
