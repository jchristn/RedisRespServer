namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// RRS-INL-01 to 15: request framing in <see cref="RespFramingEnum.Redis"/> mode, byte for byte as Redis 8.12.1:
    /// inline commands with Redis's quoting and escapes, blank lines, inline and multibulk requests mixed, requests
    /// split across writes, the 64 KiB line limits, every protocol error with the connection closed after it, the
    /// multibulk leniencies, and the POST and Host: guard. Each vector runs against the pinned Redis first (when it is
    /// reachable) and then against the library's <see cref="CommandHost"/>. Vectors from PepperX T-INL-01 to 15.
    /// </summary>
    public static class RespInlineProtocolSuite
    {

        #region Private-Members

        private const string SuiteId = "RespInlineProtocol";
        private static readonly object _VectorsLock = new object();
        private static List<string> _OpenPayloads = null;
        private static List<WireStep> _AllSteps = null;
        private static bool _Collecting = false;

        #endregion


        #region Public-Methods

        /// <summary>
        /// Returns the payload (writes joined) of every vector in RRS-INL-01 to 12 that keeps the connection open and
        /// answers, for the split-point cases.
        /// </summary>
        /// <returns>The payloads.</returns>
        public static IReadOnlyList<string> OpenPayloads()
        {
            lock (_VectorsLock)
            {
                EnsureVectors();
                return _OpenPayloads.ToList();
            }
        }

        /// <summary>
        /// Returns every step of RRS-INL-01 to 14 (open, closed with a protocol error, and pending), for the parser
        /// cases that compare readers on the same corpus.
        /// </summary>
        /// <returns>The steps.</returns>
        public static IReadOnlyList<WireStep> AllSteps()
        {
            lock (_VectorsLock)
            {
                EnsureVectors();
                return _AllSteps.ToList();
            }
        }

        /// <summary>
        /// Builds the suite.
        /// </summary>
        /// <returns>The suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("RRS-INL-01", "Simple inline commands, ended by CRLF or a bare LF", new WireStep[]
            {
                WireStep.Open("PING\r\n", "+PONG\r\n"),
                WireStep.Open("PING\n", "+PONG\r\n"),
                WireStep.Open("ping\r\n", "+PONG\r\n"),
                WireStep.Open("PING hello\r\n", "$5\r\nhello\r\n"),
                WireStep.Open("ECHO   spaced\t\targs  \r\n", "-ERR wrong number of arguments for 'echo' command\r\n"),
                WireStep.Open("ECHO\tx\r\n", "$1\r\nx\r\n"),
                WireStep.Open("PING\r\nPING\nECHO a\r\n", "+PONG\r\n+PONG\r\n$1\r\na\r\n"),
            }));

            cases.Add(Case("RRS-INL-02", "Empty and blank lines are ignored without a reply", new WireStep[]
            {
                WireStep.Open("\r\n", ""),
                WireStep.Open("\n\n\r\n", ""),
                WireStep.Open("  \r\n\r\n\n \t PING\r\n", "+PONG\r\n"),
                WireStep.Open("\r\nPING\r\n\r\nPING\r\n", "+PONG\r\n+PONG\r\n"),
            }));

            cases.Add(Case("RRS-INL-03", "Double quotes: spaces, backslash escapes, and \\xHH bytes", new WireStep[]
            {
                WireStep.Open("ECHO \"a b\\x41\\x4g\\n\\q\"\r\n", "$9\r\na bAx4g\nq\r\n"),
                WireStep.Open("ECHO \"\\x4a\\x4A\\t\\r\\b\\a\\\\\\\"\"\r\n", "$8\r\nJJ\t\r\b\a\\\"\r\n"),
                WireStep.Open("ECHO \"a\\x\"\r\n", "$2\r\nax\r\n"),
                WireStep.Open("ECHO \"\\x0\"\r\n", "$2\r\nx0\r\n"),
                WireStep.Open("ECHO \"\\xzz\"\r\n", "$3\r\nxzz\r\n"),
                WireStep.Open("ECHO \"\"\r\n", "$0\r\n\r\n"),
                WireStep.Open("ECHO a\"b c\"\r\n", "$4\r\nab c\r\n"),
                WireStep.Open("ECHO \"x\"\t\r\n", "$1\r\nx\r\n"),
                WireStep.Open("ECHO \"a\\x41\\n\\t\"\r\n", "$4\r\naA\n\t\r\n"),
            }));

            cases.Add(Case("RRS-INL-04", "Single quotes keep backslashes except before a quote", new WireStep[]
            {
                WireStep.Open("ECHO 'it\\'s \\x41'\r\n", "$9\r\nit's \\x41\r\n"),
                WireStep.Open("ECHO 'a\\nb'\r\n", "$4\r\na\\nb\r\n"),
                WireStep.Open("ECHO ''\r\n", "$0\r\n\r\n"),
                WireStep.Open("ECHO 'say \"hi\"'\r\n", "$8\r\nsay \"hi\"\r\n"),
            }));

            cases.Add(Case("RRS-INL-05", "Unbalanced quotes reply with a protocol error and close the connection", new WireStep[]
            {
                WireStep.Closed("ECHO \"abc\r\nPING\r\n", "-ERR Protocol error: unbalanced quotes in request\r\n"),
                WireStep.Closed("ECHO \"a\"b\r\nPING\r\n", "-ERR Protocol error: unbalanced quotes in request\r\n"),
                WireStep.Closed("ECHO 'a'b\r\n", "-ERR Protocol error: unbalanced quotes in request\r\n"),
                WireStep.Closed("ECHO 'abc\r\n", "-ERR Protocol error: unbalanced quotes in request\r\n"),
                WireStep.Closed("ECHO a\"b c\"d\r\n", "-ERR Protocol error: unbalanced quotes in request\r\n"),
                WireStep.Closed("ECHO \"\\\"\r\n", "-ERR Protocol error: unbalanced quotes in request\r\n"),
                WireStep.Closed("ECHO \"\\\r\n", "-ERR Protocol error: unbalanced quotes in request\r\n"),
                WireStep.Closed("PING\r\nECHO \"x\r\nPING\r\n", "+PONG\r\n-ERR Protocol error: unbalanced quotes in request\r\n"),
            }));

            cases.Add(Case("RRS-INL-06", "Inline and multibulk requests mix in one pipeline", new WireStep[]
            {
                WireStep.Open("*1\r\n$4\r\nPING\r\nPING\r\n*2\r\n$4\r\nECHO\r\n$1\r\nx\r\nECHO y\n", "+PONG\r\n+PONG\r\n$1\r\nx\r\n$1\r\ny\r\n"),
                WireStep.Open("ECHO a\r\n*2\r\n$4\r\nECHO\r\n$3\r\na b\r\n\r\nECHO \"c d\"\r\n", "$1\r\na\r\n$3\r\na b\r\n$3\r\nc d\r\n"),
            }));

            cases.Add(Case("RRS-INL-07", "A request split across writes is reassembled", new WireStep[]
            {
                WireStep.Split(new string[] { "PI", "NG\r\nEC", "HO \"a ", "b\"\r", "\n*2\r\n$4\r", "\nECHO\r\n$2\r\nhi", "\r\n" }, "+PONG\r\n$3\r\na b\r\n$2\r\nhi\r\n"),
                WireStep.Split(new string[] { "ECHO 'x", "y'", "\n" }, "$2\r\nxy\r\n"),
            }));

            cases.Add(Case("RRS-INL-08", "The 64 KiB inline limit, checked after each 16 KiB read as Redis does", new WireStep[]
            {
                WireStep.Closed(new string('x', 70000), "-ERR Protocol error: too big inline request\r\n"),
                WireStep.Closed("PING\r\n" + new string('x', 70000), "+PONG\r\n-ERR Protocol error: too big inline request\r\n"),
                WireStep.Open("ECHO " + new string('y', 1000) + "\r\n", "$1000\r\n" + new string('y', 1000) + "\r\n"),
                WireStep.Open("ECHO " + new string('x', 81000) + "\r\n", "$81000\r\n" + new string('x', 81000) + "\r\n"),
                WireStep.Closed("ECHO " + new string('x', 82000) + "\r\n", "-ERR Protocol error: too big inline request\r\n"),
                WireStep.Pending(new string('A', 65536)),
            }));

            cases.Add(Case("RRS-INL-09", "Line endings: only the CR before LF is stripped; other CRs split arguments", new WireStep[]
            {
                WireStep.Open("PING\rX\r\n", "$1\r\nX\r\n"),
                WireStep.Open("PING\r\r\n", "+PONG\r\n"),
                WireStep.Open("ECHO a\r\r\n", "$1\r\na\r\n"),
                WireStep.Open("ECHO a\vb\r\n", "$3\r\na\vb\r\n"),
                WireStep.Open("ECHO \v b\r\n", "$1\r\nb\r\n"),
            }));

            cases.Add(Case("RRS-INL-10", "A request not starting with * is inline, whatever its first byte", new WireStep[]
            {
                WireStep.Open("+PING\r\n", "-ERR unknown command '+PING'\r\n"),
                WireStep.Open("$4\r\nPING\r\n", "-ERR unknown command '$4'\r\n+PONG\r\n"),
                WireStep.Open(":1 x\r\n", "-ERR unknown command ':1', with args beginning with: 'x' \r\n"),
            }));

            cases.Add(Case("RRS-INL-11", "Malformed multibulk and bulk headers are protocol errors", new WireStep[]
            {
                WireStep.Closed("*abc\r\n", "-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("*01\r\n", "-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("*-0\r\nPING\r\n", "-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("*+1\r\n$4\r\nPING\r\n", "-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("* 1\r\n$4\r\nPING\r\n", "-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("*1\n$4\r\nPING\r\n", "-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("*3000000000\r\n", "-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("*1\r\nPING\r\n", "-ERR Protocol error: expected '$', got 'P'\r\n"),
                WireStep.Closed("*1\r\n:4\r\n", "-ERR Protocol error: expected '$', got ':'\r\n"),
                WireStep.Closed("*1\r\n\r\n\r\n", "-ERR Protocol error: expected '$', got ' '\r\n"),
                WireStep.Closed("*1\r\n$-1\r\n", "-ERR Protocol error: invalid bulk length\r\n"),
                WireStep.Closed("*1\r\n$abc\r\n", "-ERR Protocol error: invalid bulk length\r\n"),
                WireStep.Closed("*1\r\n$ 4\r\nPING\r\n", "-ERR Protocol error: invalid bulk length\r\n"),
                WireStep.Closed("*1\r\n$+4\r\nPING\r\n", "-ERR Protocol error: invalid bulk length\r\n"),
                WireStep.Closed("*1\r\n$04\r\nPING\r\n", "-ERR Protocol error: invalid bulk length\r\n"),
                WireStep.Closed("*1\r\n$600000000\r\n", "-ERR Protocol error: invalid bulk length\r\n"),
                WireStep.Closed("*1\r\n$4\r\nPING\r\n*\r\n", "+PONG\r\n-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("*1\r\n$4\r\nPING\r\n*x\r\n", "+PONG\r\n-ERR Protocol error: invalid multibulk length\r\n"),
                WireStep.Closed("*" + new string('1', 70000), "-ERR Protocol error: too big mbulk count string\r\n"),
                WireStep.Closed("*1\r\n" + new string('$', 70000), "-ERR Protocol error: too big bulk count string\r\n"),
            }));

            cases.Add(Case("RRS-INL-12", "Multibulk leniencies: empty and negative counts, unchecked payload terminators", new WireStep[]
            {
                WireStep.Open("*0\r\nPING\r\n", "+PONG\r\n"),
                WireStep.Open("*-1\r\nPING\r\n", "+PONG\r\n"),
                WireStep.Open("*-5\r\nPING\r\n", "+PONG\r\n"),
                WireStep.Open("*0\r\n*-1\r\nPING\r\n", "+PONG\r\n"),
                WireStep.Open("*1\r\n$4\r\nPINGxxPING\r\n", "+PONG\r\n+PONG\r\n"),
                WireStep.Open("*1\rX$4\r\nPING\r\n", "+PONG\r\n"),
                WireStep.Open("*1\r\n$4\rXPING\r\n", "+PONG\r\n"),
                WireStep.Open("*2\r\n$4\r\nECHO\r\n$0\r\n\r\n", "$0\r\n\r\n"),
                WireStep.Pending("*2000000\r\n"),
            }));

            // Redis also drops the replies to requests read in the same batch as the POST; steps with an earlier PING
            // send the POST in a later write so the PING is answered on both.
            cases.Add(Case("RRS-INL-13", "POST and Host: close the connection without a reply", new WireStep[]
            {
                WireStep.Closed("POST / HTTP/1.1\r\nHost: localhost\r\n\r\n", ""),
                new WireStep { Writes = new string[] { "PING\r\n", "post /x HTTP/1.1\r\nPING\r\n" }, Expected = "+PONG\r\n", ExpectClose = true, Probe = false },
                WireStep.Closed("Host: example\r\n", ""),
                WireStep.Closed("*2\r\n$5\r\nHOST:\r\n$1\r\nx\r\n", ""),
                new WireStep { Writes = new string[] { "PING\r\n", "*1\r\n$4\r\npost\r\n" }, Expected = "+PONG\r\n", ExpectClose = true, Probe = false },
            }));

            cases.Add(Case("RRS-INL-14", "A NUL byte before the line end leaves the inline request incomplete", new WireStep[]
            {
                WireStep.Pending("ECHO a\0b\r\nPING\r\n"),
                WireStep.Pending("PI\0NG\r\n"),
            }));

            cases.Add(Cases.Async(SuiteId, "RRS-INL-15", "RRS-INL-15: Inline arguments carry exact bytes", async ct =>
            {
                WireStep step = WireStep.Open("ECHO \"a b\\x00\\xff\\n\"\r\n", "$6\r\na b\0\u00ff\n\r\n");
                if (RedisReference.IsAvailable()) await WireRunner.RunStepAsync(RedisReference.Endpoint, step, "Redis", ct).ConfigureAwait(false);

                using (CommandHost host = await CommandHost.StartAsync())
                {
                    await WireRunner.RunStepAsync(host.Endpoint, step, "library", ct).ConfigureAwait(false);
                    RespDataReceivedEventArgs e = host.Requests.First();
                    Check.True(e.IsInline, "IsInline");
                    Check.Equal(2, e.Arguments.Count, "argument count");
                    Check.SequenceEqual(new byte[] { 0x61, 0x20, 0x62, 0x00, 0xFF, 0x0A }, e.Arguments[1], "argument bytes");
                    object[] values = (object[])e.Value;
                    Check.Equal("a b\0\u00ff\n", (string)values[1], "Value is the Latin-1 string of the bytes");
                    Check.Equal((long)e.MessageBytes.Length, e.MessageSize, "MessageSize");
                }
            }));

            return new TestSuiteDescriptor(SuiteId, "RESP request framing (Redis vectors)", cases);
        }

        #endregion


        #region Private-Methods

        private static void EnsureVectors()
        {
            if (_OpenPayloads != null) return;
            _OpenPayloads = new List<string>();
            _AllSteps = new List<WireStep>();
            _Collecting = true;
            try
            {
                Build();
            }
            finally
            {
                _Collecting = false;
            }
        }

        private static TestCaseDescriptor Case(string id, string name, WireStep[] steps)
        {
            int number = Int32.Parse(id.Substring(id.Length - 2));
            if (_Collecting)
            {
                foreach (WireStep step in steps)
                {
                    if (number <= 12 && !step.ExpectClose && step.Probe) _OpenPayloads.Add(String.Join("", step.Writes));
                    _AllSteps.Add(step);
                }
            }

            return Cases.Async(SuiteId, id, id + ": " + name, async ct =>
            {
                bool redis = RedisReference.IsAvailable();
                using (CommandHost host = await CommandHost.StartAsync())
                {
                    for (int i = 0; i < steps.Length; i++)
                    {
                        WireStep step = steps[i];
                        string label = id + " step " + (i + 1) + " " + WireRunner.Describe(step);
                        if (redis) await WireRunner.RunStepAsync(RedisReference.Endpoint, step, "Redis " + label, ct).ConfigureAwait(false);

                        int errorsBefore = host.ProtocolErrors.Count;
                        await WireRunner.RunStepAsync(host.Endpoint, step, "library " + label, ct).ConfigureAwait(false);
                        CheckProtocolError(host, errorsBefore, step, label);
                    }

                    Check.Equal(0, host.Errors.Count, id + ": no ErrorOccurred");
                }
            });
        }

        private static void CheckProtocolError(CommandHost host, int before, WireStep step, string label)
        {
            List<RespProtocolErrorEventArgs> raised = host.ProtocolErrors.Skip(before).ToList();
            if (!step.ExpectClose)
            {
                Check.Equal(0, raised.Count, label + ": no ProtocolError");
                return;
            }

            Check.Equal(1, raised.Count, label + ": exactly one ProtocolError");
            RespProtocolErrorEventArgs e = raised[0];
            int at = step.Expected.IndexOf("-ERR ", StringComparison.Ordinal);
            if (at < 0)
            {
                Check.Equal(RespProtocolErrorEnum.SecurityWarning, e.Kind, label + ": kind");
                Check.Null(e.Message, label + ": no message");
                Check.Equal(0, e.Reply.Length, label + ": no reply");
            }
            else
            {
                string reply = step.Expected.Substring(at);
                Check.Equal(reply, Encoding.Latin1.GetString(e.Reply), label + ": Reply");
                Check.Equal(reply.Substring(5, reply.Length - 7), e.Message, label + ": Message");
                Check.NotEqual(RespProtocolErrorEnum.None, e.Kind, label + ": kind");
            }
        }

        #endregion

    }
}
