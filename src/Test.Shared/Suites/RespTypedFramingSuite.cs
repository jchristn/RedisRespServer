namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// RRS-TYP-01 to 06: <see cref="RespFramingEnum.Typed"/> mode (the default): inline commands, typed values as
    /// before, protocol errors instead of stalls, mixed-type arrays, and the POST and Host: guard.
    /// </summary>
    public static class RespTypedFramingSuite
    {

        #region Private-Members

        private const string SuiteId = "RespTypedFraming";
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
                Cases.Async(SuiteId, "RRS-TYP-01", "RRS-TYP-01: PING as an inline command raises ArrayReceived", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        await client.SendAsync("PING\r\n");
                        RespDataReceivedEventArgs e = await harness.WaitForAsync(x => x.DataType == RespDataType.Array, _Timeout);
                        Check.NotNull(e, "array event");
                        Check.True(e.IsInline, "IsInline");
                        Check.Equal(1, e.Arguments.Count);
                        Check.Equal("PING", System.Text.Encoding.ASCII.GetString(e.Arguments[0]));
                        Check.Equal(RespVersionEnum.RESP2, e.ProtocolVersion);
                        Check.Equal("PING\r\n", System.Text.Encoding.ASCII.GetString(e.MessageBytes));
                    }
                }),

                Cases.Async(SuiteId, "RRS-TYP-02", "RRS-TYP-02: Typed values raise the same events and values as before", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        await client.SendAsync("+OK\r\n:1\r\n$3\r\nfoo\r\n%1\r\n+a\r\n:1\r\n");
                        Check.True(await harness.WaitForCountAsync(4, _Timeout), "four events");
                        IReadOnlyList<RespDataReceivedEventArgs> data = harness.Data;
                        Check.Equal(RespDataType.SimpleString, data[0].DataType);
                        Check.Equal("OK", data[0].Value as string);
                        Check.Equal(RespDataType.Integer, data[1].DataType);
                        Check.Equal(1L, (long)data[1].Value);
                        Check.Equal(RespDataType.BulkString, data[2].DataType);
                        Check.Equal("foo", data[2].Value as string);
                        Check.Equal(RespDataType.Map, data[3].DataType);
                        Check.Null(data[0].Arguments, "typed values carry no Arguments");
                    }
                }),

                Cases.Async(SuiteId, "RRS-TYP-03", "RRS-TYP-03: A non-numeric bulk length is a protocol error, not a stall", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        await WireRunner.RunStepAsync("127.0.0.1:" + harness.Port,
                            WireStep.Closed("$abc\r\ndata\r\n", "-ERR Protocol error: invalid bulk length\r\n"), "typed", ct);
                    }
                }),

                Cases.Async(SuiteId, "RRS-TYP-04", "RRS-TYP-04: Malformed array headers and element prefixes are protocol errors", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        string endpoint = "127.0.0.1:" + harness.Port;
                        await WireRunner.RunStepAsync(endpoint, WireStep.Closed("*abc\r\n", "-ERR Protocol error: invalid multibulk length\r\n"), "header", ct);
                        await WireRunner.RunStepAsync(endpoint, WireStep.Closed("*1\r\n@x\r\n", "-ERR Protocol error: expected '$', got '@'\r\n"), "element", ct);
                    }
                }),

                Cases.Async(SuiteId, "RRS-TYP-05", "RRS-TYP-05: A mixed-type array keeps its typed Value and has no Arguments", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        await client.SendAsync("*2\r\n$4\r\nECHO\r\n:1\r\n");
                        RespDataReceivedEventArgs e = await harness.WaitForAsync(x => x.DataType == RespDataType.Array, _Timeout);
                        Check.NotNull(e, "array event");
                        object[] values = (object[])e.Value;
                        Check.Equal("ECHO", values[0] as string);
                        Check.Equal(1L, (long)values[1]);
                        Check.Null(e.Arguments, "no Arguments");
                        Check.False(e.IsInline);
                    }
                }),

                Cases.Async(SuiteId, "RRS-TYP-06", "RRS-TYP-06: POST closes without a reply in Typed mode; CloseOnCrossProtocolCommands = false dispatches it", async ct =>
                {
                    using (ListenerHarness harness = await ListenerHarness.StartAsync())
                    {
                        await WireRunner.RunStepAsync("127.0.0.1:" + harness.Port, WireStep.Closed("POST / HTTP/1.1\r\n", ""), "guarded", ct);
                        Check.Equal(0, harness.Data.Count, "no dispatch");
                    }

                    using (ListenerHarness harness = await ListenerHarness.StartAsync(new RespListenerSettings { CloseOnCrossProtocolCommands = false }))
                    using (RespRawClient client = await harness.ConnectClientAsync())
                    {
                        await client.SendAsync("POST / HTTP/1.1\r\n");
                        RespDataReceivedEventArgs e = await harness.WaitForAsync(x => x.DataType == RespDataType.Array, _Timeout);
                        Check.NotNull(e, "dispatched");
                        Check.Equal("POST", System.Text.Encoding.ASCII.GetString(e.Arguments[0]));
                        Check.True(client.IsConnected, "still open");
                    }
                }),

                Cases.Sync(SuiteId, "settings-validation", "RespListenerSettings and RespTlsSettings reject invalid values", () =>
                {
                    RespListenerSettings s = new RespListenerSettings();
                    Check.Equal(536870912L, s.MaxBulkLength, "MaxBulkLength default");
                    Check.Equal(RespFramingEnum.Typed, s.Framing, "Framing default");
                    Check.True(s.NoDelay, "NoDelay default");
                    Check.Throws<ArgumentOutOfRangeException>(() => s.MaxBulkLength = 0);
                    Check.Throws<ArgumentOutOfRangeException>(() => s.MaxMultibulkLength = 0);
                    Check.Throws<ArgumentOutOfRangeException>(() => s.ListenBacklog = 0);
                    Check.Throws<ArgumentOutOfRangeException>(() => s.ProtocolErrorCloseTimeout = TimeSpan.Zero);
                    Check.Throws<ArgumentNullException>(() => s.ListenAddress = null);
                    Check.Throws<ArgumentNullException>(() => s.Tls = null);
                    Check.Throws<ArgumentOutOfRangeException>(() => s.Tls.HandshakeTimeoutMs = 50);
                    s.MaxBulkLengthProvider = () => 7;
                    Check.Equal(7L, s.GetMaxBulkLength(), "provider wins");
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP typed framing", cases);
        }

        #endregion

    }
}
