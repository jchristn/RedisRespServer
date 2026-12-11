namespace RedisResp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Authentication;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A TCP server that listens for and parses Redis Serialization Protocol (RESP) messages.
    /// Provides event-driven notification for different types of RESP data and client connections.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This class implements a multi-client TCP server that parses RESP requests incrementally from bytes, with Redis's
    /// framing, inline commands, limits, and protocol errors, and raises events for each message. Requests (arrays of
    /// bulk strings and inline commands) raise <see cref="RequestReceived"/>, <see cref="ArrayReceived"/>, and
    /// <see cref="DataReceived"/>; in <see cref="RespFramingEnum.Typed"/> framing any other RESP2 or RESP3 value raises
    /// its typed event. <see cref="RequestsParsed"/> ends each batch of messages parsed from one read.
    /// </para>
    /// <para>
    /// Events are raised on the connection's read loop, in order, and the next read waits for the handlers to return.
    /// Write replies to <see cref="ClientInfo.Stream"/>.
    /// </para>
    /// </remarks>
    public class RespListener : IDisposable
    {

        #region Public-Members

        /// <summary>
        /// Redis's longest inline line, and longest array count or bulk length line, before a protocol error
        /// (<c>PROTO_INLINE_MAX_SIZE</c>).
        /// </summary>
        public const int InlineMaxBytes = 65536;

        /// <summary>
        /// The most bytes read from a connection at once (Redis's <c>PROTO_IOBUF_LEN</c>). The line limit is checked
        /// after each read, so this size decides when an over-long line is detected, exactly as in Redis.
        /// </summary>
        public const int ReadChunkBytes = 16384;

        /// <summary>
        /// Raised when a simple string (prefix: +) is received from a client.
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> SimpleStringReceived;

        /// <summary>
        /// Raised when an error message (prefix: -) is received from a client.
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> ErrorReceived;

        /// <summary>
        /// Raised when an integer value (prefix: :) is received from a client.
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> IntegerReceived;

        /// <summary>
        /// Raised when a bulk string (prefix: $) is received from a client.
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> BulkStringReceived;

        /// <summary>
        /// Raised when an array (prefix: *) or an inline command is received from a client.
        /// </summary>
        /// <remarks>
        /// Requests carry their arguments as exact bytes in <see cref="RespDataReceivedEventArgs.Arguments"/>; inline
        /// commands have <see cref="RespDataReceivedEventArgs.IsInline"/> set.
        /// </remarks>
        public event EventHandler<RespDataReceivedEventArgs> ArrayReceived;

        /// <summary>
        /// Raised when a null value is received from a client.
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> NullReceived;

        /// <summary>
        /// Raised when a double value is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> DoubleReceived;

        /// <summary>
        /// Raised when a boolean value is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> BooleanReceived;

        /// <summary>
        /// Raised when a big number value is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> BigNumberReceived;

        /// <summary>
        /// Raised when a blob error is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> BlobErrorReceived;

        /// <summary>
        /// Raised when a verbatim string is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> VerbatimStringReceived;

        /// <summary>
        /// Raised when a map is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> MapReceived;

        /// <summary>
        /// Raised when a set is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> SetReceived;

        /// <summary>
        /// Raised when an attribute is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> AttributeReceived;

        /// <summary>
        /// Raised when a push message is received from a client (RESP3).
        /// </summary>
        public event EventHandler<RespDataReceivedEventArgs> PushReceived;

        /// <summary>
        /// Raised when any RESP data is received from a client, regardless of type.
        /// </summary>
        /// <remarks>
        /// Raised once for every message that raised a typed event, after it, with the same event data. Use this for
        /// logging or monitoring all incoming data without subscribing to individual type events.
        /// </remarks>
        public event EventHandler<RespDataReceivedEventArgs> DataReceived;

        /// <summary>
        /// Raised for every client request (an array of bulk strings or an inline command) with a view of the request
        /// over the receive buffer, before <see cref="ArrayReceived"/> and <see cref="DataReceived"/>.
        /// </summary>
        /// <remarks>
        /// Nothing is allocated per request for this event. The request is valid only until the
        /// <see cref="RequestsParsed"/> event of its batch has been raised; see <see cref="RespRequest"/>. When this is
        /// the only request event with subscribers, the listener does not build <see cref="RespDataReceivedEventArgs"/>
        /// for requests at all.
        /// </remarks>
        public event EventHandler<RespRequestEventArgs> RequestReceived;

        /// <summary>
        /// Raised on the connection's read loop after the last message parsed from one read, before the next read, when
        /// at least one message was raised. A host that buffers replies flushes them here.
        /// </summary>
        public event EventHandler<RespRequestsParsedEventArgs> RequestsParsed;

        /// <summary>
        /// Raised when a client sends bytes that are not a valid request, after every earlier request of the connection.
        /// </summary>
        /// <remarks>
        /// Unless a subscriber sets <see cref="RespProtocolErrorEventArgs.Handled"/>, the listener writes the error reply
        /// and closes the connection. Hosts that reply asynchronously must set it to keep replies in order; see
        /// <see cref="RespProtocolErrorEventArgs"/>.
        /// </remarks>
        public event EventHandler<RespProtocolErrorEventArgs> ProtocolError;

        /// <summary>
        /// Raised when a new client connects to the server.
        /// </summary>
        public event EventHandler<ClientConnectedEventArgs> ClientConnected;

        /// <summary>
        /// Raised when a client disconnects from the server.
        /// </summary>
        /// <remarks>
        /// Raised exactly once per connection, from the connection's own task after its socket is closed. The reason is
        /// <c>Client disconnected</c>, <c>Disconnected by server</c> (or the reason given to the disconnect call),
        /// <c>Server shutdown</c>, <c>Protocol error</c>, <c>Security warning</c>, or <c>Connection error</c>.
        /// </remarks>
        public event EventHandler<ClientDisconnectedEventArgs> ClientDisconnected;

        /// <summary>
        /// Raised when an error occurs in the server or during client handling.
        /// </summary>
        public event EventHandler<ErrorEventArgs> ErrorOccurred;

        /// <summary>
        /// Gets a value indicating whether the server is currently listening for connections.
        /// </summary>
        /// <value>true if the server is listening; otherwise, false.</value>
        public bool IsListening => _IsListening;

        /// <summary>
        /// Gets the listener's settings. Their properties are read live; see <see cref="RespListenerSettings"/>.
        /// </summary>
        public RespListenerSettings Settings
        {
            get { return _Settings; }
        }

        /// <summary>
        /// Gets the current number of connected clients.
        /// </summary>
        /// <value>The count of active client connections.</value>
        /// <remarks>This property is thread-safe.</remarks>
        public int ConnectedClientsCount
        {
            get
            {
                return Volatile.Read(ref _ClientCount);
            }
        }

        /// <summary>
        /// Method to invoke to send log messages.
        /// </summary>
        public Action<SeverityEnum, string> Logger { get; set; } = null;

        /// <summary>
        /// Gets or sets the PROXY protocol v2 settings. Off by default; when enabled, a connection from a trusted
        /// peer may start with a PROXY protocol v2 header, and the client address it carries becomes the client's
        /// <see cref="ClientInfo.RemoteEndPoint"/>. Change it before <see cref="StartAsync"/>.
        /// </summary>
        public ProxyProtocolSettings ProxyProtocol
        {
            get { return _ProxyProtocol; }
            set { _ProxyProtocol = value ?? new ProxyProtocolSettings(); }
        }

        #endregion


        #region Private-Members

        internal const string ReasonClientDisconnected = "Client disconnected";
        internal const string ReasonServerDisconnect = "Disconnected by server";
        internal const string ReasonServerShutdown = "Server shutdown";
        internal const string ReasonProtocolError = "Protocol error";
        internal const string ReasonSecurityWarning = "Security warning";
        internal const string ReasonConnectionError = "Connection error";

        private static readonly TimeSpan _SecurityLogInterval = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan _StopWait = TimeSpan.FromSeconds(5);

        [ThreadStatic]
        private static Guid _DispatchingClient;

        private readonly int _Port = 6379;
        private readonly RespListenerSettings _Settings;
        private readonly bool _IsSubclass;
        private ProxyProtocolSettings _ProxyProtocol = new ProxyProtocolSettings();
        private TcpListener _TcpListener;
        private volatile bool _IsListening;
        private CancellationToken _Token = CancellationToken.None;
        private long _LastSecurityLog = 0;
        private readonly ConcurrentDictionary<Guid, ClientInfo> _Clients = new ConcurrentDictionary<Guid, ClientInfo>();
        private int _ClientCount = 0;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="RespListener"/> class with default settings.
        /// </summary>
        /// <param name="port">The port number to listen on. Defaults to 6379 (standard Redis port).</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the port is outside 0 to 65535.</exception>
        /// <remarks>
        /// The server will listen on all available network interfaces (IPAddress.Any).
        /// Call <see cref="StartAsync"/> to begin accepting client connections.
        /// </remarks>
        public RespListener(int port = 6379) : this(port, new RespListenerSettings())
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="RespListener"/> class.
        /// </summary>
        /// <param name="port">The port number to listen on.</param>
        /// <param name="settings">The listener settings.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the port is outside 0 to 65535.</exception>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public RespListener(int port, RespListenerSettings settings)
        {
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            _Port = port;
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _IsSubclass = GetType() != typeof(RespListener);
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets information about all currently connected clients.
        /// </summary>
        /// <returns>An array of ClientInfo objects representing all connected clients.</returns>
        /// <remarks>
        /// This method returns a snapshot of the connected clients, taken without a lock. It is weakly consistent: a
        /// client connecting or disconnecting during the call may or may not be included. The returned array is not
        /// modified by the server.
        /// </remarks>
        public ClientInfo[] RetrieveClients()
        {
            return _Clients.Values.ToArray();
        }

        /// <summary>
        /// Gets information about the connected clients that match a predicate.
        /// </summary>
        /// <param name="predicate">The filter, evaluated outside the listener's lock on a snapshot.</param>
        /// <returns>The matching clients.</returns>
        /// <exception cref="ArgumentNullException">Thrown when predicate is null.</exception>
        public ClientInfo[] RetrieveClients(Func<ClientInfo, bool> predicate)
        {
            if (predicate == null) throw new ArgumentNullException(nameof(predicate));
            return RetrieveClients().Where(predicate).ToArray();
        }

        /// <summary>
        /// Gets information about a specific client by its GUID.
        /// </summary>
        /// <param name="clientGuid">The GUID of the client to retrieve.</param>
        /// <returns>The ClientInfo object for the specified client, or null if not found.</returns>
        /// <remarks>
        /// This method is thread-safe, takes no lock, and returns null if the specified client is not connected.
        /// </remarks>
        public ClientInfo RetrieveClientByGuid(Guid clientGuid)
        {
            _Clients.TryGetValue(clientGuid, out ClientInfo clientInfo);
            return clientInfo;
        }

        /// <summary>
        /// Gets information about a specific client by its GUID, without a lock.
        /// </summary>
        /// <param name="clientGuid">The GUID of the client to retrieve.</param>
        /// <param name="client">The client when it is connected; otherwise null.</param>
        /// <returns>True when the client is connected.</returns>
        public bool TryRetrieveClient(Guid clientGuid, out ClientInfo client)
        {
            return _Clients.TryGetValue(clientGuid, out client);
        }

        /// <summary>
        /// Disconnects a specific client by its GUID.
        /// </summary>
        /// <param name="clientGuid">The GUID of the client to disconnect.</param>
        /// <returns>true if the client was found and disconnected; otherwise, false.</returns>
        /// <exception cref="ArgumentException">Thrown when clientGuid is empty.</exception>
        /// <remarks>
        /// The client is removed from the connected clients at once and its socket is shut down for sending, then
        /// closed. <see cref="ClientDisconnected"/> is raised once, from the connection's own task.
        /// </remarks>
        public bool DisconnectClientByGuid(Guid clientGuid)
        {
            return DisconnectClientByGuid(clientGuid, null);
        }

        /// <summary>
        /// Disconnects a specific client by its GUID, with the reason <see cref="ClientDisconnected"/> reports.
        /// </summary>
        /// <param name="clientGuid">The GUID of the client to disconnect.</param>
        /// <param name="reason">The reason; null for <c>Disconnected by server</c>.</param>
        /// <returns>true if the client was found and disconnected; otherwise, false.</returns>
        /// <exception cref="ArgumentException">Thrown when clientGuid is empty.</exception>
        public bool DisconnectClientByGuid(Guid clientGuid, string reason)
        {
            if (clientGuid == Guid.Empty) throw new ArgumentException("Client GUID cannot be empty.", nameof(clientGuid));

            if (!RemoveClient(clientGuid, out ClientInfo clientInfo)) return false;

            clientInfo.RequestClose(reason ?? ReasonServerDisconnect, RespTelemetry.CloseServerDisconnect);
            CloseSocket(clientInfo, true);
            return true;
        }

        /// <summary>
        /// Disconnects every connected client that matches a predicate, for example all connections of a tenant whose
        /// credential was revoked (see <see cref="ClientInfo.Metadata"/>).
        /// </summary>
        /// <param name="predicate">The filter, evaluated outside the listener's lock on a snapshot.</param>
        /// <param name="reason">The reason <see cref="ClientDisconnected"/> reports; null for <c>Disconnected by server</c>.</param>
        /// <returns>The number of clients disconnected.</returns>
        /// <exception cref="ArgumentNullException">Thrown when predicate is null.</exception>
        public int DisconnectClients(Func<ClientInfo, bool> predicate, string reason = null)
        {
            if (predicate == null) throw new ArgumentNullException(nameof(predicate));

            int closed = 0;
            foreach (ClientInfo client in RetrieveClients())
            {
                bool match;
                try
                {
                    match = predicate(client);
                }
                catch
                {
                    match = false;
                }

                if (match && DisconnectClientByGuid(client.GUID, reason)) closed++;
            }

            return closed;
        }

        /// <summary>
        /// Writes a final reply to a client, then disconnects it.
        /// </summary>
        /// <param name="clientGuid">The GUID of the client.</param>
        /// <param name="finalReply">The bytes to send before closing, for example <c>-ERR revoked\r\n</c>; may be empty.</param>
        /// <param name="flushTimeout">How long to wait for the reply to be written.</param>
        /// <param name="reason">The reason <see cref="ClientDisconnected"/> reports; null for <c>Disconnected by server</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the client was found and disconnected.</returns>
        /// <exception cref="ArgumentException">Thrown when clientGuid is empty.</exception>
        /// <remarks>
        /// The reply is written to <see cref="ClientInfo.Stream"/> directly. It cannot be ordered after replies the host
        /// still has queued: a host with its own output queue enqueues the error itself and calls
        /// <see cref="DisconnectClientByGuid(Guid)"/> once its queue drains.
        /// </remarks>
        public async Task<bool> DisconnectClientAsync(Guid clientGuid, ReadOnlyMemory<byte> finalReply, TimeSpan flushTimeout, string reason = null, CancellationToken token = default)
        {
            if (clientGuid == Guid.Empty) throw new ArgumentException("Client GUID cannot be empty.", nameof(clientGuid));

            if (!_Clients.TryGetValue(clientGuid, out ClientInfo client)) return false;

            if (finalReply.Length > 0)
            {
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    if (flushTimeout > TimeSpan.Zero) cts.CancelAfter(flushTimeout);
                    try
                    {
                        Stream stream = client.Stream;
                        if (stream != null)
                        {
                            await stream.WriteAsync(finalReply, cts.Token).ConfigureAwait(false);
                            await stream.FlushAsync(cts.Token).ConfigureAwait(false);
                        }
                    }
                    catch
                    {
                        // The reply could not be written in time; close anyway.
                    }
                }
            }

            DisconnectClientByGuid(clientGuid, reason);
            return true;
        }

        /// <summary>
        /// Starts the server and begins listening for client connections asynchronously.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token; cancelling it closes every connection.</param>
        /// <returns>A task representing the asynchronous start operation.</returns>
        /// <exception cref="InvalidOperationException">Thrown when TLS is enabled without a certificate that has a private key.</exception>
        /// <exception cref="SocketException">Thrown if the port is already in use or other socket errors occur.</exception>
        /// <remarks>
        /// This method starts the TCP listener and begins accepting client connections in the background.
        /// The method returns immediately after starting the listener; client connections are handled asynchronously.
        /// </remarks>
        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            if (_IsListening) return Task.CompletedTask;

            RespTlsSettings tls = _Settings.Tls;
            if (tls.Enabled && (tls.Certificate == null || !tls.Certificate.HasPrivateKey))
                throw new InvalidOperationException("TLS is enabled but Tls.Certificate is missing or has no private key.");

            _TcpListener = new TcpListener(_Settings.ListenAddress, _Port);
            if (_Settings.ListenAddress.AddressFamily == AddressFamily.InterNetworkV6 && _Settings.ListenAddress.Equals(IPAddress.IPv6Any))
            {
                try
                {
                    _TcpListener.Server.DualMode = true;
                }
                catch
                {
                    // Dual mode is not supported here: IPv6 only.
                }
            }

            _TcpListener.Start(_Settings.ListenBacklog);
            _Token = cancellationToken;
            _IsListening = true;
            RespInstrumentation.ListenerStarted();

            Log(SeverityEnum.Info, $"redis listener started on {_Settings.ListenAddress}:{_Port}{(tls.Enabled ? " (TLS)" : "")}");

            _ = Task.Run(() => AcceptClientsAsync());
            return Task.CompletedTask;
        }

        /// <summary>
        /// Stops the server and disconnects all clients.
        /// </summary>
        /// <remarks>
        /// This method stops accepting new connections and closes all existing client connections. Each connection
        /// raises <see cref="ClientDisconnected"/> once, with reason <c>Server shutdown</c>, from its own task; the
        /// method waits up to 5 seconds for them (it does not wait for a connection whose event handler called it).
        /// </remarks>
        public void Stop()
        {
            if (!_IsListening) return;

            _IsListening = false;
            RespInstrumentation.ListenerStopped();
            try
            {
                _TcpListener?.Stop();
            }
            catch
            {
            }

            List<ClientInfo> clients = new List<ClientInfo>();
            foreach (Guid guid in _Clients.Keys.ToArray())
            {
                if (RemoveClient(guid, out ClientInfo removed)) clients.Add(removed);
            }

            List<Task> closing = new List<Task>();
            Guid current = _DispatchingClient;
            foreach (ClientInfo client in clients)
            {
                client.RequestClose(ReasonServerShutdown, RespTelemetry.CloseServerShutdown);
                CloseSocket(client, false);
                if (client.GUID != current) closing.Add(client.Closed);
            }

            if (closing.Count > 0)
            {
                try
                {
                    Task.WaitAll(closing.ToArray(), _StopWait);
                }
                catch
                {
                }
            }

            Log(SeverityEnum.Info, "redis listener stopped");
        }

        /// <summary>
        /// Releases all resources used by the <see cref="RespListener"/>.
        /// </summary>
        /// <remarks>
        /// This method stops the server if it's running and disposes of the TCP listener.
        /// After calling this method, the instance cannot be reused.
        /// </remarks>
        public void Dispose()
        {
            Stop();
        }

        #endregion


        #region Private-Methods

        /// <summary>
        /// Removes a client from the registry. The single gate for every removal path, so a client is counted out once.
        /// </summary>
        /// <param name="clientGuid">The client.</param>
        /// <param name="client">The removed client, when this call removed it.</param>
        /// <returns>True when this call removed the client.</returns>
        private bool RemoveClient(Guid clientGuid, out ClientInfo client)
        {
            if (!_Clients.TryRemove(clientGuid, out client)) return false;
            Interlocked.Decrement(ref _ClientCount);
            return true;
        }

        /// <summary>
        /// Raises the <see cref="SimpleStringReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the simple string information.</param>
        protected virtual void OnSimpleStringReceived(RespDataReceivedEventArgs e) => SimpleStringReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="ErrorReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the error information.</param>
        protected virtual void OnErrorReceived(RespDataReceivedEventArgs e) => ErrorReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="IntegerReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the integer information.</param>
        protected virtual void OnIntegerReceived(RespDataReceivedEventArgs e) => IntegerReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="BulkStringReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the bulk string information.</param>
        protected virtual void OnBulkStringReceived(RespDataReceivedEventArgs e) => BulkStringReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="ArrayReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the array information.</param>
        protected virtual void OnArrayReceived(RespDataReceivedEventArgs e) => ArrayReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="NullReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the null value information.</param>
        protected virtual void OnNullReceived(RespDataReceivedEventArgs e) => NullReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="DoubleReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the double value information.</param>
        protected virtual void OnDoubleReceived(RespDataReceivedEventArgs e) => DoubleReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="BooleanReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the boolean value information.</param>
        protected virtual void OnBooleanReceived(RespDataReceivedEventArgs e) => BooleanReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="BigNumberReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the big number value information.</param>
        protected virtual void OnBigNumberReceived(RespDataReceivedEventArgs e) => BigNumberReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="BlobErrorReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the blob error information.</param>
        protected virtual void OnBlobErrorReceived(RespDataReceivedEventArgs e) => BlobErrorReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="VerbatimStringReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the verbatim string information.</param>
        protected virtual void OnVerbatimStringReceived(RespDataReceivedEventArgs e) => VerbatimStringReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="MapReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the map information.</param>
        protected virtual void OnMapReceived(RespDataReceivedEventArgs e) => MapReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="SetReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the set information.</param>
        protected virtual void OnSetReceived(RespDataReceivedEventArgs e) => SetReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="AttributeReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the attribute information.</param>
        protected virtual void OnAttributeReceived(RespDataReceivedEventArgs e) => AttributeReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="PushReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the push message information.</param>
        protected virtual void OnPushReceived(RespDataReceivedEventArgs e) => PushReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="DataReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the received data information.</param>
        protected virtual void OnDataReceived(RespDataReceivedEventArgs e) => DataReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="RequestReceived"/> event.
        /// </summary>
        /// <param name="e">The event data containing the request.</param>
        protected virtual void OnRequestReceived(RespRequestEventArgs e) => RequestReceived?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="RequestsParsed"/> event.
        /// </summary>
        /// <param name="e">The event data for the batch.</param>
        protected virtual void OnRequestsParsed(RespRequestsParsedEventArgs e) => RequestsParsed?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="ProtocolError"/> event.
        /// </summary>
        /// <param name="e">The event data for the error.</param>
        protected virtual void OnProtocolError(RespProtocolErrorEventArgs e) => ProtocolError?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="ClientConnected"/> event.
        /// </summary>
        /// <param name="e">The event data containing the client connection information.</param>
        protected virtual void OnClientConnected(ClientConnectedEventArgs e) => ClientConnected?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="ClientDisconnected"/> event.
        /// </summary>
        /// <param name="e">The event data containing the client disconnection information.</param>
        protected virtual void OnClientDisconnected(ClientDisconnectedEventArgs e) => ClientDisconnected?.Invoke(this, e);

        /// <summary>
        /// Raises the <see cref="ErrorOccurred"/> event.
        /// </summary>
        /// <param name="e">The event data containing the error information.</param>
        protected virtual void OnErrorOccurred(ErrorEventArgs e) => ErrorOccurred?.Invoke(this, e);

        /// <summary>
        /// Gets whether requests need <see cref="RespDataReceivedEventArgs"/>: someone subscribed to
        /// <see cref="ArrayReceived"/> or <see cref="DataReceived"/>, or a subclass may override their raise methods.
        /// </summary>
        internal bool NeedsDataEventArgs
        {
            get { return _IsSubclass || ArrayReceived != null || DataReceived != null; }
        }

        /// <summary>
        /// Marks the current thread as dispatching for a connection, so <see cref="Stop"/> called from a handler does
        /// not wait for that connection.
        /// </summary>
        internal static void EnterDispatch(Guid client)
        {
            _DispatchingClient = client;
        }

        /// <summary>
        /// Clears the mark set by <see cref="EnterDispatch"/>.
        /// </summary>
        internal static void ExitDispatch()
        {
            _DispatchingClient = Guid.Empty;
        }

        /// <summary>
        /// Raises the events for one request.
        /// </summary>
        internal void DispatchRequest(ClientInfo client, RespRequest request, byte[] messageBytes)
        {
            long dispatchStart = Stopwatch.GetTimestamp();
            Activity activity = RespInstrumentation.StartDispatch();
            if (activity != null) TagDispatchActivity(activity, client);
            Exception dispatchException = null;
            long size = request.Size;
            bool inline = request.IsInline;

            try
            {
                if (RequestReceived != null || _IsSubclass) OnRequestReceived(request.RequestEventArgs);

                if (NeedsDataEventArgs)
                {
                    int count = request.ArgumentCount;
                    List<byte[]> arguments = new List<byte[]>(count);
                    object[] values = _Settings.DecodeValues ? new object[count] : null;
                    for (int i = 0; i < count; i++)
                    {
                        byte[] argument;
                        if (request.IsOwned(i))
                        {
                            argument = request.PeekOwned(i);
                        }
                        else
                        {
                            ReadOnlySpan<byte> bytes = request.GetMemoryUnchecked(i).Span;
                            argument = bytes.Length == 0 ? Array.Empty<byte>() : GC.AllocateUninitializedArray<byte>(bytes.Length);
                            bytes.CopyTo(argument);
                        }

                        arguments.Add(argument);
                        if (values != null) values[i] = System.Text.Encoding.Latin1.GetString(argument);
                    }

                    RespDataReceivedEventArgs e = new RespDataReceivedEventArgs
                    {
                        DataType = RespDataType.Array,
                        ProtocolVersion = RespVersionEnum.RESP2,
                        ClientGUID = client.GUID,
                        Value = values,
                        Arguments = arguments,
                        IsInline = inline,
                        MessageSize = size,
                        MessageBytes = messageBytes
                    };

                    OnArrayReceived(e);
                    OnDataReceived(e);
                }
            }
            catch (Exception ex)
            {
                dispatchException = ex;
                OnErrorOccurredSafe(new ErrorEventArgs
                {
                    Message = "Error dispatching RESP message",
                    Exception = ex,
                    GUID = client.GUID
                });
            }
            finally
            {
                if (inline) RespInstrumentation.InlineRequestParsed();
                RespInstrumentation.DispatchCompleted(
                    activity,
                    dispatchStart,
                    TypeName(RespDataType.Array),
                    ProtocolName(RespVersionEnum.RESP2),
                    (int)Math.Min(size, Int32.MaxValue),
                    dispatchException != null ? RespTelemetry.OutcomeError : RespTelemetry.OutcomeOk,
                    dispatchException,
                    inline);
                activity?.Dispose();
            }
        }

        /// <summary>
        /// Raises the typed event for one value (Typed framing).
        /// </summary>
        internal void DispatchValue(ClientInfo client, byte prefix, object value, byte[] rawBytes, long size, byte[] messageBytes)
        {
            RespDataReceivedEventArgs e = new RespDataReceivedEventArgs
            {
                ClientGUID = client.GUID,
                Value = value,
                RawBytes = rawBytes,
                MessageSize = size,
                MessageBytes = messageBytes
            };

            long dispatchStart = Stopwatch.GetTimestamp();
            Activity activity = RespInstrumentation.StartDispatch();
            if (activity != null) TagDispatchActivity(activity, client);
            bool matched = false;
            Exception dispatchException = null;

            try
            {
                matched = Classify(e, prefix, value);
                if (matched)
                {
                    RaiseTyped(e);
                    OnDataReceived(e);
                }
            }
            catch (Exception ex)
            {
                dispatchException = ex;
                OnErrorOccurredSafe(new ErrorEventArgs
                {
                    Message = "Error dispatching RESP message",
                    Exception = ex,
                    GUID = client.GUID
                });
            }
            finally
            {
                bool typed = matched || dispatchException != null;
                string outcome = dispatchException != null
                    ? RespTelemetry.OutcomeError
                    : (matched ? RespTelemetry.OutcomeOk : RespTelemetry.OutcomeUnhandled);

                RespInstrumentation.DispatchCompleted(
                    activity,
                    dispatchStart,
                    typed ? TypeName(e.DataType) : RespTelemetry.Unknown,
                    typed ? ProtocolName(e.ProtocolVersion) : RespTelemetry.Unknown,
                    (int)Math.Min(size, Int32.MaxValue),
                    outcome,
                    dispatchException,
                    false);
                activity?.Dispose();
            }
        }

        /// <summary>
        /// Raises <see cref="RequestsParsed"/>, reporting handler exceptions through <see cref="ErrorOccurred"/>.
        /// </summary>
        internal void RaiseRequestsParsed(RespRequestsParsedEventArgs e)
        {
            if (RequestsParsed == null && !_IsSubclass) return;
            try
            {
                OnRequestsParsed(e);
            }
            catch (Exception ex)
            {
                OnErrorOccurredSafe(new ErrorEventArgs
                {
                    Message = "Error in RequestsParsed handler",
                    Exception = ex,
                    GUID = e.ClientGUID
                });
            }
        }

        /// <summary>
        /// Raises <see cref="ProtocolError"/>, reporting handler exceptions through <see cref="ErrorOccurred"/>.
        /// </summary>
        internal void RaiseProtocolError(RespProtocolErrorEventArgs e)
        {
            try
            {
                OnProtocolError(e);
            }
            catch (Exception ex)
            {
                OnErrorOccurredSafe(new ErrorEventArgs
                {
                    Message = "Error in ProtocolError handler",
                    Exception = ex,
                    GUID = e.ClientGUID
                });
            }
        }

        /// <summary>
        /// Logs Redis's cross-protocol scripting warning, at most once a minute per listener.
        /// </summary>
        internal void LogSecurityWarning(ClientInfo client)
        {
            long now = Stopwatch.GetTimestamp();
            long last = Interlocked.Read(ref _LastSecurityLog);
            long interval = (long)(_SecurityLogInterval.TotalSeconds * Stopwatch.Frequency);
            if (last != 0 && now - last < interval) return;
            if (Interlocked.CompareExchange(ref _LastSecurityLog, now, last) != last) return;

            string from = client.RemoteEndPoint != null
                ? "Connection from " + client.RemoteEndPoint.Address + ":" + client.RemoteEndPoint.Port + " aborted."
                : "Connection aborted.";
            Log(SeverityEnum.Warn, "Possible SECURITY ATTACK detected. It looks like somebody is sending POST or Host: commands to Redis. This is likely due to an attacker attempting to use Cross Protocol Scripting to compromise your Redis instance. " + from);
        }

        /// <summary>
        /// Logs at debug level.
        /// </summary>
        internal void LogDebug(string message)
        {
            Log(SeverityEnum.Debug, message);
        }

        /// <summary>
        /// Logs at warning level.
        /// </summary>
        internal void LogWarn(string message)
        {
            Log(SeverityEnum.Warn, message);
        }

        private void Log(SeverityEnum sev, string msg)
        {
            try
            {
                Logger?.Invoke(sev, msg);
            }
            catch
            {
            }
        }

        private void OnErrorOccurredSafe(ErrorEventArgs e)
        {
            try
            {
                OnErrorOccurred(e);
            }
            catch
            {
            }
        }

        private static void CloseSocket(ClientInfo client, bool graceful)
        {
            if (graceful)
            {
                try
                {
                    client.TcpClient.Client.Shutdown(SocketShutdown.Send);
                }
                catch
                {
                }
            }

            try
            {
                client.TcpClient.Close();
            }
            catch
            {
            }
        }

        private async Task AcceptClientsAsync()
        {
            // Each dispatched message starts its own trace; never inherit the caller's ambient span.
            Activity.Current = null;

            while (_IsListening)
            {
                try
                {
                    TcpClient tcpClient = await _TcpListener.AcceptTcpClientAsync().ConfigureAwait(false);

                    // Handle the client on its own task; a PROXY header and a TLS handshake are read there, off the accept loop.
                    _ = Task.Run(() => AcceptClientAsync(tcpClient));
                }
                catch (ObjectDisposedException)
                {
                    // Listener was stopped
                    break;
                }
                catch (Exception ex)
                {
                    if (!_IsListening) break;
                    RespInstrumentation.AcceptFailed(ex);

                    OnErrorOccurredSafe(new ErrorEventArgs
                    {
                        Message = "Error accepting client",
                        Exception = ex
                    });
                }
            }
        }

        private async Task AcceptClientAsync(TcpClient tcpClient)
        {
            if (!_IsListening)
            {
                tcpClient.Dispose();
                return;
            }

            if (_Settings.NoDelay)
            {
                try
                {
                    tcpClient.NoDelay = true;
                }
                catch
                {
                }
            }

            IPEndPoint remoteEndPoint;
            IPEndPoint localEndPoint;
            IPEndPoint socketLocalEndPoint;
            try
            {
                remoteEndPoint = (IPEndPoint)tcpClient.Client.RemoteEndPoint;
                localEndPoint = tcpClient.Client.LocalEndPoint as IPEndPoint;
                socketLocalEndPoint = localEndPoint;
            }
            catch
            {
                tcpClient.Dispose();
                return;
            }

            ProxyProtocolHeader proxyHeader = null;
            byte[] initialBytes = Array.Empty<byte>();

            ProxyProtocolSettings proxy = _ProxyProtocol;
            if (proxy.Enabled && proxy.IsTrusted(remoteEndPoint.Address))
            {
                try
                {
                    ProxyProtocolReadResult result = await ProxyProtocolReader.ReadAsync(tcpClient.GetStream(), proxy.HeaderTimeoutMs, _Token).ConfigureAwait(false);
                    if (result.Closed)
                    {
                        tcpClient.Dispose();
                        return;
                    }

                    proxyHeader = result.Header;
                    initialBytes = result.Remaining ?? Array.Empty<byte>();
                    if (proxyHeader != null && proxyHeader.SourceEndPoint != null) remoteEndPoint = proxyHeader.SourceEndPoint;
                    if (proxyHeader != null && proxyHeader.DestinationEndPoint != null) localEndPoint = proxyHeader.DestinationEndPoint;
                }
                catch (Exception ex)
                {
                    Log(SeverityEnum.Warn, $"closing connection from {remoteEndPoint}: {ex.Message}");
                    OnErrorOccurredSafe(new ErrorEventArgs
                    {
                        Message = "Rejected PROXY protocol header from " + remoteEndPoint,
                        Exception = ex
                    });
                    tcpClient.Dispose();
                    return;
                }
            }

            SslStream tlsStream = null;
            RespTlsSettings tls = _Settings.Tls;
            if (tls.Enabled)
            {
                tlsStream = await AuthenticateAsync(tcpClient, initialBytes, tls, remoteEndPoint).ConfigureAwait(false);
                if (tlsStream == null) return;
                initialBytes = Array.Empty<byte>();
            }

            Guid clientGuid = Guid.NewGuid();
            ClientInfo clientInfo = new ClientInfo(clientGuid, tcpClient, remoteEndPoint);
            clientInfo.ProxyHeader = proxyHeader;
            clientInfo.LocalEndPoint = localEndPoint;
            if (tlsStream != null) clientInfo.SetStream(tlsStream, true, tlsStream.RemoteCertificate);
            else clientInfo.SetStream(tcpClient.GetStream(), false, null);

            if (_Clients.TryAdd(clientGuid, clientInfo)) Interlocked.Increment(ref _ClientCount);

            RespInstrumentation.ConnectionAccepted(tlsStream != null);
            long connectionStart = Stopwatch.GetTimestamp();
            string closeReason = ReasonClientDisconnected;
            string telemetryReason = RespTelemetry.CloseClientClosed;
            CancellationTokenRegistration registration = default;

            try
            {
                if (_Token.CanBeCanceled) registration = _Token.Register(() => DisconnectClientByGuid(clientGuid, ReasonServerShutdown));

                OnClientConnected(new ClientConnectedEventArgs
                {
                    GUID = clientGuid,
                    RemoteEndPoint = remoteEndPoint,
                    LocalEndPoint = socketLocalEndPoint,
                    ConnectedUtc = clientInfo.ConnectedUtc,
                    ProxyHeader = proxyHeader,
                    Client = clientInfo,
                    IsTls = tlsStream != null,
                    TlsProtocol = tlsStream != null ? tlsStream.SslProtocol : SslProtocols.None,
                    ClientCertificate = tlsStream?.RemoteCertificate
                });

                // A listener stopped while ClientConnected ran has already closed this connection.
                if (_IsListening && clientInfo.CloseReason == null)
                {
                    RespConnectionHandler handler = new RespConnectionHandler(this, clientInfo, tlsStream, _Settings);
                    await handler.RunAsync(initialBytes).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException)
            {
                // The client reset the connection, or the server closed it.
                telemetryReason = RespTelemetry.CloseClientReset;
            }
            catch (Exception ex)
            {
                closeReason = ReasonConnectionError;
                telemetryReason = RespTelemetry.CloseError;
                RespInstrumentation.ClientFailed(ex);
                OnErrorOccurredSafe(new ErrorEventArgs
                {
                    Message = "Error handling client",
                    Exception = ex,
                    GUID = clientGuid
                });
            }
            finally
            {
                registration.Dispose();

                RemoveClient(clientGuid, out ClientInfo _);

                if (clientInfo.CloseReason != null)
                {
                    closeReason = clientInfo.CloseReason;
                    telemetryReason = clientInfo.CloseTelemetryReason ?? RespTelemetry.CloseServerDisconnect;
                }
                else if (!_IsListening)
                {
                    closeReason = ReasonServerShutdown;
                    telemetryReason = RespTelemetry.CloseServerShutdown;
                }

                try
                {
                    tlsStream?.Dispose();
                }
                catch
                {
                }

                try
                {
                    tcpClient.Dispose();
                }
                catch
                {
                }

                RespInstrumentation.ConnectionClosed(telemetryReason, connectionStart);

                try
                {
                    OnClientDisconnected(new ClientDisconnectedEventArgs
                    {
                        GUID = clientGuid,
                        RemoteEndPoint = clientInfo.RemoteEndPoint,
                        LocalEndPoint = socketLocalEndPoint,
                        Reason = closeReason
                    });
                }
                catch (Exception ex)
                {
                    Log(SeverityEnum.Warn, "ClientDisconnected handler failed: " + ex.Message);
                }

                clientInfo.MarkClosed();
            }
        }

        private async Task<SslStream> AuthenticateAsync(TcpClient tcpClient, byte[] initialBytes, RespTlsSettings tls, IPEndPoint remoteEndPoint)
        {
            Stream inner = tcpClient.GetStream();
            if (initialBytes != null && initialBytes.Length > 0) inner = new PrefixedStream(initialBytes, inner);

            SslStream ssl = new SslStream(inner, false);
            SslServerAuthenticationOptions options = new SslServerAuthenticationOptions
            {
                ServerCertificate = tls.Certificate,
                ClientCertificateRequired = tls.ClientCertificateRequired,
                EnabledSslProtocols = tls.EnabledProtocols,
                RemoteCertificateValidationCallback = tls.ClientCertificateValidation
            };

            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_Token))
            {
                cts.CancelAfter(tls.HandshakeTimeoutMs);
                try
                {
                    await ssl.AuthenticateAsServerAsync(options, cts.Token).ConfigureAwait(false);
                    return ssl;
                }
                catch (Exception ex)
                {
                    bool timeout = cts.IsCancellationRequested;
                    RespInstrumentation.TlsHandshakeFailed(timeout ? RespTelemetry.ErrorTimeout : RespTelemetry.ErrorFailed);
                    Log(SeverityEnum.Debug, "TLS handshake with " + remoteEndPoint + (timeout ? " timed out" : " failed: " + ex.Message));
                    try
                    {
                        ssl.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        tcpClient.Dispose();
                    }
                    catch
                    {
                    }

                    return null;
                }
            }
        }

        private static bool Classify(RespDataReceivedEventArgs e, byte prefix, object value)
        {
            if (value == null)
            {
                e.DataType = RespDataType.Null;
                e.ProtocolVersion = prefix == (byte)'_' ? RespVersionEnum.RESP3 : RespVersionEnum.RESP2;
                return true;
            }

            switch (prefix)
            {
                case (byte)'+': return Set(e, RespDataType.SimpleString, RespVersionEnum.RESP2);
                case (byte)'-': return Set(e, RespDataType.Error, RespVersionEnum.RESP2);
                case (byte)':': return value is long && Set(e, RespDataType.Integer, RespVersionEnum.RESP2);
                case (byte)'$': return Set(e, RespDataType.BulkString, RespVersionEnum.RESP2);
                case (byte)'*': return Set(e, RespDataType.Array, RespVersionEnum.RESP2);
                case (byte)',': return value is double && Set(e, RespDataType.Double, RespVersionEnum.RESP3);
                case (byte)'#': return value is bool && Set(e, RespDataType.Boolean, RespVersionEnum.RESP3);
                case (byte)'(': return Set(e, RespDataType.BigNumber, RespVersionEnum.RESP3);
                case (byte)'!': return Set(e, RespDataType.BlobError, RespVersionEnum.RESP3);
                case (byte)'=': return Set(e, RespDataType.VerbatimString, RespVersionEnum.RESP3);
                case (byte)'%': return Set(e, RespDataType.Map, RespVersionEnum.RESP3);
                case (byte)'~': return Set(e, RespDataType.Set, RespVersionEnum.RESP3);
                case (byte)'|': return Set(e, RespDataType.Attribute, RespVersionEnum.RESP3);
                case (byte)'>': return Set(e, RespDataType.Push, RespVersionEnum.RESP3);
                default: return false;
            }
        }

        private static bool Set(RespDataReceivedEventArgs e, RespDataType type, RespVersionEnum version)
        {
            e.DataType = type;
            e.ProtocolVersion = version;
            return true;
        }

        private void RaiseTyped(RespDataReceivedEventArgs e)
        {
            switch (e.DataType)
            {
                case RespDataType.SimpleString: OnSimpleStringReceived(e); break;
                case RespDataType.Error: OnErrorReceived(e); break;
                case RespDataType.Integer: OnIntegerReceived(e); break;
                case RespDataType.BulkString: OnBulkStringReceived(e); break;
                case RespDataType.Array: OnArrayReceived(e); break;
                case RespDataType.Null: OnNullReceived(e); break;
                case RespDataType.Double: OnDoubleReceived(e); break;
                case RespDataType.Boolean: OnBooleanReceived(e); break;
                case RespDataType.BigNumber: OnBigNumberReceived(e); break;
                case RespDataType.BlobError: OnBlobErrorReceived(e); break;
                case RespDataType.VerbatimString: OnVerbatimStringReceived(e); break;
                case RespDataType.Map: OnMapReceived(e); break;
                case RespDataType.Set: OnSetReceived(e); break;
                case RespDataType.Attribute: OnAttributeReceived(e); break;
                case RespDataType.Push: OnPushReceived(e); break;
            }
        }

        private static string TypeName(RespDataType type)
        {
            switch (type)
            {
                case RespDataType.SimpleString: return "SimpleString";
                case RespDataType.Error: return "Error";
                case RespDataType.Integer: return "Integer";
                case RespDataType.BulkString: return "BulkString";
                case RespDataType.Array: return "Array";
                case RespDataType.Null: return "Null";
                case RespDataType.Double: return "Double";
                case RespDataType.Boolean: return "Boolean";
                case RespDataType.BigNumber: return "BigNumber";
                case RespDataType.BlobError: return "BlobError";
                case RespDataType.VerbatimString: return "VerbatimString";
                case RespDataType.Map: return "Map";
                case RespDataType.Set: return "Set";
                case RespDataType.Attribute: return "Attribute";
                case RespDataType.Push: return "Push";
                default: return RespTelemetry.Unknown;
            }
        }

        private static string ProtocolName(RespVersionEnum version)
        {
            return version == RespVersionEnum.RESP3 ? "RESP3" : "RESP2";
        }

        private void TagDispatchActivity(Activity activity, ClientInfo clientInfo)
        {
            try
            {
                activity.SetTag(RespTelemetry.AttributeClientId, clientInfo.GUID.ToString());

                if (clientInfo.RemoteEndPoint != null)
                {
                    activity.SetTag(RespTelemetry.AttributeClientAddress, clientInfo.RemoteEndPoint.Address.ToString());
                    activity.SetTag(RespTelemetry.AttributeClientPort, clientInfo.RemoteEndPoint.Port);
                }
            }
            catch
            {
                // Best-effort span enrichment; never affects dispatch.
            }
        }

        #endregion

    }
}
