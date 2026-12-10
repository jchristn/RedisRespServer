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
    /// Tests for PROXY protocol v2 support: header parsing, trusted peer matching, and the listener honouring a
    /// header only when enabled and only from a trusted peer.
    /// </summary>
    public static class ProxyProtocolSuite
    {

        #region Private-Members

        private const string SuiteId = "ProxyProtocol";
        private const string Ping = "*1\r\n$4\r\nPING\r\n";
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds the PROXY protocol test suite.
        /// </summary>
        /// <returns>A configured <see cref="TestSuiteDescriptor"/>.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Cases.Sync(SuiteId, "parse-tcp4", "Parses a TCP4 PROXY header with a custom TLV", () =>
                {
                    byte[] bytes = Header(1, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379),
                        new ProxyProtocolTlv(0xE0, Encoding.ASCII.GetBytes("pepperx-resp")));
                    ProxyProtocolHeader header = ProxyProtocolReader.Parse(bytes);
                    Check.Equal(ProxyProtocolCommandEnum.Proxy, header.Command);
                    Check.Equal("203.0.113.7:4567", header.SourceEndPoint.ToString());
                    Check.Equal("10.0.0.1:6379", header.DestinationEndPoint.ToString());
                    Check.Equal(bytes.Length, header.Length);
                    Check.Equal("pepperx-resp", Encoding.ASCII.GetString(header.FindTlv(0xE0).Value));
                    Check.Null(header.FindTlv(0x01));
                }),

                Cases.Sync(SuiteId, "parse-tcp6", "Parses a TCP6 PROXY header", () =>
                {
                    byte[] bytes = Header(1, new IPEndPoint(IPAddress.Parse("2001:db8::7"), 50000), new IPEndPoint(IPAddress.Parse("2001:db8::1"), 6379));
                    ProxyProtocolHeader header = ProxyProtocolReader.Parse(bytes);
                    Check.Equal(IPAddress.Parse("2001:db8::7"), header.SourceEndPoint.Address);
                    Check.Equal(50000, header.SourceEndPoint.Port);
                    Check.Equal(0, header.Tlvs.Count);
                }),

                Cases.Sync(SuiteId, "parse-local", "A LOCAL header carries no client address", () =>
                {
                    byte[] bytes = Header(0, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379));
                    ProxyProtocolHeader header = ProxyProtocolReader.Parse(bytes);
                    Check.Equal(ProxyProtocolCommandEnum.Local, header.Command);
                    Check.Null(header.SourceEndPoint);
                }),

                Cases.Sync(SuiteId, "parse-unspec", "An UNSPEC header with no addresses parses", () =>
                {
                    byte[] bytes = Fixed(0x20, 0x00, 0);
                    ProxyProtocolHeader header = ProxyProtocolReader.Parse(bytes);
                    Check.Equal(ProxyProtocolCommandEnum.Local, header.Command);
                    Check.Null(header.SourceEndPoint);
                    Check.Equal(16, header.Length);
                }),

                Cases.Sync(SuiteId, "parse-rejects-malformed", "Rejects a bad version, a bad command, a short address block, and a TLV overrun", () =>
                {
                    byte[] good = Header(1, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379));

                    byte[] badVersion = (byte[])good.Clone();
                    badVersion[12] = 0x11;
                    Check.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(badVersion));

                    byte[] badCommand = (byte[])good.Clone();
                    badCommand[12] = 0x22;
                    Check.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(badCommand));

                    byte[] shortAddresses = Fixed(0x21, 0x11, 4);
                    Check.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(shortAddresses));

                    byte[] overrun = Fixed(0x21, 0x00, 4);
                    overrun[16] = 0xE0;
                    overrun[17] = 0x00;
                    overrun[18] = 0x09;
                    Check.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(overrun));

                    byte[] noSignature = (byte[])good.Clone();
                    noSignature[0] = (byte)'*';
                    Check.Throws<ProxyProtocolException>(() => ProxyProtocolReader.Parse(noSignature));
                }),

                Cases.Sync(SuiteId, "trusted-proxies", "Trusted peers match single addresses and CIDR ranges in both families", () =>
                {
                    ProxyProtocolSettings settings = new ProxyProtocolSettings();
                    Check.False(settings.Enabled, "off by default");
                    Check.False(settings.IsTrusted(IPAddress.Loopback), "an empty list trusts no one");

                    settings.TrustedProxies = new List<string> { "127.0.0.1", "172.16.0.0/12", "fd00::/8", "not-an-address", "10.0.0.0/99" };
                    Check.True(settings.IsTrusted(IPAddress.Parse("127.0.0.1")));
                    Check.True(settings.IsTrusted(IPAddress.Parse("::ffff:127.0.0.1")), "IPv4-mapped peers match IPv4 entries");
                    Check.False(settings.IsTrusted(IPAddress.Parse("127.0.0.2")));
                    Check.True(settings.IsTrusted(IPAddress.Parse("172.18.0.5")));
                    Check.True(settings.IsTrusted(IPAddress.Parse("172.31.255.255")));
                    Check.False(settings.IsTrusted(IPAddress.Parse("172.32.0.1")));
                    Check.True(settings.IsTrusted(IPAddress.Parse("fd12:3456::1")));
                    Check.False(settings.IsTrusted(IPAddress.Parse("fe80::1")));
                    Check.False(settings.IsTrusted(IPAddress.Parse("10.1.2.3")), "an invalid prefix length matches nothing");
                    Check.False(settings.IsTrusted(null));

                    settings.TrustedProxies = new List<string> { "0.0.0.0/0" };
                    Check.True(settings.IsTrusted(IPAddress.Parse("198.51.100.9")), "/0 trusts every IPv4 peer");
                    Check.Throws<ArgumentOutOfRangeException>(() => settings.HeaderTimeoutMs = 10);
                }),

                Cases.Async(SuiteId, "reader-passes-through", "The reader returns non-PROXY bytes for the protocol to parse", async (ct) =>
                {
                    using (MemoryStream stream = new MemoryStream(Encoding.ASCII.GetBytes(Ping)))
                    {
                        ProxyProtocolReadResult result = await ProxyProtocolReader.ReadAsync(stream, 1000, ct).ConfigureAwait(false);
                        Check.Null(result.Header);
                        Check.False(result.Closed);
                        Check.Equal(Ping, Encoding.ASCII.GetString(result.Remaining) + ReadRest(stream));
                    }

                    using (MemoryStream empty = new MemoryStream())
                    {
                        ProxyProtocolReadResult result = await ProxyProtocolReader.ReadAsync(empty, 1000, ct).ConfigureAwait(false);
                        Check.True(result.Closed);
                    }
                }),

                Cases.Async(SuiteId, "reader-stops-at-header-end", "The reader consumes the header and nothing after it", async (ct) =>
                {
                    byte[] header = Header(1, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379),
                        new ProxyProtocolTlv(0xE0, Encoding.ASCII.GetBytes("x")));
                    using (MemoryStream stream = new MemoryStream(header.Concat(Encoding.ASCII.GetBytes(Ping)).ToArray()))
                    {
                        ProxyProtocolReadResult result = await ProxyProtocolReader.ReadAsync(stream, 1000, ct).ConfigureAwait(false);
                        Check.NotNull(result.Header);
                        Check.Equal(0, result.Remaining.Length);
                        Check.Equal(Ping, ReadRest(stream));
                    }
                }),

                Cases.Async(SuiteId, "listener-off-by-default", "A listener with default settings does not honour a header", async (ct) =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync().ConfigureAwait(false))
                    {
                        await CheckHeaderIgnoredAsync(harness).ConfigureAwait(false);
                    }
                }),

                Cases.Async(SuiteId, "listener-honours-trusted-header", "A trusted peer's header sets the client address; data in the same write is parsed", async (ct) =>
                {
                    using (ListenerHarness harness = await StartProxyHarnessAsync("127.0.0.0/8").ConfigureAwait(false))
                    using (RespRawClient client = await harness.ConnectClientAsync().ConfigureAwait(false))
                    {
                        byte[] header = Header(1, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379),
                            new ProxyProtocolTlv(0xE0, Encoding.ASCII.GetBytes("pepperx-resp")));
                        await client.SendBytesAsync(header.Concat(Encoding.ASCII.GetBytes(Ping)).ToArray()).ConfigureAwait(false);

                        RespDataReceivedEventArgs data = await harness.WaitForAsync(d => d.DataType == RespDataType.Array, Wait).ConfigureAwait(false);
                        Check.NotNull(data, "PING parsed after the header");
                        ClientInfo info = harness.Listener.RetrieveClients().Single();
                        Check.Equal("203.0.113.7:4567", info.RemoteEndPoint.ToString());
                        Check.NotNull(info.ProxyHeader);
                        Check.Equal("10.0.0.1:6379", info.ProxyHeader.DestinationEndPoint.ToString());
                        Check.Equal("pepperx-resp", Encoding.ASCII.GetString(info.ProxyHeader.FindTlv(0xE0).Value));
                        Check.Equal(0, harness.Errors.Count);
                    }
                }),

                Cases.Async(SuiteId, "listener-split-header", "A header split across writes is reassembled", async (ct) =>
                {
                    using (ListenerHarness harness = await StartProxyHarnessAsync("127.0.0.1").ConfigureAwait(false))
                    using (RespRawClient client = await harness.ConnectClientAsync().ConfigureAwait(false))
                    {
                        byte[] header = Header(1, new IPEndPoint(IPAddress.Parse("2001:db8::7"), 50000), new IPEndPoint(IPAddress.Parse("2001:db8::1"), 6379));
                        await client.SendBytesAsync(header.Take(5).ToArray()).ConfigureAwait(false);
                        await Task.Delay(50, ct).ConfigureAwait(false);
                        await client.SendBytesAsync(header.Skip(5).Take(20).ToArray()).ConfigureAwait(false);
                        await Task.Delay(50, ct).ConfigureAwait(false);
                        await client.SendBytesAsync(header.Skip(25).ToArray()).ConfigureAwait(false);
                        await client.SendAsync(Ping).ConfigureAwait(false);

                        Check.NotNull(await harness.WaitForAsync(d => d.DataType == RespDataType.Array, Wait).ConfigureAwait(false));
                        Check.Equal(IPAddress.Parse("2001:db8::7"), harness.Listener.RetrieveClients().Single().RemoteEndPoint.Address);
                    }
                }),

                Cases.Async(SuiteId, "listener-trusted-without-header", "A trusted peer may connect without a header", async (ct) =>
                {
                    using (ListenerHarness harness = await StartProxyHarnessAsync("127.0.0.1").ConfigureAwait(false))
                    using (RespRawClient client = await harness.ConnectClientAsync().ConfigureAwait(false))
                    {
                        await client.SendAsync(Ping).ConfigureAwait(false);
                        Check.NotNull(await harness.WaitForAsync(d => d.DataType == RespDataType.Array, Wait).ConfigureAwait(false));
                        ClientInfo info = harness.Listener.RetrieveClients().Single();
                        Check.Equal(IPAddress.Loopback, info.RemoteEndPoint.Address);
                        Check.Null(info.ProxyHeader);
                    }
                }),

                Cases.Async(SuiteId, "listener-local-command", "A LOCAL header keeps the socket address", async (ct) =>
                {
                    using (ListenerHarness harness = await StartProxyHarnessAsync("127.0.0.1").ConfigureAwait(false))
                    using (RespRawClient client = await harness.ConnectClientAsync().ConfigureAwait(false))
                    {
                        byte[] header = Header(0, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379));
                        await client.SendBytesAsync(header.Concat(Encoding.ASCII.GetBytes(Ping)).ToArray()).ConfigureAwait(false);
                        Check.NotNull(await harness.WaitForAsync(d => d.DataType == RespDataType.Array, Wait).ConfigureAwait(false));
                        ClientInfo info = harness.Listener.RetrieveClients().Single();
                        Check.Equal(IPAddress.Loopback, info.RemoteEndPoint.Address);
                        Check.Equal(ProxyProtocolCommandEnum.Local, info.ProxyHeader.Command);
                    }
                }),

                Cases.Async(SuiteId, "listener-untrusted-peer", "An untrusted peer's header is never honoured", async (ct) =>
                {
                    using (ListenerHarness harness = await StartProxyHarnessAsync("10.0.0.0/8").ConfigureAwait(false))
                    {
                        await CheckHeaderIgnoredAsync(harness).ConfigureAwait(false);
                    }
                }),

                Cases.Async(SuiteId, "listener-malformed-header", "A malformed header from a trusted peer closes the connection", async (ct) =>
                {
                    using (ListenerHarness harness = await StartProxyHarnessAsync("127.0.0.1").ConfigureAwait(false))
                    using (RespRawClient client = await harness.ConnectClientAsync().ConfigureAwait(false))
                    {
                        byte[] header = Header(1, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379));
                        header[12] = 0x11;
                        await client.SendBytesAsync(header).ConfigureAwait(false);
                        System.Diagnostics.Stopwatch closed = System.Diagnostics.Stopwatch.StartNew();
                        Check.Null(await client.ReadLineAsync(Wait).ConfigureAwait(false), "the server closed the connection");
                        Check.True(closed.Elapsed < TimeSpan.FromSeconds(3), "closed promptly, not by the read timeout");
                        Check.Equal(0, harness.ConnectedEvents, "no client was registered");
                        Check.True(harness.Errors.Any(e => e.Exception is ProxyProtocolException), "the rejection was reported");
                    }
                }),

                Cases.Async(SuiteId, "listener-incomplete-header", "An incomplete header times out and closes the connection", async (ct) =>
                {
                    using (ListenerHarness harness = new ListenerHarness())
                    {
                        harness.Listener.ProxyProtocol = new ProxyProtocolSettings { Enabled = true, TrustedProxies = new List<string> { "127.0.0.1" }, HeaderTimeoutMs = 300 };
                        await harness.Listener.StartAsync().ConfigureAwait(false);
                        using (RespRawClient client = await harness.ConnectClientAsync().ConfigureAwait(false))
                        {
                            byte[] header = Header(1, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6379));
                            await client.SendBytesAsync(header.Take(20).ToArray()).ConfigureAwait(false);
                            System.Diagnostics.Stopwatch closed = System.Diagnostics.Stopwatch.StartNew();
                            Check.Null(await client.ReadLineAsync(Wait).ConfigureAwait(false), "the server closed the connection");
                            Check.True(closed.Elapsed < TimeSpan.FromSeconds(3), "closed promptly, not by the read timeout");
                            Check.Equal(0, harness.ConnectedEvents);
                        }
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "PROXY protocol v2", cases);
        }

        #endregion


        #region Private-Methods

        /// <summary>
        /// Connects, sends a PROXY header, and checks the client was registered with its socket address: the header
        /// was not honoured (its bytes reach the RESP parser, which may then drop the connection).
        /// </summary>
        private static async Task CheckHeaderIgnoredAsync(ListenerHarness harness)
        {
            TaskCompletionSource<ClientConnectedEventArgs> connected = new TaskCompletionSource<ClientConnectedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Listener.ClientConnected += (sender, e) => connected.TrySetResult(e);
            using (RespRawClient client = await harness.ConnectClientAsync().ConfigureAwait(false))
            {
                await client.SendBytesAsync(Header(1, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 4567), new IPEndPoint(IPAddress.Loopback, harness.Port))).ConfigureAwait(false);
                Task finished = await Task.WhenAny(connected.Task, Task.Delay(Wait)).ConfigureAwait(false);
                Check.True(finished == connected.Task, "the client was registered");
                ClientConnectedEventArgs e = connected.Task.Result;
                Check.Equal(IPAddress.Loopback, e.RemoteEndPoint.Address);
                Check.Null(e.ProxyHeader);
            }
        }

        private static async Task<ListenerHarness> StartProxyHarnessAsync(params string[] trusted)
        {
            ListenerHarness harness = new ListenerHarness();
            harness.Listener.ProxyProtocol = new ProxyProtocolSettings { Enabled = true, TrustedProxies = trusted.ToList() };
            await harness.Listener.StartAsync().ConfigureAwait(false);
            return harness;
        }

        /// <summary>
        /// Encodes a PROXY protocol v2 header for a TCP connection.
        /// </summary>
        internal static byte[] Header(int command, IPEndPoint source, IPEndPoint destination, params ProxyProtocolTlv[] tlvs)
        {
            bool v6 = source.AddressFamily == AddressFamily.InterNetworkV6;
            List<byte> body = new List<byte>();
            body.AddRange(source.Address.GetAddressBytes());
            body.AddRange(destination.Address.GetAddressBytes());
            body.Add((byte)(source.Port >> 8));
            body.Add((byte)(source.Port & 0xFF));
            body.Add((byte)(destination.Port >> 8));
            body.Add((byte)(destination.Port & 0xFF));
            foreach (ProxyProtocolTlv tlv in tlvs)
            {
                body.Add(tlv.Type);
                body.Add((byte)(tlv.Value.Length >> 8));
                body.Add((byte)(tlv.Value.Length & 0xFF));
                body.AddRange(tlv.Value);
            }

            byte[] header = Fixed((byte)(0x20 | command), (byte)(v6 ? 0x21 : 0x11), body.Count);
            body.CopyTo(header, 16);
            return header;
        }

        private static byte[] Fixed(byte versionCommand, byte family, int length)
        {
            byte[] header = new byte[16 + length];
            Buffer.BlockCopy(ProxyProtocolReader.Signature, 0, header, 0, 12);
            header[12] = versionCommand;
            header[13] = family;
            header[14] = (byte)(length >> 8);
            header[15] = (byte)(length & 0xFF);
            return header;
        }

        private static string ReadRest(Stream stream)
        {
            using (MemoryStream rest = new MemoryStream())
            {
                stream.CopyTo(rest);
                return Encoding.ASCII.GetString(rest.ToArray());
            }
        }

        #endregion

    }
}
