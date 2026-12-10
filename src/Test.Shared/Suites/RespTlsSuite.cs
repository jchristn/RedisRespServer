namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Authentication;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// TLS on the listener (item 10), with self-signed certificates generated in the test.
    /// </summary>
    public static class RespTlsSuite
    {

        #region Private-Members

        private const string SuiteId = "RespTls";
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
                Cases.Async(SuiteId, "ping", "PING over TLS gets PONG; ClientInfo reports IsTls", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync(TlsSettings()))
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync(IPAddress.Loopback, host.Port, ct);
                        using (SslStream ssl = await AuthenticateAsync(tcp.GetStream(), null))
                        {
                            await WriteAsync(ssl, "PING\r\n");
                            Check.Equal("+PONG\r\n", await ReadAsync(ssl, 7));
                            ClientInfo info = host.Listener.RetrieveClients().Single();
                            Check.True(info.IsTls, "IsTls");
                            Check.True(info.Stream is SslStream, "Stream is the SslStream");
                        }
                    }
                }),

                Cases.Async(SuiteId, "plaintext-client", "A plaintext client on a TLS listener gets no reply, is closed, and raises no ClientConnected", async ct =>
                {
                    RespListenerSettings settings = TlsSettings();
                    settings.Tls.HandshakeTimeoutMs = 500;
                    using (ListenerHarness harness = await ListenerHarness.StartAsync(settings))
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        await WireRunner.RunStepAsync("127.0.0.1:" + harness.Port, WireStep.Closed("PING\r\n", ""), "plaintext", ct);
                        Check.True(sw.ElapsedMilliseconds < 3000, "closed quickly");
                        Check.Equal(0, harness.ConnectedEvents, "no ClientConnected");
                    }
                }),

                Cases.Async(SuiteId, "silent-client", "A client that never sends a ClientHello is closed after HandshakeTimeoutMs", async ct =>
                {
                    RespListenerSettings settings = TlsSettings();
                    settings.Tls.HandshakeTimeoutMs = 500;
                    using (ListenerHarness harness = await ListenerHarness.StartAsync(settings))
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        await WireRunner.RunStepAsync("127.0.0.1:" + harness.Port, new WireStep { ExpectClose = true, Probe = false }, "silent", ct);
                        Check.True(sw.ElapsedMilliseconds >= 400 && sw.ElapsedMilliseconds < 3000, "closed after the timeout: " + sw.ElapsedMilliseconds + " ms");
                        Check.Equal(0, harness.ConnectedEvents, "no ClientConnected");
                    }
                }),

                Cases.Async(SuiteId, "proxy-then-tls", "A PROXY v2 header and the ClientHello in one write: RemoteEndPoint is the header's source", async ct =>
                {
                    BatchingHost host = new BatchingHost(TlsSettings());
                    host.Listener.ProxyProtocol = new ProxyProtocolSettings { Enabled = true, TrustedProxies = new List<string> { "127.0.0.1" } };
                    await host.Listener.StartAsync();
                    using (host)
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync(IPAddress.Loopback, host.Port, ct);
                        IPEndPoint source = new IPEndPoint(IPAddress.Parse("203.0.113.5"), 40000);
                        IPEndPoint destination = new IPEndPoint(IPAddress.Parse("198.51.100.1"), 6380);
                        Stream prefixed = new FirstWritePrefixStream(tcp.GetStream(), ProxyProtocolSuite.Header(1, source, destination));
                        using (SslStream ssl = await AuthenticateAsync(prefixed, null))
                        {
                            await WriteAsync(ssl, "PING\r\n");
                            Check.Equal("+PONG\r\n", await ReadAsync(ssl, 7));
                            ClientInfo info = host.Listener.RetrieveClients().Single();
                            Check.Equal(source, info.RemoteEndPoint, "source");
                            Check.Equal(destination, info.LocalEndPoint, "destination");
                        }
                    }
                }),

                Cases.Async(SuiteId, "client-certificate", "ClientCertificateRequired accepts a client with a certificate and refuses one without", async ct =>
                {
                    RespListenerSettings settings = TlsSettings();
                    settings.Tls.ClientCertificateRequired = true;
                    settings.Tls.ClientCertificateValidation = (s, cert, chain, errors) => cert != null && cert.Subject == TestCertificates.Client.Subject;
                    settings.Tls.HandshakeTimeoutMs = 2000;
                    using (BatchingHost host = await BatchingHost.StartAsync(settings))
                    {
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, host.Port, ct);
                            using (SslStream ssl = await AuthenticateAsync(tcp.GetStream(), TestCertificates.Client))
                            {
                                await WriteAsync(ssl, "PING\r\n");
                                Check.Equal("+PONG\r\n", await ReadAsync(ssl, 7));
                                ClientInfo info = host.Listener.RetrieveClients().Single();
                                Check.NotNull(info.RemoteCertificate, "RemoteCertificate");
                                Check.Equal(TestCertificates.Client.Subject, info.RemoteCertificate.Subject);
                            }
                        }

                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, host.Port, ct);
                            bool refused = false;
                            try
                            {
                                using (SslStream ssl = await AuthenticateAsync(tcp.GetStream(), null))
                                {
                                    // TLS 1.3 reports the refusal on the first read.
                                    await WriteAsync(ssl, "PING\r\n");
                                    string reply = await ReadAsync(ssl, 7);
                                    refused = reply.Length == 0;
                                }
                            }
                            catch (Exception ex) when (ex is AuthenticationException || ex is IOException)
                            {
                                refused = true;
                            }

                            Check.True(refused, "a client without a certificate is refused");
                        }
                    }
                }),

                Cases.Async(SuiteId, "start-validation", "StartAsync throws for a missing certificate or one without a private key", async ct =>
                {
                    RespListenerSettings missing = new RespListenerSettings();
                    missing.Tls.Enabled = true;
                    using (RespListener listener = new RespListener(PortAllocator.GetFreePort(), missing))
                    {
                        await Check.ThrowsAsync<InvalidOperationException>(() => listener.StartAsync(), "missing certificate");
                    }

                    RespListenerSettings publicOnly = new RespListenerSettings();
                    publicOnly.Tls.Enabled = true;
                    publicOnly.Tls.Certificate = TestCertificates.ServerPublicOnly;
                    using (RespListener listener = new RespListener(PortAllocator.GetFreePort(), publicOnly))
                    {
                        await Check.ThrowsAsync<InvalidOperationException>(() => listener.StartAsync(), "no private key");
                    }
                }),

                Cases.Async(SuiteId, "large-value", "A 4 MiB value over TLS arrives intact", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync(TlsSettings()))
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync(IPAddress.Loopback, host.Port, ct);
                        using (SslStream ssl = await AuthenticateAsync(tcp.GetStream(), null))
                        {
                            byte[] value = new byte[4 * 1024 * 1024];
                            new Random(9).NextBytes(value);
                            byte[] header = Encoding.ASCII.GetBytes("*2\r\n$4\r\nECHO\r\n$" + value.Length + "\r\n");
                            await ssl.WriteAsync(header, 0, header.Length, ct);
                            await ssl.WriteAsync(value, 0, value.Length, ct);
                            await WriteAsync(ssl, "\r\n");
                            string replyHeader = "$" + value.Length + "\r\n";
                            byte[] reply = await ReadBytesAsync(ssl, replyHeader.Length + value.Length + 2);
                            Check.Equal(replyHeader, Encoding.ASCII.GetString(reply, 0, replyHeader.Length));
                            Check.True(reply.AsSpan(replyHeader.Length, value.Length).SequenceEqual(value), "value intact");
                        }
                    }
                }),

                Cases.Async(SuiteId, "stackexchange-redis", "StackExchange.Redis with ssl=true runs SET and GET", async ct =>
                {
                    using (BatchingHost host = await BatchingHost.StartAsync(TlsSettings()))
                    {
                        StackExchange.Redis.ConfigurationOptions options = new StackExchange.Redis.ConfigurationOptions
                        {
                            Ssl = true,
                            SslHost = "127.0.0.1",
                            AbortOnConnectFail = true,
                            ConnectTimeout = 5000,
                            SyncTimeout = 5000,
                            // The test host has no pub/sub; without this the client waits out its connect timeout
                            // for the subscription connection.
                            CommandMap = StackExchange.Redis.CommandMap.Create(new HashSet<string> { "SUBSCRIBE", "PSUBSCRIBE", "SSUBSCRIBE" }, false),
                        };
                        options.EndPoints.Add(IPAddress.Loopback, host.Port);
                        options.CertificateValidation += (s, cert, chain, errors) => cert != null && cert.GetCertHashString() == TestCertificates.Server.GetCertHashString();
                        using (StackExchange.Redis.ConnectionMultiplexer mux = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(options))
                        {
                            StackExchange.Redis.IDatabase db = mux.GetDatabase();
                            Check.True(await db.StringSetAsync("tls-key", "tls-value"), "SET");
                            Check.Equal("tls-value", (string)await db.StringGetAsync("tls-key"), "GET");
                        }
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP over TLS", cases);
        }

        #endregion


        #region Private-Methods

        private static RespListenerSettings TlsSettings()
        {
            RespListenerSettings settings = new RespListenerSettings();
            settings.Tls.Enabled = true;
            settings.Tls.Certificate = TestCertificates.Server;
            return settings;
        }

        private static async Task<SslStream> AuthenticateAsync(Stream inner, X509Certificate2 clientCertificate)
        {
            SslStream ssl = new SslStream(inner, false, (s, cert, chain, errors) => true);
            SslClientAuthenticationOptions options = new SslClientAuthenticationOptions
            {
                TargetHost = "127.0.0.1",
                ClientCertificates = clientCertificate == null ? null : new X509CertificateCollection { clientCertificate },
            };
            using (CancellationTokenSource cts = new CancellationTokenSource(_Timeout))
            {
                await ssl.AuthenticateAsClientAsync(options, cts.Token);
            }

            return ssl;
        }

        private static async Task WriteAsync(Stream stream, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            await stream.WriteAsync(bytes, 0, bytes.Length);
            await stream.FlushAsync();
        }

        private static async Task<string> ReadAsync(Stream stream, int count)
        {
            return Encoding.ASCII.GetString(await ReadBytesAsync(stream, count));
        }

        private static async Task<byte[]> ReadBytesAsync(Stream stream, int count)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            using (CancellationTokenSource cts = new CancellationTokenSource(_Timeout))
            {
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
