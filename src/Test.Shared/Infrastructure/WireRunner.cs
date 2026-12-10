namespace Test.Shared.Infrastructure
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Runs <see cref="WireStep"/>s against an endpoint: a fresh connection per step, the exact reply bytes, and the
    /// connection's open or closed state (ported from PepperX's request framing suite).
    /// </summary>
    public static class WireRunner
    {

        #region Private-Members

        private static readonly TimeSpan _Deadline = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan _Settle = TimeSpan.FromMilliseconds(250);

        #endregion


        #region Public-Methods

        /// <summary>
        /// Runs a step and asserts its reply and connection state.
        /// </summary>
        /// <param name="endpoint">The endpoint, <c>host:port</c>.</param>
        /// <param name="step">The step.</param>
        /// <param name="label">The label used in assertion messages.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>A task.</returns>
        public static async Task RunStepAsync(string endpoint, WireStep step, string label, CancellationToken ct)
        {
            string[] parts = endpoint.Split(':');
            using (TcpClient tcp = new TcpClient())
            {
                tcp.NoDelay = true;
                await tcp.ConnectAsync(parts[0], Int32.Parse(parts[1]), ct).ConfigureAwait(false);
                NetworkStream stream = tcp.GetStream();
                for (int i = 0; i < step.Writes.Length; i++)
                {
                    byte[] bytes = Encoding.Latin1.GetBytes(step.Writes[i]);
                    try
                    {
                        await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
                        await stream.FlushAsync(ct).ConfigureAwait(false);
                    }
                    catch (IOException) when (step.ExpectClose)
                    {
                        // The server closed the connection before every write was sent.
                        break;
                    }

                    if (i < step.Writes.Length - 1) await Task.Delay(40, ct).ConfigureAwait(false);
                }

                byte[] expected = Encoding.Latin1.GetBytes(step.Expected);
                MemoryStream received = new MemoryStream();
                bool closed = await ReadAsync(stream, received, expected.Length, step.ExpectClose, ct).ConfigureAwait(false);
                Check.Equal(Show(step.Expected), Show(Encoding.Latin1.GetString(received.ToArray())), label + ": reply bytes");
                Check.Equal(step.ExpectClose, closed, label + ": connection " + (step.ExpectClose ? "closed" : "kept open"));

                if (step.Probe && !closed)
                {
                    byte[] ping = Encoding.ASCII.GetBytes("PING\r\n");
                    await stream.WriteAsync(ping, 0, ping.Length, ct).ConfigureAwait(false);
                    MemoryStream pong = new MemoryStream();
                    await ReadAsync(stream, pong, 7, false, ct).ConfigureAwait(false);
                    Check.Equal("+PONG\r\n", Encoding.Latin1.GetString(pong.ToArray()), label + ": the connection still answers");
                }
            }
        }

        /// <summary>
        /// Describes a step's writes for a label.
        /// </summary>
        /// <param name="step">The step.</param>
        /// <returns>A short printable description.</returns>
        public static string Describe(WireStep step)
        {
            string payload = String.Join("|", step.Writes);
            if (payload.Length > 40) payload = payload.Substring(0, 40) + "...(" + payload.Length + " bytes)";
            return Show(payload);
        }

        /// <summary>
        /// Shows control characters as escapes.
        /// </summary>
        /// <param name="text">The text.</param>
        /// <returns>The printable text.</returns>
        public static string Show(string text)
        {
            if (text.Length > 200) text = text.Substring(0, 200) + "...(" + text.Length + " chars)";
            StringBuilder sb = new StringBuilder();
            foreach (char c in text)
            {
                if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c < 32 || c > 126) sb.Append("\\x").Append(((int)c).ToString("x2"));
                else sb.Append(c);
            }

            return sb.ToString();
        }

        #endregion


        #region Private-Methods

        private static async Task<bool> ReadAsync(NetworkStream stream, MemoryStream received, int expectedBytes, bool expectClose, CancellationToken ct)
        {
            // Read until the expected byte count arrived (and, when a close is expected, until the peer closes), then
            // keep listening briefly so extra bytes or an unexpected close are seen too.
            Stopwatch total = Stopwatch.StartNew();
            byte[] buffer = new byte[65536];
            bool settling = false;
            Stopwatch settle = new Stopwatch();
            while (total.Elapsed < _Deadline)
            {
                if (!settling && received.Length >= expectedBytes && !expectClose)
                {
                    settling = true;
                    settle.Start();
                }

                TimeSpan wait = settling ? _Settle - settle.Elapsed : _Deadline - total.Elapsed;
                if (wait <= TimeSpan.Zero) return false;

                using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(wait);
                    int read;
                    try
                    {
                        read = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        return false;
                    }
                    catch (IOException)
                    {
                        return true;
                    }

                    if (read <= 0) return true;
                    received.Write(buffer, 0, read);
                }
            }

            return false;
        }

        #endregion

    }
}
