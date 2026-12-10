namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Redish.Server;
    using Redish.Server.Settings;
    using SyslogLogging;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Redish.Server on the library's request path: Redis framing, byte-exact values, ordered pipelined replies
    /// written once per batch, inline commands, protocol errors, the POST guard, the bulk limit, and TLS.
    /// </summary>
    public static class RedishProtocolSuite
    {

        #region Private-Members

        private const string SuiteId = "RedishProtocol";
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
                Cases.Async(SuiteId, "binary-values", "Values with any byte, including UTF-8 text, round-trip byte for byte", async ct =>
                {
                    using (ServerFixture fixture = await ServerFixture.StartAsync())
                    {
                        // "é" in UTF-8, a NUL, 0xFF, CR, LF: six bytes, written one char per byte.
                        string value = "Ã©\0ÿ\r\n";
                        string wire = ServerFixture.BuildCommand("SET", "bin", value) + ServerFixture.BuildCommand("GET", "bin") + ServerFixture.BuildCommand("STRLEN", "bin");
                        await WireRunner.RunStepAsync("127.0.0.1:" + fixture.Port, WireStep.Open(wire, "+OK\r\n$6\r\n" + value + "\r\n:6\r\n"), "binary", ct);
                    }
                }),

                Cases.Async(SuiteId, "pipeline-order", "1,000 pipelined commands in one write are answered in order", async ct =>
                {
                    using (ServerFixture fixture = await ServerFixture.StartAsync())
                    {
                        StringBuilder request = new StringBuilder();
                        StringBuilder expected = new StringBuilder();
                        for (int i = 0; i < 250; i++)
                        {
                            string key = "p" + i;
                            string v = "v" + i;
                            request.Append(ServerFixture.BuildCommand("SET", key, v)).Append(ServerFixture.BuildCommand("GET", key))
                                .Append(ServerFixture.BuildCommand("INCR", "counter")).Append(ServerFixture.BuildCommand("ECHO", v));
                            expected.Append("+OK\r\n").Append('$').Append(v.Length).Append("\r\n").Append(v).Append("\r\n")
                                .Append(':').Append(i + 1).Append("\r\n").Append('$').Append(v.Length).Append("\r\n").Append(v).Append("\r\n");
                        }

                        await WireRunner.RunStepAsync("127.0.0.1:" + fixture.Port, WireStep.Open(request.ToString(), expected.ToString()), "pipeline", ct);
                    }
                }),

                Cases.Async(SuiteId, "inline-commands", "Inline commands (telnet, nc, redis-benchmark ping_inline) are executed", async ct =>
                {
                    using (ServerFixture fixture = await ServerFixture.StartAsync())
                    {
                        await WireRunner.RunStepAsync("127.0.0.1:" + fixture.Port,
                            WireStep.Open("PING\r\nSET greeting \"hello world\"\nGET greeting\r\n\r\nECHO 'a b'\r\n", "+PONG\r\n+OK\r\n$11\r\nhello world\r\n$3\r\na b\r\n"), "inline", ct);
                    }
                }),

                Cases.Async(SuiteId, "protocol-error", "A protocol error is answered after the earlier replies and closes the connection", async ct =>
                {
                    using (ServerFixture fixture = await ServerFixture.StartAsync())
                    {
                        await WireRunner.RunStepAsync("127.0.0.1:" + fixture.Port,
                            WireStep.Closed("PING\r\n*1\r\n$4\r\nPING\r\n*x\r\nPING\r\n", "+PONG\r\n+PONG\r\n-ERR Protocol error: invalid multibulk length\r\n"), "error", ct);
                        await WireRunner.RunStepAsync("127.0.0.1:" + fixture.Port,
                            WireStep.Closed("ECHO \"unbalanced\r\n", "-ERR Protocol error: unbalanced quotes in request\r\n"), "quotes", ct);
                    }
                }),

                Cases.Async(SuiteId, "post-guard", "POST and Host: close the connection without a reply", async ct =>
                {
                    using (ServerFixture fixture = await ServerFixture.StartAsync())
                    {
                        await WireRunner.RunStepAsync("127.0.0.1:" + fixture.Port, WireStep.Closed("POST / HTTP/1.1\r\nHost: x\r\n\r\n", ""), "post", ct);
                    }
                }),

                Cases.Async(SuiteId, "max-bulk-length", "ServerSettings.MaxBulkLength limits bulk strings", async ct =>
                {
                    int port = PortAllocator.GetFreePort();
                    ServerSettings settings = new ServerSettings { Port = port, EnableConsole = false, MaxBulkLength = 1024 };
                    using (LoggingModule logging = QuietLogging())
                    using (RedishServer server = new RedishServer(settings, logging))
                    {
                        await server.StartAsync();
                        string endpoint = "127.0.0.1:" + port;
                        await WireRunner.RunStepAsync(endpoint, WireStep.Open(ServerFixture.BuildCommand("ECHO", new string('a', 1024)), "$1024\r\n" + new string('a', 1024) + "\r\n"), "at", ct);
                        await WireRunner.RunStepAsync(endpoint, WireStep.Closed("*2\r\n$4\r\nECHO\r\n$1025\r\n", "-ERR Protocol error: invalid bulk length\r\n"), "over", ct);
                    }
                }),

                Cases.Async(SuiteId, "info-length", "INFO declares the exact byte length of its body", async ct =>
                {
                    using (ServerFixture fixture = await ServerFixture.StartAsync())
                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync(IPAddress.Loopback, fixture.Port, ct);
                        NetworkStream stream = tcp.GetStream();
                        byte[] request = Encoding.ASCII.GetBytes(ServerFixture.BuildCommand("INFO"));
                        await stream.WriteAsync(request, 0, request.Length, ct);
                        string header = await ReadLineAsync(stream, ct);
                        Check.True(header.StartsWith("$"), "bulk reply: " + header);
                        int length = Int32.Parse(header.Substring(1));
                        byte[] body = await ReadExactlyAsync(stream, length + 2, ct);
                        Check.Equal(length + 2, body.Length, "body and CRLF received");
                        Check.Equal("\r\n", Encoding.ASCII.GetString(body, length, 2), "CRLF exactly after the declared length");
                        byte[] ping = Encoding.ASCII.GetBytes("PING\r\n");
                        await stream.WriteAsync(ping, 0, ping.Length, ct);
                        Check.Equal("+PONG\r\n", Encoding.ASCII.GetString(await ReadExactlyAsync(stream, 7, ct)), "stream still in sync");
                    }
                }),

                Cases.Async(SuiteId, "tls", "ServerSettings.Tls serves clients over TLS", async ct =>
                {
                    string pfx = Path.Combine(Path.GetTempPath(), "redish-test-" + Guid.NewGuid().ToString("N") + ".pfx");
                    File.WriteAllBytes(pfx, TestCertificates.Server.Export(X509ContentType.Pfx, "pw"));
                    try
                    {
                        int port = PortAllocator.GetFreePort();
                        ServerSettings settings = new ServerSettings { Port = port, EnableConsole = false };
                        settings.Tls.Enabled = true;
                        settings.Tls.CertificateFile = pfx;
                        settings.Tls.CertificatePassword = "pw";
                        using (LoggingModule logging = QuietLogging())
                        using (RedishServer server = new RedishServer(settings, logging))
                        using (TcpClient tcp = new TcpClient())
                        {
                            await server.StartAsync();
                            await tcp.ConnectAsync(IPAddress.Loopback, port, ct);
                            using (SslStream ssl = new SslStream(tcp.GetStream(), false, (s, c, ch, e) => true))
                            {
                                await ssl.AuthenticateAsClientAsync("127.0.0.1");
                                byte[] request = Encoding.ASCII.GetBytes(ServerFixture.BuildCommand("SET", "k", "v") + ServerFixture.BuildCommand("GET", "k"));
                                await ssl.WriteAsync(request, 0, request.Length, ct);
                                Check.Equal("+OK\r\n$1\r\nv\r\n", Encoding.ASCII.GetString(await ReadExactlyAsync(ssl, 12, ct)));
                            }
                        }
                    }
                    finally
                    {
                        File.Delete(pfx);
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "Redish on the RESP request path", cases);
        }

        #endregion


        #region Private-Methods

        private static LoggingModule QuietLogging()
        {
            LoggingModule logging = new LoggingModule("127.0.0.1", 514, false);
            try { logging.Settings.EnableConsole = false; } catch { }
            return logging;
        }

        private static async Task<string> ReadLineAsync(Stream stream, CancellationToken ct)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(_Timeout);
                while (true)
                {
                    int n = await stream.ReadAsync(one, 0, 1, cts.Token);
                    if (n <= 0) break;
                    if (one[0] == (byte)'\n') break;
                    if (one[0] != (byte)'\r') sb.Append((char)one[0]);
                }
            }

            return sb.ToString();
        }

        private static async Task<byte[]> ReadExactlyAsync(Stream stream, int count, CancellationToken ct)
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
