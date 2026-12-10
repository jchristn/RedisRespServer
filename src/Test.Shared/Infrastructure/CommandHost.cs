namespace Test.Shared.Infrastructure
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;

    /// <summary>
    /// A minimal host that answers PING and ECHO exactly as Redis does, and every other command with Redis's unknown
    /// command error, writing synchronously from <see cref="RespListener.ArrayReceived"/> using
    /// <see cref="RespDataReceivedEventArgs.Arguments"/>. Used to compare the library with Redis byte for byte.
    /// </summary>
    public sealed class CommandHost : IDisposable
    {

        #region Public-Members

        /// <summary>
        /// Gets the listener.
        /// </summary>
        public RespListener Listener
        {
            get { return _Listener; }
        }

        /// <summary>
        /// Gets the port.
        /// </summary>
        public int Port
        {
            get { return _Port; }
        }

        /// <summary>
        /// Gets the endpoint, <c>127.0.0.1:port</c>.
        /// </summary>
        public string Endpoint
        {
            get { return "127.0.0.1:" + _Port; }
        }

        /// <summary>
        /// Gets the requests dispatched so far.
        /// </summary>
        public IReadOnlyList<RespDataReceivedEventArgs> Requests
        {
            get { lock (_Lock) { return _Requests.ToList(); } }
        }

        /// <summary>
        /// Gets the protocol errors raised so far.
        /// </summary>
        public IReadOnlyList<RespProtocolErrorEventArgs> ProtocolErrors
        {
            get { lock (_Lock) { return _ProtocolErrors.ToList(); } }
        }

        /// <summary>
        /// Gets the disconnect events raised so far.
        /// </summary>
        public IReadOnlyList<ClientDisconnectedEventArgs> Disconnects
        {
            get { lock (_Lock) { return _Disconnects.ToList(); } }
        }

        /// <summary>
        /// Gets the errors raised so far.
        /// </summary>
        public IReadOnlyList<RedisResp.ErrorEventArgs> Errors
        {
            get { lock (_Lock) { return _Errors.ToList(); } }
        }

        #endregion


        #region Private-Members

        private readonly RespListener _Listener;
        private readonly int _Port;
        private readonly object _Lock = new object();
        private readonly List<RespDataReceivedEventArgs> _Requests = new List<RespDataReceivedEventArgs>();
        private readonly List<RespProtocolErrorEventArgs> _ProtocolErrors = new List<RespProtocolErrorEventArgs>();
        private readonly List<ClientDisconnectedEventArgs> _Disconnects = new List<ClientDisconnectedEventArgs>();
        private readonly List<RedisResp.ErrorEventArgs> _Errors = new List<RedisResp.ErrorEventArgs>();

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Creates a host on a free port; call <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="settings">The listener settings, or null for <see cref="RespFramingEnum.Redis"/> framing defaults.</param>
        public CommandHost(RespListenerSettings settings = null)
        {
            _Port = PortAllocator.GetFreePort();
            _Listener = new RespListener(_Port, settings ?? new RespListenerSettings { Framing = RespFramingEnum.Redis });
            _Listener.ArrayReceived += OnArray;
            _Listener.ProtocolError += (s, e) => { lock (_Lock) { _ProtocolErrors.Add(e); } };
            _Listener.ClientDisconnected += (s, e) => { lock (_Lock) { _Disconnects.Add(e); } };
            _Listener.ErrorOccurred += (s, e) => { lock (_Lock) { _Errors.Add(e); } };
        }

        /// <summary>
        /// Creates and starts a host.
        /// </summary>
        /// <param name="settings">The listener settings, or null for Redis framing defaults.</param>
        /// <returns>The started host.</returns>
        public static async Task<CommandHost> StartAsync(RespListenerSettings settings = null)
        {
            CommandHost host = new CommandHost(settings);
            await host._Listener.StartAsync().ConfigureAwait(false);
            return host;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Computes Redis's reply to a request.
        /// </summary>
        /// <param name="args">The arguments, command first.</param>
        /// <returns>The reply bytes.</returns>
        public static byte[] Reply(IReadOnlyList<byte[]> args)
        {
            string name = Encoding.Latin1.GetString(args[0]);
            if (String.Equals(name, "PING", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Count == 1) return Encoding.ASCII.GetBytes("+PONG\r\n");
                if (args.Count == 2) return Bulk(args[1]);
                return Encoding.ASCII.GetBytes("-ERR wrong number of arguments for 'ping' command\r\n");
            }

            if (String.Equals(name, "ECHO", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Count == 2) return Bulk(args[1]);
                return Encoding.ASCII.GetBytes("-ERR wrong number of arguments for 'echo' command\r\n");
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("-ERR unknown command '").Append(name).Append('\'');
            if (args.Count > 1)
            {
                sb.Append(", with args beginning with: ");
                for (int i = 1; i < args.Count; i++) sb.Append('\'').Append(Encoding.Latin1.GetString(args[i])).Append("' ");
            }

            sb.Append("\r\n");
            return Encoding.Latin1.GetBytes(sb.ToString());
        }

        /// <summary>
        /// Waits until the host has seen the given number of disconnects.
        /// </summary>
        /// <param name="count">The count.</param>
        /// <param name="timeout">The timeout.</param>
        /// <returns>True when reached.</returns>
        public async Task<bool> WaitForDisconnectsAsync(int count, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (Disconnects.Count >= count) return true;
                await Task.Delay(10).ConfigureAwait(false);
            }

            return Disconnects.Count >= count;
        }

        /// <summary>
        /// Stops the listener.
        /// </summary>
        public void Dispose()
        {
            try { _Listener.Dispose(); } catch { }
        }

        #endregion


        #region Private-Methods

        private static byte[] Bulk(byte[] value)
        {
            byte[] header = Encoding.ASCII.GetBytes("$" + value.Length + "\r\n");
            byte[] reply = new byte[header.Length + value.Length + 2];
            Buffer.BlockCopy(header, 0, reply, 0, header.Length);
            Buffer.BlockCopy(value, 0, reply, header.Length, value.Length);
            reply[reply.Length - 2] = (byte)'\r';
            reply[reply.Length - 1] = (byte)'\n';
            return reply;
        }

        private void OnArray(object sender, RespDataReceivedEventArgs e)
        {
            lock (_Lock)
            {
                _Requests.Add(e);
            }

            if (e.Arguments == null || e.Arguments.Count == 0) return;
            ClientInfo client = _Listener.RetrieveClientByGuid(e.ClientGUID);
            Stream stream = client?.Stream;
            if (stream == null) return;
            try
            {
                byte[] reply = Reply(e.Arguments);
                stream.Write(reply, 0, reply.Length);
            }
            catch
            {
                // The client went away.
            }
        }

        #endregion

    }
}
