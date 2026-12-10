namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.NetworkInformation;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Connection handling and the connection API (items 6 and 8): socket options, the bind address, the backlog, the
    /// receive buffer shrinking, one ClientDisconnected per connection, Stop, DisconnectClients, DisconnectClientAsync,
    /// Closed, Metadata, and LocalEndPoint.
    /// </summary>
    public static class RespConnectionApiSuite
    {

        #region Private-Members

        private const string SuiteId = "RespConnectionApi";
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
                Cases.Async(SuiteId, "no-delay", "Accepted connections have TCP_NODELAY set (NoDelay = true by default)", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        Check.True(await harness.WaitForConnectedCountAsync(1, _Timeout));
                        ClientInfo info = harness.Listener.RetrieveClients().Single();
                        Check.True(info.TcpClient.NoDelay, "NoDelay");
                    }
                }),

                Cases.Async(SuiteId, "bind-address", "A listener bound to 127.0.0.1 refuses connections to another local address", async ct =>
                {
                    IPAddress other = NetworkInterface.GetAllNetworkInterfaces()
                        .Where(n => n.OperationalStatus == OperationalStatus.Up)
                        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                        .Select(a => a.Address)
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
                    if (other == null)
                    {
                        Console.WriteLine("    no non-loopback IPv4 address: skipped");
                        return;
                    }

                    using (ListenerHarness harness = await ListenerHarness.StartAsync(new RespListenerSettings { ListenAddress = IPAddress.Loopback }))
                    {
                        using (TcpClient ok = new TcpClient())
                        {
                            await ok.ConnectAsync(IPAddress.Loopback, harness.Port, ct);
                            Check.True(ok.Connected, "loopback accepted");
                        }

                        using (TcpClient refused = new TcpClient())
                        {
                            bool connected = false;
                            try
                            {
                                Task connect = refused.ConnectAsync(other, harness.Port);
                                connected = await Task.WhenAny(connect, Task.Delay(2000, ct)) == connect && !connect.IsFaulted && refused.Connected;
                            }
                            catch (SocketException)
                            {
                            }

                            Check.False(connected, "connection to " + other + " must be refused");
                        }
                    }
                }),

                Cases.Async(SuiteId, "backlog-512", "512 simultaneous connects all succeed", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        List<TcpClient> clients = Enumerable.Range(0, 512).Select(i => new TcpClient()).ToList();
                        try
                        {
                            await Task.WhenAll(clients.Select(c => c.ConnectAsync(IPAddress.Loopback, harness.Port)));
                            Check.True(await harness.WaitForConnectedCountAsync(512, TimeSpan.FromSeconds(20)), "512 ClientConnected, saw " + harness.ConnectedEvents);
                        }
                        finally
                        {
                            foreach (TcpClient c in clients) c.Dispose();
                        }
                    }
                }),

                Cases.Async(SuiteId, "buffer-shrinks", "After a 1.4 MB request and idle, the receive buffer is back to 16 KiB", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        StringBuilder sb = new StringBuilder("*100000\r\n");
                        for (int i = 0; i < 100000; i++) sb.Append("$9\r\n").Append(i.ToString("D9")).Append("\r\n");
                        await client.SendAsync(sb.ToString());
                        Check.NotNull(await harness.WaitForAsync(e => e.DataType == RespDataType.Array, _Timeout), "dispatched");
                        await Task.Delay(100);
                        ClientInfo info = harness.Listener.RetrieveClients().Single();
                        Check.Equal(16384, info.ReceiveBufferBytes, "receive buffer");
                    }
                }),

                Cases.Async(SuiteId, "disconnect-by-guid-once", "DisconnectClientByGuid raises ClientDisconnected exactly once and completes Closed", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        Check.True(await harness.WaitForConnectedCountAsync(1, _Timeout));
                        ClientInfo info = harness.Listener.RetrieveClients().Single();
                        Check.True(harness.Listener.DisconnectClientByGuid(info.GUID, "kicked"), "found");
                        Check.True(await Completes(info.Closed), "Closed completes");
                        await Task.Delay(200);
                        Check.Equal(1, harness.DisconnectedEvents, "exactly one ClientDisconnected");
                        Check.False(harness.Listener.DisconnectClientByGuid(info.GUID), "gone");
                    }
                }),

                Cases.Async(SuiteId, "closed-task", "Closed completes for client, server, and shutdown closes", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        RespRawClient a = await harness.ConnectClientAsync();
                        RespRawClient b = await harness.ConnectClientAsync();
                        RespRawClient c = await harness.ConnectClientAsync();
                        Check.True(await harness.WaitForConnectedCountAsync(3, _Timeout));
                        ClientInfo[] infos = harness.Listener.RetrieveClients();
                        int localA = ((IPEndPoint)GetLocal(a)).Port;
                        ClientInfo ia = infos.Single(i => i.RemoteEndPoint.Port == localA);
                        ClientInfo[] rest = infos.Where(i => i != ia).ToArray();

                        a.HardClose();
                        Check.True(await Completes(ia.Closed), "client close");
                        harness.Listener.DisconnectClientByGuid(rest[0].GUID);
                        Check.True(await Completes(rest[0].Closed), "server close");
                        harness.Listener.Stop();
                        Check.True(await Completes(rest[1].Closed), "shutdown close");
                        Check.Equal(3, harness.DisconnectedEvents, "three disconnects");
                        b.Dispose();
                        c.Dispose();
                    }
                }),

                Cases.Async(SuiteId, "stop-events-outside-lock", "Stop with 10 connections raises 10 events, none under the client lock", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        List<RespRawClient> clients = new List<RespRawClient>();
                        for (int i = 0; i < 10; i++) clients.Add(await harness.ConnectClientAsync());
                        Check.True(await harness.WaitForConnectedCountAsync(10, _Timeout));
                        int completed = 0;
                        harness.Listener.ClientDisconnected += (s, e) =>
                        {
                            Task other = Task.Run(() => harness.Listener.RetrieveClients());
                            if (other.Wait(2000)) Interlocked.Increment(ref completed);
                        };

                        Stopwatch sw = Stopwatch.StartNew();
                        harness.Listener.Stop();
                        Check.True(await harness.WaitForDisconnectedEventsAsync(10, _Timeout), "10 disconnects");
                        await Task.Delay(100);
                        Check.Equal(10, harness.DisconnectedEvents, "exactly 10");
                        Check.Equal(10, Volatile.Read(ref completed), "RetrieveClients from another thread completed in every handler");
                        Check.True(sw.ElapsedMilliseconds < 5000, "no deadlock");
                        foreach (RespRawClient c in clients) c.Dispose();
                    }
                }),

                Cases.Async(SuiteId, "disconnect-clients-predicate", "DisconnectClients closes only matching connections and returns the count", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        int n = 0;
                        harness.Listener.ClientConnected += (s, e) =>
                        {
                            ClientInfo info = harness.Listener.RetrieveClientByGuid(e.GUID);
                            info.Metadata["tenant"] = Interlocked.Increment(ref n) <= 3 ? "a" : "b";
                        };

                        List<RespRawClient> clients = new List<RespRawClient>();
                        for (int i = 0; i < 5; i++)
                        {
                            clients.Add(await harness.ConnectClientAsync());
                            Check.True(await harness.WaitForConnectedCountAsync(i + 1, _Timeout));
                        }

                        await Task.Delay(50);
                        int closed = harness.Listener.DisconnectClients(c => c.Metadata.TryGetValue("tenant", out object t) && Equals(t, "a"), "revoked");
                        Check.Equal(3, closed, "count");
                        Check.True(await harness.WaitForDisconnectedEventsAsync(3, _Timeout), "three disconnects");
                        Check.Equal(2, harness.Listener.RetrieveClients().Length, "tenant b remains");
                        Check.True(harness.Listener.RetrieveClients().All(c => Equals(c.Metadata["tenant"], "b")), "only b");
                        foreach (RespRawClient c in clients) c.Dispose();
                    }
                }),

                Cases.Async(SuiteId, "revoke-1000", "Revoking 1,000 tagged connections completes in under one second (Release)", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        harness.Listener.ClientConnected += (s, e) =>
                        {
                            ClientInfo info = harness.Listener.RetrieveClientByGuid(e.GUID);
                            if (info != null) info.Metadata["tenant"] = "x";
                        };
                        List<TcpClient> clients = new List<TcpClient>();
                        try
                        {
                            for (int batch = 0; batch < 4; batch++)
                            {
                                List<TcpClient> some = Enumerable.Range(0, 250).Select(i => new TcpClient()).ToList();
                                await Task.WhenAll(some.Select(c => c.ConnectAsync(IPAddress.Loopback, harness.Port)));
                                clients.AddRange(some);
                            }

                            Check.True(await harness.WaitForConnectedCountAsync(1000, TimeSpan.FromSeconds(30)), "1000 connected");
                            await Task.Delay(100);
                            Stopwatch sw = Stopwatch.StartNew();
                            int closed = harness.Listener.DisconnectClients(c => c.Metadata.ContainsKey("tenant"), "revoked");
                            Check.True(await harness.WaitForDisconnectedEventsAsync(1000, TimeSpan.FromSeconds(30)), "1000 disconnects");
                            sw.Stop();
                            Console.WriteLine("    revoke-1000: " + sw.ElapsedMilliseconds + " ms");
                            Check.Equal(1000, closed, "count");
                            if (Release) Check.True(sw.ElapsedMilliseconds < 1000, "took " + sw.ElapsedMilliseconds + " ms");
                        }
                        finally
                        {
                            foreach (TcpClient c in clients) c.Dispose();
                        }
                    }
                }),

                Cases.Async(SuiteId, "disconnect-client-async", "DisconnectClientAsync delivers the final reply exactly, then closes", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync(IPAddress.Loopback, harness.Port, ct);
                        Check.True(await harness.WaitForConnectedCountAsync(1, _Timeout));
                        ClientInfo info = harness.Listener.RetrieveClients().Single();
                        bool found = await harness.Listener.DisconnectClientAsync(info.GUID, Encoding.ASCII.GetBytes("-ERR revoked\r\n"), TimeSpan.FromSeconds(2), "revoked", ct);
                        Check.True(found, "found");
                        MemoryStream got = new MemoryStream();
                        NetworkStream stream = tcp.GetStream();
                        byte[] buffer = new byte[1024];
                        using (CancellationTokenSource cts = new CancellationTokenSource(_Timeout))
                        {
                            while (true)
                            {
                                int n = await stream.ReadAsync(buffer, 0, buffer.Length, cts.Token);
                                if (n <= 0) break;
                                got.Write(buffer, 0, n);
                            }
                        }

                        Check.Equal("-ERR revoked\r\n", Encoding.ASCII.GetString(got.ToArray()), "exact bytes then close");
                        Check.True(await harness.WaitForDisconnectedEventsAsync(1, _Timeout), "disconnected");
                    }
                }),

                Cases.Async(SuiteId, "local-endpoint", "LocalEndPoint is the accepted socket's address, or the PROXY header's destination", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        Check.True(await harness.WaitForConnectedCountAsync(1, _Timeout));
                        ClientInfo info = harness.Listener.RetrieveClients().Single();
                        Check.NotNull(info.LocalEndPoint, "LocalEndPoint");
                        Check.Equal(harness.Port, info.LocalEndPoint.Port, "port");
                    }

                    ListenerHarness proxied = new ListenerHarness();
                    proxied.Listener.ProxyProtocol = new ProxyProtocolSettings { Enabled = true, TrustedProxies = new List<string> { "127.0.0.1" } };
                    await proxied.Listener.StartAsync();
                    using (proxied)
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync(IPAddress.Loopback, proxied.Port, ct);
                        IPEndPoint source = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 51000);
                        IPEndPoint destination = new IPEndPoint(IPAddress.Parse("198.51.100.9"), 6380);
                        byte[] header = ProxyProtocolSuite.Header(1, source, destination);
                        await tcp.GetStream().WriteAsync(header, 0, header.Length, ct);
                        Check.True(await proxied.WaitForConnectedCountAsync(1, _Timeout));
                        ClientInfo info = proxied.Listener.RetrieveClients().Single();
                        Check.Equal(destination, info.LocalEndPoint, "PROXY destination");
                        Check.Equal(source, info.RemoteEndPoint, "PROXY source");
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP connection API", cases);
        }

        #endregion


        #region Private-Methods

        private static async Task<bool> Completes(Task task)
        {
            return await Task.WhenAny(task, Task.Delay(_Timeout)) == task;
        }

        private static EndPoint GetLocal(RespRawClient client)
        {
            System.Reflection.FieldInfo field = typeof(RespRawClient).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .First(f => f.FieldType == typeof(TcpClient));
            TcpClient tcp = (TcpClient)field.GetValue(client);
            return tcp.Client.LocalEndPoint;
        }

        #endregion

    }
}
