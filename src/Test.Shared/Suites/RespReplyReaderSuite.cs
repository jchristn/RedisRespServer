namespace Test.Shared.Suites
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.Text;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// <see cref="RespReplyReader"/> (0.5.0): Redis 8.12.1 frames for every type in both protocols, round trips through
    /// <see cref="RespReplyBuffer"/>, the token walk, streamed values, push and attributes, incremental and sequence
    /// input, limits, malformed input, a fuzz test, and no allocation in token mode (Release only).
    /// </summary>
    public static class RespReplyReaderSuite
    {

        #region Private-Members

        private const string SuiteId = "RespReplyReader";

#if DEBUG
        private const bool Release = false;
#else
        private const bool Release = true;
#endif

        private static readonly byte[] _Interesting = Encoding.ASCII.GetBytes("\r\n\r\n*$%~|>_#,(=!:+-;.?019");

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
                Cases.Sync(SuiteId, "redis-resp3", "Redis 8's RESP3 frames (DEBUG PROTOCOL, HELLO 3, Lua) read as the right trees", () =>
                {
                    Check.Equal("\"Hello World\"", Read("$11\r\nHello World\r\n").ToString());
                    Check.Equal(":12345", Read(":12345\r\n").ToString());
                    RespReplyValue d = Read(",3.141\r\n");
                    Check.Equal(RespDataType.Double, d.Type);
                    Check.Equal(3.141, d.Double);
                    RespReplyValue big = Read("(1234567999999999999999999999999999999\r\n");
                    Check.Equal(RespDataType.BigNumber, big.Type);
                    Check.Equal("1234567999999999999999999999999999999", big.Text);
                    RespReplyValue nul = Read("_\r\n");
                    Check.True(nul.IsNull && nul.Type == RespDataType.Null, "RESP3 null");
                    Check.Equal("[:0,:1,:2]", Read("*3\r\n:0\r\n:1\r\n:2\r\n").ToString());
                    Check.Equal("~:0,:1,:2~", Read("~3\r\n:0\r\n:1\r\n:2\r\n").ToString());
                    Check.Equal("{:0:#f,:1:#t,:2:#f}", Read("%3\r\n:0\r\n#f\r\n:1\r\n#t\r\n:2\r\n#f\r\n").ToString());
                    RespReplyValue attributed = Read("|1\r\n$14\r\nkey-popularity\r\n*2\r\n$7\r\nkey:123\r\n:90\r\n$39\r\nSome real reply following the attribute\r\n");
                    Check.Equal(RespDataType.BulkString, attributed.Type);
                    Check.Equal("Some real reply following the attribute", attributed.Text);
                    Check.Equal("|\"key-popularity\":[\"key:123\",:90]|", attributed.Attributes.ToString());
                    RespReplyValue push = Read(">2\r\n$16\r\nserver-cpu-usage\r\n:42\r\n");
                    Check.Equal(">\"server-cpu-usage\",:42>", push.ToString());
                    RespReplyValue verbatim = Read("=29\r\ntxt:This is a verbatim\nstring\r\n");
                    Check.Equal("txt", verbatim.Format);
                    Check.Equal("This is a verbatim\nstring", verbatim.Text);
                    Check.True(Read("#t\r\n").Boolean, "true");
                    Check.False(Read("#f\r\n").Boolean, "false");
                    Check.Equal(Double.NegativeInfinity, Read(",-inf\r\n").Double);
                    Check.True(Double.IsNaN(Read(",nan\r\n").Double), "nan");
                    Check.Equal("-0", Read(",-0\r\n").Text);
                    Check.Equal(1e23, Read(",99999999999999990000000\r\n").Double);
                    RespReplyValue hello = Read("%7\r\n$6\r\nserver\r\n$5\r\nredis\r\n$7\r\nversion\r\n$6\r\n8.12.1\r\n$5\r\nproto\r\n:3\r\n$2\r\nid\r\n:63\r\n"
                        + "$4\r\nmode\r\n$10\r\nstandalone\r\n$4\r\nrole\r\n$6\r\nmaster\r\n$7\r\nmodules\r\n*0\r\n");
                    Check.Equal(RespDataType.Map, hello.Type);
                    Check.Equal(14, hello.Elements.Count);
                    Check.Equal("8.12.1", hello.Elements[3].Text);
                    Check.Equal(0, hello.Elements[13].Elements.Count, "modules");
                    Check.Equal("!SYNTAX invalid", Read("!14\r\nSYNTAX invalid\r\n").ToString());
                }),

                Cases.Sync(SuiteId, "redis-resp2", "Redis 8's RESP2 frames read as the right trees", () =>
                {
                    Check.Equal("+OK", Read("+OK\r\n").ToString());
                    Check.Equal("-ERR RESP2 is not supported by this command", Read("-ERR RESP2 is not supported by this command\r\n").ToString());
                    Check.Equal("\"3.141\"", Read("$5\r\n3.141\r\n").ToString());
                    RespReplyValue nullBulk = Read("$-1\r\n");
                    Check.True(nullBulk.IsNull && nullBulk.Type == RespDataType.BulkString, "null bulk");
                    RespReplyValue nullArray = Read("*-1\r\n");
                    Check.True(nullArray.IsNull && nullArray.Type == RespDataType.Array && nullArray.Elements == null, "null array");
                    Check.Equal("[:0,:0,:1,:1,:2,:0]", Read("*6\r\n:0\r\n:0\r\n:1\r\n:1\r\n:2\r\n:0\r\n").ToString());
                    Check.Equal("\"This is a verbatim\nstring\"", Read("$25\r\nThis is a verbatim\nstring\r\n").ToString());
                    Check.Equal("\"\"", Read("$0\r\n\r\n").ToString());
                    Check.Equal(":-9223372036854775808", Read(":-9223372036854775808\r\n").ToString());
                    Check.Equal("[]", Read("*0\r\n").ToString());
                }),

                Cases.Sync(SuiteId, "round-trip", "Every frame the writer produces reads back and re-encodes to the same bytes, in both protocols", () =>
                {
                    foreach (RespVersionEnum protocol in new RespVersionEnum[] { RespVersionEnum.RESP2, RespVersionEnum.RESP3 })
                    {
                        using (RespReplyBuffer buffer = new RespReplyBuffer())
                        {
                            buffer.Protocol = protocol;
                            buffer.AppendSimpleString("OK");
                            buffer.AppendError("ERR no");
                            buffer.AppendInteger(-7);
                            buffer.AppendBulk(Encoding.UTF8.GetBytes("bulk\r\nwith crlf"));
                            buffer.AppendNullBulk();
                            buffer.AppendArrayHeader(-1);
                            buffer.AppendNull();
                            buffer.AppendNullArray();
                            buffer.AppendDouble(1.5);
                            buffer.AppendDouble(Double.NegativeInfinity);
                            buffer.AppendDouble(1e-7);
                            buffer.AppendBoolean(true);
                            buffer.AppendBigNumber("-3492890328409238509324850943850943825024385"u8);
                            buffer.AppendVerbatim("mkd"u8, "# title"u8);
                            buffer.AppendMapHeader(2);
                            buffer.AppendBulk("a"u8);
                            buffer.AppendSetHeader(2);
                            buffer.AppendInteger(1);
                            buffer.AppendBoolean(false);
                            buffer.AppendBulk("b"u8);
                            buffer.AppendPushHeader(1);
                            buffer.AppendDouble(0.1);
                            if (buffer.AppendAttributeHeader(1))
                            {
                                buffer.AppendSimpleString("ttl");
                                buffer.AppendInteger(10);
                            }

                            buffer.AppendArrayHeader(0);
                            RoundTripAll(buffer.WrittenSpan.ToArray(), protocol.ToString());
                        }
                    }

                    Random random = new Random(17);
                    for (int i = 0; i < 2000; i++)
                    {
                        RespVersionEnum protocol = (i & 1) == 0 ? RespVersionEnum.RESP3 : RespVersionEnum.RESP2;
                        byte[] frame = RandomFrame(random, protocol, false);
                        RoundTripAll(frame, "random " + i + " " + protocol);
                    }
                }),

                Cases.Sync(SuiteId, "tokens", "The token walk gives types, depths, values, and frames that can be forwarded", () =>
                {
                    byte[] frame = Ascii("*4\r\n$3\r\nfoo\r\n%1\r\n+k\r\n:5\r\n_\r\n=8\r\ntxt:abcd\r\n");
                    RespReplyReader reader = new RespReplyReader();
                    Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(frame, out int consumed));
                    Check.Equal(frame.Length, consumed);
                    ReadOnlySpan<RespReplyToken> tokens = reader.Tokens;
                    Check.Equal(7, tokens.Length);
                    Check.Equal(0, reader.ReplyIndex);
                    Check.Equal(RespDataType.Array, reader.ReplyType);
                    Check.Equal(RespDataType.Array, tokens[0].Type);
                    Check.Equal(4, tokens[0].Count);
                    Check.Equal(frame.Length, tokens[0].FrameLength);
                    Check.Equal("foo", Slice(frame, tokens[1].ValueOffset, tokens[1].ValueLength));
                    Check.Equal(1, tokens[1].Depth);
                    Check.Equal(RespDataType.Map, tokens[2].Type);
                    Check.Equal("%1\r\n+k\r\n:5\r\n", Slice(frame, tokens[2].FrameOffset, tokens[2].FrameLength));
                    Check.Equal("k", Slice(frame, tokens[3].ValueOffset, tokens[3].ValueLength));
                    Check.Equal(2, tokens[3].Depth);
                    Check.Equal(5L, tokens[4].Integer);
                    Check.True(tokens[5].IsNull, "RESP3 null");
                    Check.Equal(0, tokens[5].ValueLength);
                    Check.Equal("abcd", Slice(frame, tokens[6].ValueOffset, tokens[6].ValueLength));
                    Check.Equal("txt", Slice(frame, tokens[6].ValueOffset - 4, 3));
                    Check.True(tokens[0].IsAggregate && !tokens[1].IsAggregate, "IsAggregate");
                    Check.False(reader.IsPush);
                    Check.False(reader.HasAttributes);
                    Check.True(tokens[0].ToString().StartsWith("Array"), "ToString");
                }),

                Cases.Sync(SuiteId, "streamed", "Streamed strings and aggregates ($? with ; chunks, *? %? ~? >? with .) read and join", () =>
                {
                    RespReplyValue s = Read("$?\r\n;4\r\nHell\r\n;5\r\no wor\r\n;1\r\nd\r\n;0\r\n");
                    Check.Equal(RespDataType.BulkString, s.Type);
                    Check.True(s.IsStreamed, "streamed string");
                    Check.Equal("Hello word", s.Text);
                    Check.Equal("\"\"", Read("$?\r\n;0\r\n").ToString(), "empty streamed string");
                    Check.Equal("[:1,:2,\"ab\"]", Read("*?\r\n:1\r\n:2\r\n$?\r\n;2\r\nab\r\n;0\r\n.\r\n").ToString());
                    Check.Equal("{+a::1,+b:[:2]}", Read("%?\r\n+a\r\n:1\r\n+b\r\n*?\r\n:2\r\n.\r\n.\r\n").ToString());
                    Check.Equal("~:1~", Read("~?\r\n:1\r\n.\r\n").ToString());
                    Check.Equal("[]", Read("*?\r\n.\r\n").ToString());

                    byte[] frame = Ascii("*?\r\n$?\r\n;3\r\nabc\r\n;0\r\n|1\r\n+k\r\n+v\r\n:9\r\n.\r\n");
                    RespReplyReader reader = new RespReplyReader();
                    Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(frame, out int consumed));
                    Check.Equal(frame.Length, consumed);
                    ReadOnlySpan<RespReplyToken> tokens = reader.Tokens;
                    Check.True(tokens[0].IsStreamed, "streamed array");
                    Check.Equal(2, tokens[0].Count, "elements found, attribute not counted");
                    Check.Equal(frame.Length, tokens[0].FrameLength);
                    Check.True(tokens[1].IsStreamed && tokens[1].Count == 1 && tokens[1].ValueLength == 3, "streamed string token");
                    Check.True(tokens[2].IsChunk && tokens[2].Depth == 2, "chunk token");
                    Check.Equal("abc", Slice(frame, tokens[2].ValueOffset, tokens[2].ValueLength));
                    Check.Equal("$?\r\n;3\r\nabc\r\n;0\r\n", Slice(frame, tokens[1].FrameOffset, tokens[1].FrameLength));
                    Check.Equal(RespDataType.Attribute, tokens[3].Type);
                    Check.True(reader.HasAttributes, "nested attribute");
                }),

                Cases.Sync(SuiteId, "push-and-pipeline", "A push is flagged; replies in one buffer are read one at a time", () =>
                {
                    byte[] data = Ascii(">3\r\n$7\r\nmessage\r\n$2\r\nch\r\n$2\r\nhi\r\n+OK\r\n|1\r\n+a\r\n+b\r\n>1\r\n:1\r\n:5\r\n");
                    RespReplyReader reader = new RespReplyReader();
                    int offset = 0;
                    Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(data.AsSpan(offset), out RespReplyValue first, out int consumed));
                    Check.True(reader.IsPush, "push flagged");
                    Check.Equal(">\"message\",\"ch\",\"hi\">", first.ToString());
                    offset += consumed;
                    Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(data.AsSpan(offset), out RespReplyValue second, out consumed));
                    Check.False(reader.IsPush, "reply not flagged");
                    Check.Equal("+OK", second.ToString());
                    offset += consumed;
                    Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(data.AsSpan(offset), out RespReplyValue third, out consumed));
                    Check.True(reader.IsPush, "push after an attribute");
                    Check.True(reader.HasAttributes);
                    Check.Equal(3, reader.ReplyIndex, "reply after the attribute's tokens");
                    Check.Equal("|+a:+b| >:1>", third.ToString());
                    offset += consumed;
                    Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(data.AsSpan(offset), out consumed));
                    offset += consumed;
                    Check.Equal(data.Length, offset);
                    Check.Equal(RespReplyStatusEnum.Incomplete, reader.TryRead(ReadOnlySpan<byte>.Empty, out consumed));
                    Check.Equal(0, consumed);
                }),

                Cases.Sync(SuiteId, "incremental", "Fed one byte more at a time, the reader resumes and gives the same reply; other bytes start over", () =>
                {
                    Random random = new Random(5);
                    for (int i = 0; i < 300; i++)
                    {
                        byte[] frame = RandomFrame(random, RespVersionEnum.RESP3, true);
                        string expected = TokensText(frame);
                        RespReplyReader reader = new RespReplyReader();
                        for (int length = 0; length < frame.Length; length++)
                        {
                            RespReplyStatusEnum partial = reader.TryRead(frame.AsSpan(0, length), out int none);
                            Check.Equal(RespReplyStatusEnum.Incomplete, partial, "prefix " + length + " of " + Show(frame));
                            Check.Equal(0, none);
                        }

                        Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(frame, out RespReplyValue value, out int consumed));
                        Check.Equal(frame.Length, consumed);
                        Check.Equal(expected, Describe(reader.Tokens));
                        Check.NotNull(value);
                    }

                    RespReplyReader restart = new RespReplyReader();
                    Check.Equal(RespReplyStatusEnum.Incomplete, restart.TryRead(Ascii("*2\r\n:1\r\n"), out int c1));
                    Check.True(restart.InReply, "partly read");
                    Check.Equal(RespReplyStatusEnum.Complete, restart.TryRead(Ascii("+OK\r\n"), out RespReplyValue ok, out int c2), "a shorter buffer starts over");
                    Check.Equal("+OK", ok.ToString());
                    Check.Equal(RespReplyStatusEnum.Incomplete, restart.TryRead(Ascii("*2\r\n:1\r\n"), out c1));
                    restart.Reset();
                    Check.False(restart.InReply, "Reset drops the partial reply");
                    Check.Equal(RespReplyStatusEnum.Complete, restart.TryRead(Ascii(":1\r\n:2\r\n"), out RespReplyValue one, out c2));
                    Check.Equal(":1", one.ToString());
                    Check.Equal(4, c2);
                }),

                Cases.Sync(SuiteId, "sequence", "A multi-segment sequence cut anywhere reads the same as one span", () =>
                {
                    Random random = new Random(7);
                    for (int i = 0; i < 200; i++)
                    {
                        byte[] frame = RandomFrame(random, RespVersionEnum.RESP3, true);
                        string expectedTokens = TokensText(frame);
                        string expectedTree = ReadBytes(frame).ToString();
                        for (int c = 0; c < 6; c++)
                        {
                            int a = random.Next(frame.Length + 1);
                            int b = random.Next(frame.Length + 1);
                            int x = random.Next(frame.Length + 1);
                            int[] cuts = new int[] { a, b, x };
                            Array.Sort(cuts);
                            ReadOnlySequence<byte> sequence = TestSequenceSegment.Split(frame, cuts);
                            RespReplyReader reader = new RespReplyReader();
                            Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(sequence, out int consumed));
                            Check.Equal(frame.Length, consumed);
                            Check.Equal(expectedTokens, Describe(reader.Tokens));
                            Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(sequence, out RespReplyValue tree, out consumed));
                            Check.Equal(expectedTree, tree.ToString());
                            Check.Equal(RespReplyStatusEnum.Incomplete, new RespReplyReader().TryRead(sequence.Slice(0, frame.Length - 1), out consumed), "truncated sequence");
                        }
                    }
                }),

                Cases.Sync(SuiteId, "limits", "Depth, element, bulk, and line limits each give their own error, and their exact values pass", () =>
                {
                    RespReplyReader reader = new RespReplyReader();
                    reader.MaxDepth = 2;
                    Expect(reader, "*1\r\n*1\r\n:1\r\n", RespReplyErrorEnum.None);
                    Expect(reader, "*1\r\n*1\r\n*1\r\n:1\r\n", RespReplyErrorEnum.DepthExceeded);
                    Expect(reader, "*1\r\n%1\r\n~0\r\n:1\r\n", RespReplyErrorEnum.DepthExceeded);
                    reader.MaxDepth = 0;
                    Expect(reader, ":1\r\n", RespReplyErrorEnum.None);
                    Expect(reader, "*0\r\n", RespReplyErrorEnum.DepthExceeded);
                    reader.MaxDepth = RespReplyReader.DefaultMaxDepth;

                    reader.MaxElements = 4;
                    Expect(reader, "*4\r\n:1\r\n:1\r\n:1\r\n:1\r\n", RespReplyErrorEnum.None);
                    Expect(reader, "*5\r\n", RespReplyErrorEnum.TooManyElements);
                    Expect(reader, "%2\r\n:1\r\n:1\r\n:1\r\n:1\r\n", RespReplyErrorEnum.None);
                    Expect(reader, "%3\r\n", RespReplyErrorEnum.TooManyElements);
                    Expect(reader, "*?\r\n:1\r\n:1\r\n:1\r\n:1\r\n:1\r\n.\r\n", RespReplyErrorEnum.TooManyElements);
                    Expect(reader, "$?\r\n;1\r\na\r\n;1\r\na\r\n;1\r\na\r\n;1\r\na\r\n;1\r\na\r\n;0\r\n", RespReplyErrorEnum.TooManyElements);
                    reader.MaxElements = RespReplyReader.DefaultMaxElements;

                    reader.MaxBulkLength = 5;
                    Expect(reader, "$5\r\nhello\r\n", RespReplyErrorEnum.None);
                    Expect(reader, "$6\r\n", RespReplyErrorEnum.BulkTooLarge);
                    Expect(reader, "!6\r\n", RespReplyErrorEnum.BulkTooLarge);
                    Expect(reader, "=10\r\n", RespReplyErrorEnum.BulkTooLarge);
                    Expect(reader, "$?\r\n;3\r\nabc\r\n;3\r\n", RespReplyErrorEnum.BulkTooLarge);
                    reader.MaxBulkLength = RespReplyReader.DefaultMaxBulkLength;

                    reader.MaxLineLength = 32;
                    Expect(reader, "+" + new string('x', 32) + "\r\n", RespReplyErrorEnum.None);
                    Expect(reader, "+" + new string('x', 33) + "\r\n", RespReplyErrorEnum.LineTooLong);
                    Expect(reader, "+" + new string('x', 40), RespReplyErrorEnum.LineTooLong);
                    Check.Equal(RespReplyStatusEnum.Incomplete, reader.TryRead(Ascii("+" + new string('x', 30)), out int consumed), "short partial line");

                    Check.Throws<ArgumentOutOfRangeException>(() => reader.MaxDepth = -1);
                    Check.Throws<ArgumentOutOfRangeException>(() => reader.MaxDepth = RespReplyReader.MaxDepthLimit + 1);
                    Check.Throws<ArgumentOutOfRangeException>(() => reader.MaxElements = -1);
                    Check.Throws<ArgumentOutOfRangeException>(() => reader.MaxBulkLength = -1);
                    Check.Throws<ArgumentOutOfRangeException>(() => reader.MaxLineLength = 31);
                }),

                Cases.Sync(SuiteId, "malformed", "Malformed replies give the documented error, with the offset where it was found", () =>
                {
                    RespReplyReader reader = new RespReplyReader();
                    Expect(reader, "?\r\n", RespReplyErrorEnum.InvalidPrefix);
                    Expect(reader, "*1\r\n\r\n", RespReplyErrorEnum.InvalidPrefix);
                    Check.Equal(4, reader.ErrorOffset, "offset of the bad prefix");
                    Expect(reader, "+OK\n", RespReplyErrorEnum.InvalidLine);
                    Expect(reader, "+O\rK\r\n", RespReplyErrorEnum.InvalidLine);
                    Expect(reader, ":abc\r\n", RespReplyErrorEnum.InvalidInteger);
                    Expect(reader, ":01\r\n", RespReplyErrorEnum.InvalidInteger);
                    Expect(reader, ":99999999999999999999\r\n", RespReplyErrorEnum.InvalidInteger);
                    Expect(reader, ",1.5x\r\n", RespReplyErrorEnum.InvalidDouble);
                    Expect(reader, ",Infinity\r\n", RespReplyErrorEnum.InvalidDouble);
                    Expect(reader, ",\r\n", RespReplyErrorEnum.InvalidDouble);
                    Expect(reader, "#x\r\n", RespReplyErrorEnum.InvalidBoolean);
                    Expect(reader, "#tt\r\n", RespReplyErrorEnum.InvalidBoolean);
                    Expect(reader, "_x\r\n", RespReplyErrorEnum.InvalidNull);
                    Expect(reader, "(12a\r\n", RespReplyErrorEnum.InvalidBigNumber);
                    Expect(reader, "(-\r\n", RespReplyErrorEnum.InvalidBigNumber);
                    Expect(reader, "$-2\r\n", RespReplyErrorEnum.InvalidLength);
                    Expect(reader, "$abc\r\n", RespReplyErrorEnum.InvalidLength);
                    Expect(reader, "!-1\r\n", RespReplyErrorEnum.InvalidLength);
                    Expect(reader, "%-1\r\n", RespReplyErrorEnum.InvalidLength);
                    Expect(reader, "*-2\r\n", RespReplyErrorEnum.InvalidLength);
                    Expect(reader, "$?x\r\n", RespReplyErrorEnum.InvalidLength);
                    Expect(reader, "$3\r\nfooXX", RespReplyErrorEnum.MissingTerminator);
                    Check.Equal(7, reader.ErrorOffset, "offset of the missing CRLF");
                    Expect(reader, "=3\r\ntxt\r\n", RespReplyErrorEnum.InvalidVerbatim);
                    Expect(reader, "=5\r\ntxtx:\r\n", RespReplyErrorEnum.InvalidVerbatim);
                    Expect(reader, ";3\r\nabc\r\n", RespReplyErrorEnum.InvalidStream);
                    Expect(reader, ".\r\n", RespReplyErrorEnum.InvalidStream);
                    Expect(reader, "*1\r\n.\r\n", RespReplyErrorEnum.InvalidStream);
                    Expect(reader, "$?\r\n:1\r\n", RespReplyErrorEnum.InvalidStream);
                    Expect(reader, "$?\r\n;-1\r\n", RespReplyErrorEnum.InvalidLength);
                    Expect(reader, "%?\r\n:1\r\n.\r\n", RespReplyErrorEnum.InvalidStream);
                    Expect(reader, "*?\r\n|1\r\n:1\r\n:2\r\n.\r\n", RespReplyErrorEnum.InvalidStream);
                    Expect(reader, "*?\r\n.x\r\n", RespReplyErrorEnum.InvalidStream);
                    Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(Ascii("+fine\r\n"), out int consumed), "usable after an error");
                    Check.Equal(RespReplyErrorEnum.None, reader.Error);
                }),

                Cases.Sync(SuiteId, "fuzz", "Truncated and corrupted frames never throw or over-read; every truncation is Incomplete", () =>
                {
                    Random random = new Random(23);
                    RespReplyReader reader = new RespReplyReader();
                    int errors = 0;
                    int completes = 0;
                    for (int i = 0; i < 4000; i++)
                    {
                        byte[] frame = RandomFrame(random, (i & 1) == 0 ? RespVersionEnum.RESP3 : RespVersionEnum.RESP2, true);

                        // Truncation: always Incomplete, consumed 0. The bytes after the cut are in the array, so an
                        // over-read would see them; the span forbids it, and an exception fails the test.
                        for (int t = 0; t < 8; t++)
                        {
                            int cut = random.Next(frame.Length);
                            reader.Reset();
                            RespReplyStatusEnum status = Guard(() => reader.TryRead(frame.AsSpan(0, cut), out int c) == RespReplyStatusEnum.Incomplete && c == 0 ? RespReplyStatusEnum.Incomplete : RespReplyStatusEnum.Error, frame, cut);
                            Check.Equal(RespReplyStatusEnum.Incomplete, status, "truncated at " + cut + ": " + Show(frame));
                        }

                        // Corruption: any status, but no exception, and consumed within the buffer.
                        for (int t = 0; t < 8; t++)
                        {
                            byte[] bad = (byte[])frame.Clone();
                            int edits = 1 + random.Next(3);
                            for (int e = 0; e < edits; e++)
                            {
                                bad[random.Next(bad.Length)] = random.Next(3) == 0 ? (byte)random.Next(256) : _Interesting[random.Next(_Interesting.Length)];
                            }

                            int length = random.Next(4) == 0 ? random.Next(bad.Length + 1) : bad.Length;
                            reader.Reset();
                            RespReplyStatusEnum status = Guard(() =>
                            {
                                RespReplyStatusEnum s = reader.TryRead(bad.AsSpan(0, length), out RespReplyValue tree, out int c);
                                if (c < 0 || c > length) Check.Fail("consumed " + c + " of " + length);
                                if (s == RespReplyStatusEnum.Complete && (tree == null || c == 0)) Check.Fail("complete without a reply");
                                if (s != RespReplyStatusEnum.Complete && c != 0) Check.Fail("consumed without a reply");
                                if (s == RespReplyStatusEnum.Error && reader.Error == RespReplyErrorEnum.None) Check.Fail("error without a kind");
                                if (s == RespReplyStatusEnum.Complete)
                                {
                                    ReadOnlySpan<RespReplyToken> tokens = reader.Tokens;
                                    for (int k = 0; k < tokens.Length; k++)
                                    {
                                        RespReplyToken token = tokens[k];
                                        if (token.FrameOffset < 0 || token.FrameOffset + token.FrameLength > c) Check.Fail("frame outside the reply");
                                        if (token.ValueOffset < 0 || token.ValueOffset + token.ValueLength > c) Check.Fail("value outside the reply");
                                    }
                                }

                                return s;
                            }, bad, length);
                            if (status == RespReplyStatusEnum.Error) errors++;
                            if (status == RespReplyStatusEnum.Complete) completes++;

                            if ((t & 3) == 0 && length > 2)
                            {
                                int a = random.Next(length);
                                int b = random.Next(length);
                                ReadOnlySequence<byte> sequence = TestSequenceSegment.Split(bad.AsSpan(0, length).ToArray(), Math.Min(a, b), Math.Max(a, b));
                                reader.Reset();
                                Guard(() => reader.TryRead(sequence, out RespReplyValue tree, out int c), bad, length);
                            }
                        }
                    }

                    Console.WriteLine("    fuzz: " + errors + " errors, " + completes + " still complete");
                    Check.True(errors > 1000, "corruption is detected");
                }),

                Cases.Sync(SuiteId, "token-allocation", "Reading replies in token mode allocates nothing after warm-up (Release)", () =>
                {
                    Random random = new Random(31);
                    List<byte[]> corpus = new List<byte[]>();
                    for (int i = 0; i < 200; i++) corpus.Add(RandomFrame(random, (i & 1) == 0 ? RespVersionEnum.RESP3 : RespVersionEnum.RESP2, true));
                    List<ReadOnlySequence<byte>> sequences = new List<ReadOnlySequence<byte>>();
                    foreach (byte[] frame in corpus) sequences.Add(TestSequenceSegment.Split(frame, frame.Length / 3, frame.Length / 2));

                    RespReplyReader reader = new RespReplyReader();
                    long total = 0;
                    for (int pass = 0; pass < 2; pass++)
                    {
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        for (int r = 0; r < 20; r++)
                        {
                            for (int i = 0; i < corpus.Count; i++)
                            {
                                reader.TryRead(corpus[i], out int consumed);
                                total += consumed;
                                reader.TryRead(sequences[i], out consumed);
                                total += consumed;
                                reader.TryRead(corpus[i].AsSpan(0, corpus[i].Length - 1), out consumed);
                                reader.Reset();
                            }
                        }

                        long after = GC.GetAllocatedBytesForCurrentThread();
                        if (pass == 1)
                        {
                            Console.WriteLine("    token mode, 12000 reads: " + (after - before) + " bytes allocated");
                            if (Release) Check.Equal(0L, after - before, "bytes allocated");
                        }
                    }

                    Check.True(total > 0);
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP reply reader", cases);
        }

        #endregion


        #region Private-Methods

        private static byte[] Ascii(string text)
        {
            return Encoding.Latin1.GetBytes(text);
        }

        private static string Slice(byte[] frame, int offset, int length)
        {
            return Encoding.Latin1.GetString(frame, offset, length);
        }

        private static string Show(byte[] frame)
        {
            return Encoding.Latin1.GetString(frame).Replace("\r", "\\r").Replace("\n", "\\n");
        }

        private static RespReplyValue Read(string frame)
        {
            return ReadBytes(Ascii(frame));
        }

        private static RespReplyValue ReadBytes(byte[] frame)
        {
            RespReplyReader reader = new RespReplyReader();
            RespReplyStatusEnum status = reader.TryRead(frame, out RespReplyValue value, out int consumed);
            Check.Equal(RespReplyStatusEnum.Complete, status, Show(frame) + " " + reader.Error);
            Check.Equal(frame.Length, consumed, Show(frame));
            return value;
        }

        private static void Expect(RespReplyReader reader, string frame, RespReplyErrorEnum error)
        {
            reader.Reset();
            RespReplyStatusEnum status = reader.TryRead(Ascii(frame), out int consumed);
            string label = frame.Replace("\r", "\\r").Replace("\n", "\\n");
            if (error == RespReplyErrorEnum.None)
            {
                Check.Equal(RespReplyStatusEnum.Complete, status, label + " " + reader.Error);
                Check.Equal(frame.Length, consumed, label);
            }
            else
            {
                Check.Equal(RespReplyStatusEnum.Error, status, label);
                Check.Equal(error, reader.Error, label);
                Check.Equal(0, consumed, label);
                Check.True(reader.ErrorOffset >= 0, "error offset");
            }
        }

        private static RespReplyStatusEnum Guard(Func<RespReplyStatusEnum> read, byte[] frame, int length)
        {
            try
            {
                return read();
            }
            catch (TestAssertionException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new TestAssertionException("The reader threw " + ex.GetType().Name + " on " + length + " bytes of " + Show(frame) + ": " + ex.Message);
            }
        }

        private static string TokensText(byte[] frame)
        {
            RespReplyReader reader = new RespReplyReader();
            Check.Equal(RespReplyStatusEnum.Complete, reader.TryRead(frame, out int consumed), Show(frame) + " " + reader.Error);
            Check.Equal(frame.Length, consumed);
            return Describe(reader.Tokens);
        }

        private static string Describe(ReadOnlySpan<RespReplyToken> tokens)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < tokens.Length; i++) sb.Append(tokens[i].ToString()).Append(" int ").Append(tokens[i].Integer).Append('\n');
            return sb.ToString();
        }

        private static void RoundTripAll(byte[] data, string label)
        {
            RespReplyReader reader = new RespReplyReader();
            int offset = 0;
            using (RespReplyBuffer again = new RespReplyBuffer())
            {
                again.Protocol = RespVersionEnum.RESP3;
                while (offset < data.Length)
                {
                    RespReplyStatusEnum status = reader.TryRead(data.AsSpan(offset), out RespReplyValue value, out int consumed);
                    Check.Equal(RespReplyStatusEnum.Complete, status, label + " at " + offset + " " + reader.Error);
                    Encode(value, again);
                    offset += consumed;
                }

                Check.Equal(Show(data), Show(again.WrittenSpan.ToArray()), label);
            }
        }

        private static void Encode(RespReplyValue value, RespReplyBuffer buffer)
        {
            if (value.Attributes != null)
            {
                buffer.AppendAttributeHeader(value.Attributes.Elements.Count / 2);
                foreach (RespReplyValue element in value.Attributes.Elements) Encode(element, buffer);
            }

            switch (value.Type)
            {
                case RespDataType.SimpleString: buffer.AppendSimpleString(value.Bytes); return;
                case RespDataType.Error: buffer.AppendError(value.Bytes); return;
                case RespDataType.Integer: buffer.AppendInteger(value.Integer); return;
                case RespDataType.Double: buffer.AppendDouble(value.Double); return;
                case RespDataType.Boolean: buffer.AppendBoolean(value.Boolean); return;
                case RespDataType.BigNumber: buffer.AppendBigNumber(value.Bytes); return;
                case RespDataType.VerbatimString: buffer.AppendVerbatim(Encoding.ASCII.GetBytes(value.Format), value.Bytes); return;
                case RespDataType.Null: buffer.AppendNull(); return;
                case RespDataType.BlobError:
                    buffer.AppendRaw(Encoding.ASCII.GetBytes("!" + value.Bytes.Length + "\r\n"));
                    buffer.AppendRaw(value.Bytes);
                    buffer.AppendRaw("\r\n"u8);
                    return;
                case RespDataType.BulkString:
                    if (value.IsNull) buffer.AppendNullBulk();
                    else buffer.AppendBulk(value.Bytes);
                    return;
            }

            if (value.IsNull)
            {
                buffer.AppendArrayHeader(-1);
                return;
            }

            switch (value.Type)
            {
                case RespDataType.Array: buffer.AppendArrayHeader(value.Elements.Count); break;
                case RespDataType.Map: buffer.AppendMapHeader(value.Elements.Count / 2); break;
                case RespDataType.Set: buffer.AppendSetHeader(value.Elements.Count); break;
                case RespDataType.Push: buffer.AppendPushHeader(value.Elements.Count); break;
            }

            foreach (RespReplyValue element in value.Elements) Encode(element, buffer);
        }

        private static byte[] RandomFrame(Random random, RespVersionEnum protocol, bool streamed)
        {
            using (RespReplyBuffer buffer = new RespReplyBuffer())
            {
                buffer.Protocol = protocol;
                WriteRandom(buffer, random, 0, streamed && protocol == RespVersionEnum.RESP3);
                return buffer.WrittenSpan.ToArray();
            }
        }

        private static void WriteRandom(RespReplyBuffer buffer, Random random, int depth, bool streamed)
        {
            if (random.Next(8) == 0 && buffer.AppendAttributeHeader(1))
            {
                buffer.AppendSimpleString("key");
                WriteRandom(buffer, random, depth + 1, streamed);
            }

            int kind = random.Next(depth > 3 ? 13 : 21);
            switch (kind)
            {
                case 0: buffer.AppendSimpleString(RandomText(random, false)); return;
                case 1: buffer.AppendError("ERR " + RandomText(random, false)); return;
                case 2: buffer.AppendInteger(random.NextInt64(Int64.MinValue, Int64.MaxValue) >> random.Next(64)); return;
                case 3: buffer.AppendBulk(Encoding.UTF8.GetBytes(RandomText(random, true))); return;
                case 4: buffer.AppendNullBulk(); return;
                case 5: buffer.AppendNull(); return;
                case 6: buffer.AppendDouble(random.Next(5) == 0 ? Double.NaN : (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-40, 40))); return;
                case 7: buffer.AppendBoolean(random.Next(2) == 0); return;
                case 8: buffer.AppendBigNumber(Encoding.ASCII.GetBytes((random.Next(2) == 0 ? "-" : "") + random.NextInt64(0, Int64.MaxValue) + "" + random.Next())); return;
                case 9: buffer.AppendVerbatim("txt"u8, Encoding.UTF8.GetBytes(RandomText(random, true))); return;
                case 10: buffer.AppendNullArray(); return;
                case 11:
                    if (buffer.Protocol == RespVersionEnum.RESP3)
                    {
                        byte[] message = Encoding.ASCII.GetBytes(RandomText(random, true));
                        buffer.AppendRaw(Encoding.ASCII.GetBytes("!" + message.Length + "\r\n"));
                        buffer.AppendRaw(message);
                        buffer.AppendRaw("\r\n"u8);
                    }
                    else
                    {
                        buffer.AppendArrayHeader(-1);
                    }

                    return;
                case 12:
                    if (streamed)
                    {
                        buffer.AppendRaw("$?\r\n"u8);
                        int chunks = random.Next(4);
                        for (int i = 0; i < chunks; i++)
                        {
                            byte[] chunk = Encoding.ASCII.GetBytes("c" + RandomText(random, true));
                            buffer.AppendRaw(Encoding.ASCII.GetBytes(";" + chunk.Length + "\r\n"));
                            buffer.AppendRaw(chunk);
                            buffer.AppendRaw("\r\n"u8);
                        }

                        buffer.AppendRaw(";0\r\n"u8);
                    }
                    else
                    {
                        buffer.AppendBulk(ReadOnlySpan<byte>.Empty);
                    }

                    return;
            }

            int count = random.Next(5);
            if (streamed && random.Next(4) == 0)
            {
                bool map = random.Next(2) == 0;
                buffer.AppendRaw(map ? "%?\r\n"u8 : "*?\r\n"u8);
                for (int i = 0; i < (map ? count * 2 : count); i++) WriteRandom(buffer, random, depth + 1, streamed);
                buffer.AppendRaw(".\r\n"u8);
                return;
            }

            switch (kind % 4)
            {
                case 0: buffer.AppendArrayHeader(count); break;
                case 1: buffer.AppendSetHeader(count); break;
                case 2: buffer.AppendPushHeader(count); break;
                default:
                    buffer.AppendMapHeader(count);
                    count *= 2;
                    break;
            }

            for (int i = 0; i < count; i++) WriteRandom(buffer, random, depth + 1, streamed);
        }

        private static string RandomText(Random random, bool binary)
        {
            int length = random.Next(binary ? 40 : 15);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < length; i++)
            {
                char c = (char)random.Next(32, 127);
                if (binary && random.Next(10) == 0) c = random.Next(2) == 0 ? '\r' : '\n';
                sb.Append(c);
            }

            return sb.ToString();
        }

        #endregion

    }
}
