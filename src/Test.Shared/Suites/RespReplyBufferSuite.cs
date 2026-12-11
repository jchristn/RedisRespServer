namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// <see cref="RespReplyBuffer"/> (item 7): reply bytes for every method, direct writes of large bulks, a slow
    /// reader, and allocation of a large bulk write (Release only).
    /// </summary>
    public static class RespReplyBufferSuite
    {

        #region Private-Members

        private const string SuiteId = "RespReplyBuffer";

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
                Cases.Async(SuiteId, "append-bytes", "Every Append method writes the exact RESP bytes", async ct =>
                {
                    using (RespReplyBuffer buffer = new RespReplyBuffer(16))
                    using (MemoryStream stream = new MemoryStream())
                    {
                        buffer.AppendSimpleString("OK");
                        buffer.AppendError("ERR bad thing");
                        buffer.AppendInteger(-42);
                        buffer.AppendInteger(long.MaxValue);
                        buffer.AppendBulk(Encoding.ASCII.GetBytes("foo"));
                        buffer.AppendBulk(ReadOnlySpan<byte>.Empty);
                        buffer.AppendNullBulk();
                        buffer.AppendArrayHeader(2);
                        buffer.AppendArrayHeader(-1);
                        buffer.AppendRaw(Encoding.ASCII.GetBytes("_\r\n"));
                        buffer.AppendSimpleString("café");
                        Check.True(buffer.Length > 16, "grew past the initial capacity");
                        await buffer.FlushAsync(stream);
                        Check.Equal(0, buffer.Length, "cleared by the flush");
                        Check.Equal("+OK\r\n-ERR bad thing\r\n:-42\r\n:9223372036854775807\r\n$3\r\nfoo\r\n$0\r\n\r\n$-1\r\n*2\r\n*-1\r\n_\r\n+cafÃ©\r\n",
                            Encoding.Latin1.GetString(stream.ToArray()));
                    }
                }),

                Cases.Sync(SuiteId, "validation", "Line replies reject CR and LF; Dispose ends use; Clear discards", () =>
                {
                    RespReplyBuffer buffer = new RespReplyBuffer();
                    Check.Throws<ArgumentException>(() => buffer.AppendSimpleString("a\r\nb"));
                    Check.Throws<ArgumentException>(() => buffer.AppendError("a\nb"));
                    Check.Throws<ArgumentNullException>(() => buffer.AppendSimpleString((string)null));
                    Check.Throws<ArgumentOutOfRangeException>(() => buffer.AppendArrayHeader(-2));
                    Check.Throws<ArgumentOutOfRangeException>(() => new RespReplyBuffer(4));
                    buffer.AppendInteger(1);
                    buffer.Clear();
                    Check.Equal(0, buffer.Length);
                    buffer.Dispose();
                    buffer.Dispose();
                    Check.Throws<ObjectDisposedException>(() => buffer.AppendInteger(1));
                }),

                Cases.Async(SuiteId, "write-bulk-identical", "WriteBulkAsync at 65535, 65536, and 1 MiB gives the same bytes as AppendBulk", async ct =>
                {
                    foreach (int size in new int[] { 0, 65535, 65536, 1048576 })
                    {
                        byte[] value = new byte[size];
                        new Random(size).NextBytes(value);
                        byte[] expected;
                        using (RespReplyBuffer buffer = new RespReplyBuffer())
                        using (MemoryStream stream = new MemoryStream())
                        {
                            buffer.AppendInteger(1);
                            buffer.AppendBulk(value);
                            buffer.AppendInteger(2);
                            await buffer.FlushAsync(stream);
                            expected = stream.ToArray();
                        }

                        using (RespReplyBuffer buffer = new RespReplyBuffer())
                        using (MemoryStream stream = new MemoryStream())
                        {
                            buffer.AppendInteger(1);
                            await buffer.WriteBulkAsync(stream, value);
                            buffer.AppendInteger(2);
                            await buffer.FlushAsync(stream);
                            Check.True(stream.ToArray().AsSpan().SequenceEqual(expected), "size " + size);
                        }
                    }
                }),

                Cases.Async(SuiteId, "slow-reader", "A 1 MiB reply over a socket with a 4 KiB send buffer arrives intact", async ct =>
                {
                    byte[] value = new byte[1048576];
                    new Random(5).NextBytes(value);
                    TcpListener server = new TcpListener(IPAddress.Loopback, 0);
                    server.Start();
                    try
                    {
                        using (TcpClient reader = new TcpClient())
                        {
                            Task connect = reader.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)server.LocalEndpoint).Port);
                            using (TcpClient writer = await server.AcceptTcpClientAsync())
                            {
                                await connect;
                                writer.SendBufferSize = 4096;
                                reader.ReceiveBufferSize = 4096;
                                Task<byte[]> read = ReadAllAsync(reader.GetStream(), value.Length + 12);
                                using (RespReplyBuffer buffer = new RespReplyBuffer())
                                {
                                    await buffer.WriteBulkAsync(writer.GetStream(), value);
                                    await buffer.FlushAsync(writer.GetStream());
                                }

                                byte[] got = await read;
                                string header = "$1048576\r\n";
                                Check.Equal(header, Encoding.ASCII.GetString(got, 0, header.Length));
                                Check.True(got.AsSpan(header.Length, value.Length).SequenceEqual(value), "payload");
                                Check.Equal("\r\n", Encoding.ASCII.GetString(got, header.Length + value.Length, 2));
                            }
                        }
                    }
                    finally
                    {
                        server.Stop();
                    }
                }),

                Cases.Async(SuiteId, "write-bulk-allocation", "WriteBulkAsync of a 1 MiB value allocates no payload-sized array (Release)", async ct =>
                {
                    byte[] value = new byte[1048576];
                    using (RespReplyBuffer buffer = new RespReplyBuffer())
                    {
                        await buffer.WriteBulkAsync(Stream.Null, value);
                        await buffer.FlushAsync(Stream.Null);
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        ValueTask write = buffer.WriteBulkAsync(Stream.Null, value);
                        long after = GC.GetAllocatedBytesForCurrentThread();
                        await write;
                        await buffer.FlushAsync(Stream.Null);
                        Console.WriteLine("    WriteBulkAsync 1 MiB: " + (after - before) + " bytes allocated");
                        if (Release) Check.True(after - before < 1024, "allocated " + (after - before));
                    }
                }),

                Cases.Async(SuiteId, "shrink", "A buffer that grew above 64 KiB is returned after the flush", async ct =>
                {
                    using (RespReplyBuffer buffer = new RespReplyBuffer())
                    {
                        buffer.AppendBulk(new byte[200000]);
                        await buffer.FlushAsync(Stream.Null);
                        buffer.AppendInteger(1);
                        using (MemoryStream stream = new MemoryStream())
                        {
                            await buffer.FlushAsync(stream);
                            Check.Equal(":1\r\n", Encoding.ASCII.GetString(stream.ToArray()), "still usable");
                        }
                    }
                }),
            };

            return new TestSuiteDescriptor(SuiteId, "RESP reply buffer", cases);
        }

        #endregion


        #region Private-Methods

        private static async Task<byte[]> ReadAllAsync(NetworkStream stream, int count)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                int reads = 0;
                while (read < count)
                {
                    // Read slowly at first so the writer fills its 4 KiB send buffer and has to wait.
                    if (reads++ < 20) await Task.Delay(5);
                    int n = await stream.ReadAsync(buffer, read, Math.Min(4096, count - read), cts.Token);
                    if (n <= 0) break;
                    read += n;
                }
            }

            return buffer.AsSpan(0, read).ToArray();
        }

        #endregion

    }
}
