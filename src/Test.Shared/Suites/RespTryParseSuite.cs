namespace Test.Shared.Suites
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// <see cref="RespRequestReader.TryParse(ReadOnlySpan{byte}, out int, out RespProtocolErrorEnum, Span{Range}, out int)"/>,
    /// the non-copying request parser: a fuzz test against <see cref="RespRequestReader.TryRead"/>, the malformed corpus
    /// of the Redis vectors, incomplete input split at every position, the sequence overload across segments, and zero
    /// allocations per request (Release builds only).
    /// </summary>
    public static class RespTryParseSuite
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private const string SuiteId = "RespTryParse";

        private static readonly string[] _Commands = new string[] { "SET", "GET", "ECHO", "PING", "HSET", "DEL", "LPUSH", "MSET" };
        private static readonly string _Plain = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_:.";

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
                Cases.Sync(SuiteId, "fuzz", "Random valid streams: the consumed slices rebuild the input and the ranges give TryRead's arguments, whole and in random chunks", () =>
                {
                    RespListenerSettings settings = new RespListenerSettings();
                    for (int seed = 1; seed <= 24; seed++)
                    {
                        Random rng = new Random(seed);
                        byte[] bytes = RandomStream(rng, 200, true);
                        string label = "seed " + seed;
                        ParseOutcome expected = ReadWithTryRead(settings, bytes, new List<int> { bytes.Length });
                        Check.False(expected.Errored, label + ": the reference reader accepts the stream");
                        Check.False(expected.Leftover, label + ": the reference reader reads it all");
                        Check.Equal(200, expected.Requests.Count, label + ": request count");

                        ParseOutcome whole = ReadWithTryParse(settings, bytes, new List<int> { bytes.Length }, 1 + rng.Next(8));
                        AssertSameOutcome(expected, whole, label + " whole");
                        Check.True(Concat(whole.Wires).AsSpan().SequenceEqual(bytes), label + ": the consumed slices rebuild the input");

                        ParseOutcome chunked = ReadWithTryParse(settings, bytes, RandomEnds(rng, bytes.Length, 3000), 16);
                        AssertSameOutcome(expected, chunked, label + " chunked");
                        Check.True(Concat(chunked.Wires).AsSpan().SequenceEqual(bytes), label + ": chunked slices rebuild the input");
                    }
                }),

                Cases.Sync(SuiteId, "malformed-corpus", "The RRS-INL corpus, read in 16 KiB chunks as the listener reads: the same requests, errors, and texts as TryRead and the listener", () =>
                {
                    RespListenerSettings settings = new RespListenerSettings { Framing = RespFramingEnum.Redis };
                    int closed = 0;
                    foreach (WireStep step in RespInlineProtocolSuite.AllSteps())
                    {
                        string payload = String.Join("", step.Writes);
                        byte[] bytes = Encoding.Latin1.GetBytes(payload);
                        string label = WireRunner.Show(payload.Length > 60 ? payload.Substring(0, 60) + "..." : payload);
                        List<int> ends = ChunkEnds(bytes.Length, RespListener.ReadChunkBytes);
                        ParseOutcome expected = ReadWithTryRead(settings, bytes, ends);
                        ParseOutcome actual = ReadWithTryParse(settings, bytes, ends, 4);
                        AssertSameOutcome(expected, actual, label);

                        if (!step.ExpectClose)
                        {
                            Check.False(actual.Errored, label + ": no error");
                            continue;
                        }

                        closed++;
                        Check.True(actual.Errored, label + ": rejected");
                        int at = step.Expected.IndexOf("-ERR ", StringComparison.Ordinal);
                        if (at < 0)
                        {
                            Check.Equal(RespProtocolErrorEnum.SecurityWarning, actual.Error, label + ": kind");
                        }
                        else
                        {
                            Check.Equal(step.Expected.Substring(at + 5, step.Expected.Length - at - 7), actual.ErrorMessage, label + ": the listener's error text");
                        }
                    }

                    Check.True(closed >= 30, "closed vectors checked: " + closed);

                    // The configurable and unauthenticated limits, from RRS-INL-17 to 19.
                    CheckRejected(new RespListenerSettings { MaxBulkLength = 1024 }, "*1\r\n$1025\r\n", RespProtocolErrorEnum.InvalidBulkLength);
                    CheckRejected(new RespListenerSettings { MaxBulkLengthProvider = () => 10 }, "*1\r\n$11\r\n", RespProtocolErrorEnum.InvalidBulkLength);
                    CheckRejected(new RespListenerSettings { MaxMultibulkLength = 3 }, "*4\r\n", RespProtocolErrorEnum.InvalidMultibulkLength);
                    CheckRejected(new RespListenerSettings { AuthenticationRequired = g => true },
                        "*11\r\n$4\r\nPING\r\n" + String.Concat(Enumerable.Repeat("$1\r\na\r\n", 10)), RespProtocolErrorEnum.UnauthenticatedMultibulkLength);
                    CheckRejected(new RespListenerSettings { AuthenticationRequired = g => true },
                        "*2\r\n$4\r\nECHO\r\n$16385\r\n" + new string('z', 16385) + "\r\n", RespProtocolErrorEnum.UnauthenticatedBulkLength);
                    CheckRejected(new RespListenerSettings { ValidateBulkTerminator = true }, "*1\r\n$4\r\nPINGxx", RespProtocolErrorEnum.InvalidBulkLength);
                    CheckRejected(new RespListenerSettings(), "*1\r\n$20000\r\n" + new string('q', 20000) + "\r\n*x\r\n", RespProtocolErrorEnum.InvalidMultibulkLength);

                    ParseOutcome allowed = ReadWithTryParse(new RespListenerSettings { CloseOnCrossProtocolCommands = false }, Encoding.ASCII.GetBytes("POST / HTTP/1.1\r\n"), new List<int> { 17 }, 4);
                    Check.False(allowed.Errored, "POST allowed when CloseOnCrossProtocolCommands is off");
                    Check.Equal(1, allowed.Requests.Count, "POST parsed as a request");
                }),

                Cases.Sync(SuiteId, "split-every-position", "Every RRS-INL payload split at every byte position: incomplete prefixes consume nothing and the result equals one write", () =>
                {
                    RespListenerSettings settings = new RespListenerSettings { Framing = RespFramingEnum.Redis };
                    List<string> payloads = RespInlineProtocolSuite.OpenPayloads().Where(p => p.Length <= 4096).ToList();
                    payloads.Add("*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$20000\r\n" + new string('v', 20000) + "\r\nECHO \"a\\x41\" 'b'\r\n*0\r\n");
                    foreach (string payload in payloads)
                    {
                        byte[] bytes = Encoding.Latin1.GetBytes(payload);
                        string label = WireRunner.Show(payload.Length > 60 ? payload.Substring(0, 60) + "..." : payload);
                        ParseOutcome expected = ReadWithTryRead(settings, bytes, new List<int> { bytes.Length });
                        int step = bytes.Length > 4096 ? 97 : 1;
                        for (int at = 1; at < bytes.Length; at += step)
                        {
                            AssertSameOutcome(expected, ReadWithTryParse(settings, bytes, new List<int> { at, bytes.Length }, 8), label + " split at " + at);
                        }

                        if (bytes.Length <= 4096)
                        {
                            List<int> each = Enumerable.Range(1, bytes.Length).ToList();
                            AssertSameOutcome(expected, ReadWithTryParse(settings, bytes, each, 8), label + " one byte at a time");
                        }
                    }
                }),

                Cases.Sync(SuiteId, "sequence", "The ReadOnlySequence overload across many segments gives the span overload's results, whole and arriving in chunks", () =>
                {
                    RespListenerSettings settings = new RespListenerSettings();
                    for (int seed = 101; seed <= 112; seed++)
                    {
                        Random rng = new Random(seed);
                        byte[] bytes = RandomStream(rng, 150, true);
                        string label = "seed " + seed;
                        ParseOutcome expected = ReadWithTryRead(settings, bytes, new List<int> { bytes.Length });

                        List<int> lengths = new List<int>();
                        int total = 0;
                        while (total < bytes.Length)
                        {
                            int r = rng.Next(10);
                            int length = r == 0 ? 0 : (r < 5 ? rng.Next(1, 64) : rng.Next(64, 6000));
                            lengths.Add(length);
                            total += length;
                        }

                        ReadOnlySequence<byte> sequence = ByteSequenceSegment.Build(bytes, lengths);
                        Check.False(sequence.IsSingleSegment, label + ": several segments");
                        ParseOutcome whole = ReadWithSequence(settings, sequence, new List<int> { bytes.Length }, 4);
                        AssertSameOutcome(expected, whole, label + " sequence whole");
                        Check.True(Concat(whole.Wires).AsSpan().SequenceEqual(bytes), label + ": sequence slices rebuild the input");

                        ParseOutcome chunked = ReadWithSequence(settings, sequence, RandomEnds(rng, bytes.Length, 5000), 4);
                        AssertSameOutcome(expected, chunked, label + " sequence chunked");
                    }

                    // A large bulk string across segments: the bytes-needed hint, then the request.
                    byte[] data = new byte[100000];
                    new Random(9).NextBytes(data);
                    byte[] header = Encoding.ASCII.GetBytes("*2\r\n$4\r\nECHO\r\n$100000\r\n");
                    byte[] request = Concat(new List<byte[]> { header, data, Encoding.ASCII.GetBytes("\r\n") });
                    ReadOnlySequence<byte> large = ByteSequenceSegment.Build(request, Enumerable.Repeat(1000, 200));
                    RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
                    Range[] ranges = new Range[4];
                    RespParseStatusEnum status = reader.TryParse(large.Slice(0, header.Length + 500), out int consumed, out RespProtocolErrorEnum error, ranges, out int count);
                    Check.Equal(RespParseStatusEnum.Incomplete, status, "partial");
                    Check.Equal(0, consumed, "nothing consumed");
                    Check.Equal(100000L - 500 + 2, reader.BytesNeeded, "bytes needed");
                    status = reader.TryParse(large, out consumed, out error, ranges, out count);
                    Check.Equal(RespParseStatusEnum.Complete, status, "complete");
                    Check.Equal(request.Length, consumed, "the whole request");
                    Check.Equal(2, count, "two arguments");
                    Check.True(large.Slice(ranges[1].Start.Value, ranges[1].End.Value - ranges[1].Start.Value).ToArray().AsSpan().SequenceEqual(data), "payload");
                }),

                Cases.Sync(SuiteId, "api", "NeedMoreRanges, unescaped inline arguments, ignored requests, the bytes-needed hint, misuse, and Reset", () =>
                {
                    RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
                    Check.Throws<InvalidOperationException>(() => reader.TryGetUnescaped(0, out ReadOnlySpan<byte> none), "nothing parsed yet");

                    byte[] inline = Encoding.ASCII.GetBytes("SET \"a b\" 'c\\'d' plain\r\nPING\r\n");
                    Range[] one = new Range[1];
                    RespParseStatusEnum status = reader.TryParse(inline, out int consumed, out RespProtocolErrorEnum error, one, out int count);
                    Check.Equal(RespParseStatusEnum.NeedMoreRanges, status, "too few ranges");
                    Check.Equal(4, count, "ranges needed");
                    Check.Equal(0, consumed, "nothing consumed");

                    Range[] ranges = new Range[4];
                    status = reader.TryParse(inline, out consumed, out error, ranges, out count);
                    Check.Equal(RespParseStatusEnum.Complete, status, "complete");
                    Check.Equal(4, count);
                    Check.Equal(24, consumed, "the first line");
                    Check.True(reader.IsInline, "IsInline");
                    Check.Equal(24L, reader.RequestBytes, "RequestBytes");
                    Check.True(reader.HasUnescapedArguments, "has unescaped arguments");
                    Check.Equal("SET", Encoding.ASCII.GetString(inline.AsSpan(ranges[0])));
                    Check.Equal("\"a b\"", Encoding.ASCII.GetString(inline.AsSpan(ranges[1])), "range covers the argument as written");
                    Check.True(reader.TryGetUnescaped(1, out ReadOnlySpan<byte> unescaped), "unescaped");
                    Check.Equal("a b", Encoding.ASCII.GetString(unescaped));
                    Check.Equal("'c\\'d'", Encoding.ASCII.GetString(inline.AsSpan(ranges[2])));
                    Check.True(reader.TryGetUnescaped(2, out unescaped), "unescaped single quotes");
                    Check.Equal("c'd", Encoding.ASCII.GetString(unescaped));
                    Check.False(reader.TryGetUnescaped(3, out unescaped), "plain argument");
                    Check.Equal("plain", Encoding.ASCII.GetString(inline.AsSpan(ranges[3])));
                    Check.Throws<ArgumentOutOfRangeException>(() => reader.TryGetUnescaped(4, out ReadOnlySpan<byte> x), "index");

                    status = reader.TryParse(inline.AsSpan(24), out consumed, out error, ranges, out count);
                    Check.Equal(RespParseStatusEnum.Complete, status);
                    Check.False(reader.HasUnescapedArguments, "no unescaped arguments");

                    status = reader.TryParse(Encoding.ASCII.GetBytes("*0\r\n*1\r\n"), out consumed, out error, ranges, out count);
                    Check.Equal(RespParseStatusEnum.Complete, status, "*0 completes");
                    Check.Equal(0, count, "with no arguments");
                    Check.Equal(4, consumed, "its bytes are consumed");

                    byte[] partial = Encoding.ASCII.GetBytes("*2\r\n$3\r\nSET\r\n$10\r\nabc");
                    status = reader.TryParse(partial, out consumed, out error, ranges, out count);
                    Check.Equal(RespParseStatusEnum.Incomplete, status);
                    Check.Equal(0, consumed);
                    Check.Equal(9L, reader.BytesNeeded, "7 payload bytes and CRLF");
                    byte[] whole = Encoding.ASCII.GetBytes("*2\r\n$3\r\nSET\r\n$10\r\nabcdefghij\r\n");
                    status = reader.TryParse(whole, out consumed, out error, ranges, out count);
                    Check.Equal(RespParseStatusEnum.Complete, status, "resumed");
                    Check.Equal(whole.Length, consumed);
                    Check.Equal(0L, reader.BytesNeeded, "no hint after Complete");
                }),

                Cases.Sync(SuiteId, "misuse-and-reset", "Passing fewer bytes mid-request throws; Reset starts over; an error needs Reset; TryRead is independent", () =>
                {
                    RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
                    Range[] ranges = new Range[4];
                    byte[] partial = Encoding.ASCII.GetBytes("*2\r\n$3\r\nGET\r\n$1");
                    Check.Equal(RespParseStatusEnum.Incomplete, reader.TryParse(partial, out int consumed, out RespProtocolErrorEnum error, ranges, out int count));
                    Check.Throws<ArgumentException>(() => reader.TryParse(partial.AsSpan(0, 4), out int c, out RespProtocolErrorEnum e, ranges, out int n), "shorter buffer");

                    // TryRead keeps its own state.
                    RespParseStatusEnum readStatus = reader.TryRead(Encoding.ASCII.GetBytes("PING\r\n"), out List<byte[]> args, out consumed, out error);
                    Check.Equal(RespParseStatusEnum.Complete, readStatus, "TryRead alongside");
                    Check.Equal("PING", Encoding.ASCII.GetString(args[0]));

                    reader.Reset();
                    Check.Equal(RespParseStatusEnum.Complete, reader.TryParse(Encoding.ASCII.GetBytes("PING\r\n"), out consumed, out error, ranges, out count), "after Reset");
                    Check.Equal(6, consumed);

                    Check.Equal(RespParseStatusEnum.Error, reader.TryParse(Encoding.ASCII.GetBytes("*x\r\n"), out consumed, out error, ranges, out count), "error");
                    Check.Equal(RespProtocolErrorEnum.InvalidMultibulkLength, error);
                    Check.Equal(0, consumed, "nothing consumed on error");
                    Check.Equal("Protocol error: invalid multibulk length", reader.ErrorMessage);
                    reader.Reset();
                    Check.Equal(RespParseStatusEnum.Complete, reader.TryParse(Encoding.ASCII.GetBytes("*1\r\n$4\r\nPING\r\n"), out consumed, out error, ranges, out count), "after Reset");
                    Check.Equal(14, consumed);
                }),

                Cases.Sync(SuiteId, "zero-allocation", "Parsing a warm stream allocates nothing per request, span and sequence overloads (Release)", () =>
                {
                    byte[] bytes = RandomStream(new Random(5), 1000, false);
                    ReadOnlySequence<byte> sequence = ByteSequenceSegment.Build(bytes, Enumerable.Repeat(4096, bytes.Length / 4096));
                    RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
                    Range[] ranges = new Range[16];

                    long spanBest = Int64.MaxValue;
                    long sequenceBest = Int64.MaxValue;
                    for (int round = 0; round < 5; round++)
                    {
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        int parsed = ParseAllSpan(reader, bytes, ranges);
                        long middle = GC.GetAllocatedBytesForCurrentThread();
                        int parsedSequence = ParseAllSequence(reader, sequence, ranges);
                        long after = GC.GetAllocatedBytesForCurrentThread();
                        Check.Equal(1000, parsed, "span requests");
                        Check.Equal(1000, parsedSequence, "sequence requests");
                        if (round < 2) continue;
                        spanBest = Math.Min(spanBest, middle - before);
                        sequenceBest = Math.Min(sequenceBest, after - middle);
                    }

                    Console.WriteLine("    TryParse: " + spanBest + " bytes for 1000 requests (span), " + sequenceBest + " (sequence of 4 KiB segments)");
                    if (Release)
                    {
                        Check.Equal(0L, spanBest, "span overload bytes allocated");
                        Check.Equal(0L, sequenceBest, "sequence overload bytes allocated");
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP non-copying request parser", cases);
        }

        #endregion


        #region Private-Methods

        private static int ParseAllSpan(RespRequestReader reader, byte[] bytes, Range[] ranges)
        {
            int offset = 0;
            int requests = 0;
            while (offset < bytes.Length)
            {
                RespParseStatusEnum status = reader.TryParse(new ReadOnlySpan<byte>(bytes, offset, bytes.Length - offset), out int consumed, out RespProtocolErrorEnum error, ranges, out int count);
                if (status != RespParseStatusEnum.Complete) break;
                offset += consumed;
                requests++;
            }

            return requests;
        }

        private static int ParseAllSequence(RespRequestReader reader, ReadOnlySequence<byte> sequence, Range[] ranges)
        {
            long offset = 0;
            int requests = 0;
            while (offset < sequence.Length)
            {
                RespParseStatusEnum status = reader.TryParse(sequence.Slice(offset), out int consumed, out RespProtocolErrorEnum error, ranges, out int count);
                if (status != RespParseStatusEnum.Complete) break;
                offset += consumed;
                requests++;
            }

            return requests;
        }

        private static void CheckRejected(RespListenerSettings settings, string payload, RespProtocolErrorEnum kind)
        {
            byte[] bytes = Encoding.Latin1.GetBytes(payload);
            List<int> ends = ChunkEnds(bytes.Length, RespListener.ReadChunkBytes);
            string label = WireRunner.Show(payload.Length > 60 ? payload.Substring(0, 60) + "..." : payload);
            ParseOutcome expected = ReadWithTryRead(settings, bytes, ends);
            ParseOutcome actual = ReadWithTryParse(settings, bytes, ends, 4);
            AssertSameOutcome(expected, actual, label);
            Check.True(actual.Errored, label + ": rejected");
            Check.Equal(kind, actual.Error, label + ": kind");
        }

        private static ParseOutcome ReadWithTryRead(RespListenerSettings settings, byte[] bytes, List<int> ends)
        {
            RespRequestReader reader = new RespRequestReader(settings);
            ParseOutcome outcome = new ParseOutcome();
            List<byte> pending = new List<byte>();
            int start = 0;
            foreach (int end in ends)
            {
                pending.AddRange(new ArraySegment<byte>(bytes, start, end - start));
                start = end;
                while (true)
                {
                    if (reader.HasPendingBulk && pending.Count > 0)
                    {
                        Memory<byte> target = reader.PendingBulk;
                        int n = Math.Min(target.Length, pending.Count);
                        pending.GetRange(0, n).ToArray().CopyTo(target.Span);
                        pending.RemoveRange(0, n);
                        reader.AdvanceBulk(n);
                        continue;
                    }

                    byte[] window = pending.ToArray();
                    RespParseStatusEnum status = reader.TryRead(window, out List<byte[]> args, out int consumed, out RespProtocolErrorEnum error);
                    pending.RemoveRange(0, consumed);
                    if (status == RespParseStatusEnum.Error)
                    {
                        outcome.Errored = true;
                        outcome.Error = error;
                        outcome.ErrorMessage = reader.ErrorMessage;
                        return outcome;
                    }

                    if (status == RespParseStatusEnum.Complete)
                    {
                        outcome.Requests.Add(args);
                        continue;
                    }

                    if (consumed == 0 && !(reader.HasPendingBulk && pending.Count > 0)) break;
                }
            }

            outcome.Leftover = pending.Count > 0 || reader.InRequest;
            return outcome;
        }

        private static ParseOutcome ReadWithTryParse(RespListenerSettings settings, byte[] bytes, List<int> ends, int rangeCapacity)
        {
            RespRequestReader reader = new RespRequestReader(settings);
            ParseOutcome outcome = new ParseOutcome();
            Range[] ranges = new Range[rangeCapacity];
            int start = 0;
            foreach (int end in ends)
            {
                while (true)
                {
                    ReadOnlySpan<byte> window = new ReadOnlySpan<byte>(bytes, start, end - start);
                    RespParseStatusEnum status = reader.TryParse(window, out int consumed, out RespProtocolErrorEnum error, ranges, out int count);
                    if (status == RespParseStatusEnum.NeedMoreRanges)
                    {
                        Check.Equal(0, consumed, "NeedMoreRanges consumes nothing");
                        Check.True(count > ranges.Length, "NeedMoreRanges asks for more ranges");
                        ranges = new Range[count];
                        continue;
                    }

                    if (status == RespParseStatusEnum.Error)
                    {
                        Check.Equal(0, consumed, "an error consumes nothing");
                        outcome.Errored = true;
                        outcome.Error = error;
                        outcome.ErrorMessage = reader.ErrorMessage;
                        return outcome;
                    }

                    if (status == RespParseStatusEnum.Incomplete)
                    {
                        Check.Equal(0, consumed, "Incomplete consumes nothing");
                        Check.Equal(0, count, "Incomplete has no arguments");
                        break;
                    }

                    Check.True(consumed > 0, "Complete consumes the request");
                    List<byte[]> args = new List<byte[]>();
                    for (int i = 0; i < count; i++)
                    {
                        if (reader.TryGetUnescaped(i, out ReadOnlySpan<byte> unescaped)) args.Add(unescaped.ToArray());
                        else args.Add(window[ranges[i]].ToArray());
                    }

                    outcome.Requests.Add(args);
                    outcome.Wires.Add(window.Slice(0, consumed).ToArray());
                    start += consumed;
                }
            }

            outcome.Leftover = start < bytes.Length;
            return outcome;
        }

        private static ParseOutcome ReadWithSequence(RespListenerSettings settings, ReadOnlySequence<byte> sequence, List<int> ends, int rangeCapacity)
        {
            RespRequestReader reader = new RespRequestReader(settings);
            ParseOutcome outcome = new ParseOutcome();
            Range[] ranges = new Range[rangeCapacity];
            int start = 0;
            foreach (int end in ends)
            {
                while (true)
                {
                    ReadOnlySequence<byte> window = sequence.Slice(start, end - start);
                    RespParseStatusEnum status = reader.TryParse(window, out int consumed, out RespProtocolErrorEnum error, ranges, out int count);
                    if (status == RespParseStatusEnum.NeedMoreRanges)
                    {
                        Check.Equal(0, consumed, "NeedMoreRanges consumes nothing");
                        ranges = new Range[count];
                        continue;
                    }

                    if (status == RespParseStatusEnum.Error)
                    {
                        outcome.Errored = true;
                        outcome.Error = error;
                        outcome.ErrorMessage = reader.ErrorMessage;
                        return outcome;
                    }

                    if (status == RespParseStatusEnum.Incomplete)
                    {
                        Check.Equal(0, consumed, "Incomplete consumes nothing");
                        break;
                    }

                    List<byte[]> args = new List<byte[]>();
                    for (int i = 0; i < count; i++)
                    {
                        if (reader.TryGetUnescaped(i, out ReadOnlySpan<byte> unescaped))
                        {
                            args.Add(unescaped.ToArray());
                        }
                        else
                        {
                            int from = ranges[i].Start.Value;
                            args.Add(window.Slice(from, ranges[i].End.Value - from).ToArray());
                        }
                    }

                    outcome.Requests.Add(args);
                    outcome.Wires.Add(window.Slice(0, consumed).ToArray());
                    start += consumed;
                }
            }

            outcome.Leftover = start < sequence.Length;
            return outcome;
        }

        private static void AssertSameOutcome(ParseOutcome expected, ParseOutcome actual, string label)
        {
            Check.Equal(expected.Requests.Count, actual.Requests.Count, label + ": request count");
            for (int i = 0; i < expected.Requests.Count; i++)
            {
                Check.Equal(expected.Requests[i].Count, actual.Requests[i].Count, label + ": argument count of request " + i);
                for (int j = 0; j < expected.Requests[i].Count; j++)
                {
                    Check.True(expected.Requests[i][j].AsSpan().SequenceEqual(actual.Requests[i][j]), label + ": argument " + j + " of request " + i);
                }
            }

            Check.Equal(expected.Errored, actual.Errored, label + ": errored");
            Check.Equal(expected.Error, actual.Error, label + ": error");
            Check.Equal(expected.ErrorMessage, actual.ErrorMessage, label + ": error text");
            Check.Equal(expected.Leftover, actual.Leftover, label + ": leftover");
        }

        private static List<int> ChunkEnds(int length, int chunk)
        {
            List<int> ends = new List<int>();
            for (int end = chunk; end < length; end += chunk) ends.Add(end);
            ends.Add(length);
            return ends;
        }

        private static List<int> RandomEnds(Random rng, int length, int maxChunk)
        {
            List<int> ends = new List<int>();
            int at = 0;
            while (at < length)
            {
                at = Math.Min(length, at + rng.Next(1, maxChunk + 1));
                ends.Add(at);
            }

            if (ends.Count == 0) ends.Add(length);
            return ends;
        }

        private static byte[] Concat(List<byte[]> parts)
        {
            MemoryStream ms = new MemoryStream();
            foreach (byte[] part in parts) ms.Write(part, 0, part.Length);
            return ms.ToArray();
        }

        private static byte[] RandomStream(Random rng, int count, bool allowLarge)
        {
            MemoryStream ms = new MemoryStream();
            for (int i = 0; i < count; i++)
            {
                int kind = rng.Next(100);
                if (kind < 55) WriteMultibulk(ms, rng, allowLarge);
                else if (kind < 90) WriteInline(ms, rng);
                else WriteAscii(ms, new string[] { "*0\r\n", "*-1\r\n", "\r\n", "  \n" }[rng.Next(4)]);
            }

            return ms.ToArray();
        }

        private static void WriteMultibulk(MemoryStream ms, Random rng, bool allowLarge)
        {
            int argc = rng.Next(1, 7);
            WriteAscii(ms, "*" + argc + "\r\n");
            for (int a = 0; a < argc; a++)
            {
                byte[] payload;
                if (a == 0)
                {
                    payload = Encoding.ASCII.GetBytes(_Commands[rng.Next(_Commands.Length)]);
                }
                else
                {
                    int r = rng.Next(100);
                    int length;
                    if (r < 70) length = rng.Next(0, 20);
                    else if (r < 97) length = rng.Next(20, 600);
                    else length = allowLarge ? rng.Next(16384, 40000) : rng.Next(600, 2000);
                    payload = new byte[length];
                    rng.NextBytes(payload);
                }

                WriteAscii(ms, "$" + payload.Length + "\r\n");
                ms.Write(payload, 0, payload.Length);
                WriteAscii(ms, "\r\n");
            }
        }

        private static void WriteInline(MemoryStream ms, Random rng)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(' ', rng.Next(3));
            sb.Append(_Commands[rng.Next(_Commands.Length)]);
            int argc = rng.Next(0, 5);
            for (int a = 0; a < argc; a++)
            {
                sb.Append(new string[] { " ", "\t", "  " }[rng.Next(3)]);
                int kind = rng.Next(10);
                if (kind < 6)
                {
                    int length = rng.Next(1, 13);
                    for (int c = 0; c < length; c++) sb.Append(_Plain[rng.Next(_Plain.Length)]);
                }
                else if (kind < 9)
                {
                    sb.Append('"');
                    int pieces = rng.Next(0, 6);
                    for (int p = 0; p < pieces; p++)
                    {
                        sb.Append(new string[] { "x", " ", "\\n", "\\x41", "\\\\", "\\\"", "\\t", "Q7" }[rng.Next(8)]);
                    }

                    sb.Append('"');
                }
                else
                {
                    sb.Append('\'');
                    int pieces = rng.Next(0, 6);
                    for (int p = 0; p < pieces; p++)
                    {
                        sb.Append(new string[] { "y", " ", "\\'", "\\n", "\"" }[rng.Next(5)]);
                    }

                    sb.Append('\'');
                }
            }

            sb.Append(rng.Next(2) == 0 ? "\r\n" : "\n");
            WriteAscii(ms, sb.ToString());
        }

        private static void WriteAscii(MemoryStream ms, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            ms.Write(bytes, 0, bytes.Length);
        }

        #endregion

    }
}
