namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Authentication;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// The client registry and the connect event (0.5.0): lock-free lookup, the client count, one disconnect per client
    /// under racing callers, and the local endpoint, client, and TLS details on ClientConnected and ClientDisconnected.
    /// </summary>
    public static class RespClientRegistrySuite
    {

        #region Private-Members

        private const string SuiteId = "RespClientRegistry";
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
                Cases.Async(SuiteId, "two-listeners-local-endpoint", "Two listeners: each connect and disconnect event reports its own local port, with no lookup", async ct =>
                {
                    int portA = PortAllocator.GetFreePort();
                    int portB = PortAllocator.GetFreePort();
                    using (RespListener a = new RespListener(portA))
                    using (RespListener b = new RespListener(portB))
                    {
                        ConcurrentQueue<ClientConnectedEventArgs> connected = new ConcurrentQueue<ClientConnectedEventArgs>();
                        ConcurrentQueue<ClientDisconnectedEventArgs> disconnected = new ConcurrentQueue<ClientDisconnectedEventArgs>();
                        foreach (RespListener listener in new RespListener[] { a, b })
                        {
                            listener.ClientConnected += (s, e) => connected.Enqueue(e);
                            listener.ClientDisconnected += (s, e) => disconnected.Enqueue(e);
                            await listener.StartAsync();
                        }

                        using (TcpClient ca = new TcpClient())
                        using (TcpClient cb = new TcpClient())
                        {
                            await ca.ConnectAsync(IPAddress.Loopback, portA, ct);
                            await cb.ConnectAsync(IPAddress.Loopback, portB, ct);
                            Check.True(await WaitUntil(() => connected.Count == 2), "two connect events");

                            ClientConnectedEventArgs ea = connected.Single(e => e.RemoteEndPoint.Port == ((IPEndPoint)ca.Client.LocalEndPoint).Port);
                            ClientConnectedEventArgs eb = connected.Single(e => e.RemoteEndPoint.Port == ((IPEndPoint)cb.Client.LocalEndPoint).Port);
                            Check.NotNull(ea.LocalEndPoint, "LocalEndPoint A");
                            Check.Equal(portA, ea.LocalEndPoint.Port, "listener A port");
                            Check.Equal(portB, eb.LocalEndPoint.Port, "listener B port");
                            Check.False(ea.IsTls, "plain connection");
                            Check.Equal(SslProtocols.None, ea.TlsProtocol, "no TLS protocol");
                            Check.Null(ea.ClientCertificate, "no client certificate");
                            Check.NotNull(ea.Client, "Client");
                            Check.True(ReferenceEquals(ea.Client, a.RetrieveClientByGuid(ea.GUID)), "Client is the registry's object");
                            Check.Equal(ea.GUID, ea.Client.GUID, "Client GUID");
                        }

                        Check.True(await WaitUntil(() => disconnected.Count == 2), "two disconnect events");
                        Check.Equal(1, disconnected.Count(e => e.LocalEndPoint != null && e.LocalEndPoint.Port == portA), "disconnect on A");
                        Check.Equal(1, disconnected.Count(e => e.LocalEndPoint != null && e.LocalEndPoint.Port == portB), "disconnect on B");
                    }
                }),

                Cases.Async(SuiteId, "metadata-at-connect", "State attached to Client.Metadata in ClientConnected is visible on later lookups", async ct =>
                {
                    using (ListenerHarness harness = new ListenerHarness())
                    {
                        harness.Listener.ClientConnected += (s, e) => e.Client.Metadata["tenant"] = "t-" + e.LocalEndPoint.Port;
                        await harness.Listener.StartAsync();
                        using (RespRawClient client = await harness.ConnectClientAsync())
                        {
                            Check.True(await harness.WaitForConnectedCountAsync(1, _Timeout));
                            ClientInfo info = harness.Listener.RetrieveClients().Single();
                            Check.True(await WaitUntil(() => info.Metadata.ContainsKey("tenant")), "metadata set by the connect handler");
                            Check.Equal("t-" + harness.Port, (string)info.Metadata["tenant"], "metadata set at connect");
                        }
                    }
                }),

                Cases.Async(SuiteId, "tls-connect-event", "A TLS connect event reports IsTls, the negotiated protocol, and the client certificate", async ct =>
                {
                    RespListenerSettings settings = new RespListenerSettings();
                    settings.Tls.Enabled = true;
                    settings.Tls.Certificate = TestCertificates.Server;
                    settings.Tls.ClientCertificateRequired = true;
                    settings.Tls.ClientCertificateValidation = (s, cert, chain, errors) => cert != null && cert.Subject == TestCertificates.Client.Subject;
                    int port = PortAllocator.GetFreePort();
                    using (RespListener listener = new RespListener(port, settings))
                    {
                        ConcurrentQueue<ClientConnectedEventArgs> connected = new ConcurrentQueue<ClientConnectedEventArgs>();
                        listener.ClientConnected += (s, e) => connected.Enqueue(e);
                        await listener.StartAsync();
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, port, ct);
                            using (SslStream ssl = new SslStream(tcp.GetStream(), false))
                            {
                                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                                {
                                    TargetHost = "localhost",
                                    ClientCertificates = new X509CertificateCollection { TestCertificates.Client },
                                    RemoteCertificateValidationCallback = (s, cert, chain, errors) => true
                                }, ct);
                                Check.True(await WaitUntil(() => connected.Count == 1), "connect event");
                                ClientConnectedEventArgs e1 = connected.Single();
                                Check.True(e1.IsTls, "IsTls");
                                Check.NotEqual(SslProtocols.None, e1.TlsProtocol, "TlsProtocol");
                                Check.Equal(ssl.SslProtocol, e1.TlsProtocol, "same protocol as the client negotiated");
                                Check.NotNull(e1.ClientCertificate, "ClientCertificate");
                                Check.Equal(TestCertificates.Client.Subject, e1.ClientCertificate.Subject, "certificate subject");
                                Check.Equal(port, e1.LocalEndPoint.Port, "local port");
                            }
                        }
                    }
                }),

                Cases.Async(SuiteId, "try-retrieve-and-count", "TryRetrieveClient and ConnectedClientsCount follow connects and disconnects", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        Check.False(harness.Listener.TryRetrieveClient(Guid.NewGuid(), out ClientInfo missing), "unknown GUID");
                        Check.Null(missing, "null on a miss");
                        List<RespRawClient> clients = new List<RespRawClient>();
                        try
                        {
                            for (int i = 0; i < 20; i++) clients.Add(await harness.ConnectClientAsync());
                            Check.True(await harness.WaitForConnectedCountAsync(20, _Timeout), "20 connected");
                            Check.Equal(20, harness.Listener.ConnectedClientsCount, "count");
                            foreach (ClientInfo info in harness.Listener.RetrieveClients())
                            {
                                Check.True(harness.Listener.TryRetrieveClient(info.GUID, out ClientInfo found), "found");
                                Check.True(ReferenceEquals(info, found), "same object");
                            }
                        }
                        finally
                        {
                            foreach (RespRawClient c in clients) c.Dispose();
                        }

                        Check.True(await WaitUntil(() => harness.Listener.ConnectedClientsCount == 0), "count back to 0, saw " + harness.Listener.ConnectedClientsCount);
                        Check.Equal(0, harness.Listener.RetrieveClients().Length, "no clients");
                    }
                }),

                Cases.Async(SuiteId, "disconnect-race-once", "Two threads disconnecting the same clients: one call wins per client and each raises one event", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        const int count = 40;
                        List<RespRawClient> clients = new List<RespRawClient>();
                        try
                        {
                            for (int i = 0; i < count; i++) clients.Add(await harness.ConnectClientAsync());
                            Check.True(await harness.WaitForConnectedCountAsync(count, _Timeout), "connected");
                            Guid[] guids = harness.Listener.RetrieveClients().Select(c => c.GUID).ToArray();
                            int wins = 0;
                            using (Barrier barrier = new Barrier(2))
                            {
                                Task[] racers = Enumerable.Range(0, 2).Select(t => Task.Run(() =>
                                {
                                    barrier.SignalAndWait();
                                    foreach (Guid guid in guids)
                                    {
                                        if (harness.Listener.DisconnectClientByGuid(guid, "race")) Interlocked.Increment(ref wins);
                                    }
                                })).ToArray();
                                await Task.WhenAll(racers);
                            }

                            Check.Equal(count, wins, "exactly one winning call per client");
                            Check.True(await harness.WaitForDisconnectedEventsAsync(count, _Timeout), "events");
                            await Task.Delay(200);
                            Check.Equal(count, harness.DisconnectedEvents, "one ClientDisconnected per client");
                            Check.Equal(0, harness.Listener.ConnectedClientsCount, "count");
                        }
                        finally
                        {
                            foreach (RespRawClient c in clients) c.Dispose();
                        }
                    }
                }),

                Cases.Async(SuiteId, "lookup-contention", "64 threads looking clients up while connections open and close: no errors; throughput reported", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        List<RespRawClient> stable = new List<RespRawClient>();
                        try
                        {
                            for (int i = 0; i < 16; i++) stable.Add(await harness.ConnectClientAsync());
                            Check.True(await harness.WaitForConnectedCountAsync(16, _Timeout), "connected");
                            Guid[] guids = harness.Listener.RetrieveClients().Select(c => c.GUID).ToArray();

                            using (CancellationTokenSource stop = new CancellationTokenSource())
                            {
                                Task churn = Task.Run(async () =>
                                {
                                    while (!stop.IsCancellationRequested)
                                    {
                                        using (RespRawClient c = await harness.ConnectClientAsync())
                                        {
                                            await Task.Delay(1);
                                        }
                                    }
                                });

                                long lookups = 0;
                                long misses = 0;
                                Stopwatch sw = Stopwatch.StartNew();
                                Thread[] threads = Enumerable.Range(0, 64).Select(t => new Thread(() =>
                                {
                                    long local = 0;
                                    long localMisses = 0;
                                    while (sw.ElapsedMilliseconds < 1000)
                                    {
                                        for (int i = 0; i < 256; i++)
                                        {
                                            if (harness.Listener.RetrieveClientByGuid(guids[(i + t) % guids.Length]) == null) localMisses++;
                                        }

                                        local += 256;
                                    }

                                    Interlocked.Add(ref lookups, local);
                                    Interlocked.Add(ref misses, localMisses);
                                })).ToArray();
                                foreach (Thread th in threads) th.Start();
                                foreach (Thread th in threads) th.Join();
                                sw.Stop();
                                stop.Cancel();
                                await churn;

                                Console.WriteLine("    " + (lookups / sw.Elapsed.TotalSeconds).ToString("N0") + " lookups/s across 64 threads with connection churn");
                                Check.Equal(0L, misses, "stable clients always found");
                                Check.True(lookups > 0, "lookups ran");
                            }
                        }
                        finally
                        {
                            foreach (RespRawClient c in stable) c.Dispose();
                        }
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "Client registry and connect event", cases);
        }

        #endregion


        #region Private-Methods

        private static async Task<bool> WaitUntil(Func<bool> condition)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed < _Timeout)
            {
                if (condition()) return true;
                await Task.Delay(20);
            }

            return condition();
        }

        #endregion

    }
}
