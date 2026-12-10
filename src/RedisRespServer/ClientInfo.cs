namespace RedisResp
{
    using System;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Contains information about a connected client.
    /// </summary>
    /// <remarks>
    /// This class stores all relevant information about a client connection,
    /// including the unique identifier, TCP client connection, and remote endpoint.
    /// It is used internally by RespListener for client management. Hosts write replies to <see cref="Stream"/>.
    /// </remarks>
    public class ClientInfo
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the unique identifier for the client.
        /// </summary>
        /// <value>A GUID uniquely identifying the client session.</value>
        public Guid GUID { get; set; }

        /// <summary>
        /// Gets or sets the TCP client connection.
        /// </summary>
        /// <value>The underlying TcpClient connection. Write replies to <see cref="Stream"/>, not to this client's
        /// stream, so that TLS connections work.</value>
        public TcpClient TcpClient { get; set; }

        /// <summary>
        /// Gets or sets the remote endpoint information of the client.
        /// </summary>
        /// <value>The IP address and port of the client connection.</value>
        public IPEndPoint RemoteEndPoint { get; set; }

        /// <summary>
        /// Gets or sets the local endpoint the client connected to: the socket's local address, or the PROXY header's
        /// destination when one was received.
        /// </summary>
        public IPEndPoint LocalEndPoint { get; set; } = null;

        /// <summary>
        /// Gets or sets the PROXY protocol header the connection started with, or null for a direct client.
        /// When a header carried a client address, <see cref="RemoteEndPoint"/> is that address and
        /// <see cref="ProxyProtocolHeader.DestinationEndPoint"/> is the address the client connected to on the proxy.
        /// </summary>
        /// <value>The PROXY protocol header, or null.</value>
        public ProxyProtocolHeader ProxyHeader { get; set; } = null;

        /// <summary>
        /// Gets or sets the timestamp when the client connected.
        /// </summary>
        /// <value>The UTC timestamp of the connection establishment.</value>
        public DateTime ConnectedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Gets or sets the client name as set by the CLIENT SETNAME command.
        /// </summary>
        /// <value>The name assigned to the client, or null if no name has been set.</value>
        public string Name { get; set; }

        /// <summary>
        /// Gets the stream replies must be written to: the connection's <see cref="NetworkStream"/>, or its
        /// <see cref="System.Net.Security.SslStream"/> under TLS.
        /// </summary>
        /// <remarks>
        /// The listener reads from the same stream on the connection's read loop; one writer at a time may write to it
        /// concurrently with that read.
        /// </remarks>
        public Stream Stream
        {
            get
            {
                if (_Stream != null) return _Stream;
                try
                {
                    return TcpClient?.GetStream();
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Gets whether the connection is served over TLS.
        /// </summary>
        public bool IsTls
        {
            get { return _IsTls; }
        }

        /// <summary>
        /// Gets the client's certificate when the connection is served over TLS and the client presented one; otherwise null.
        /// </summary>
        public X509Certificate RemoteCertificate
        {
            get { return _RemoteCertificate; }
        }

        /// <summary>
        /// Gets a task that completes (never faults) once the connection's read loop has ended and its socket is closed,
        /// after <see cref="RespListener.ClientDisconnected"/> was raised.
        /// </summary>
        public Task Closed
        {
            get { return _Closed.Task; }
        }

        /// <summary>
        /// Gets a dictionary for the host's own tags on the connection (user, tenant, credential, and so on), for
        /// example to select connections with <see cref="RespListener.DisconnectClients"/>. The listener never reads it.
        /// </summary>
        public ConcurrentDictionary<string, object> Metadata
        {
            get { return _Metadata; }
        }

        #endregion


        #region Private-Members

        private Stream _Stream = null;
        private bool _IsTls = false;
        private X509Certificate _RemoteCertificate = null;
        private readonly TaskCompletionSource<bool> _Closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<string, object> _Metadata = new ConcurrentDictionary<string, object>();
        private string _CloseReason = null;
        private string _CloseTelemetryReason = null;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientInfo"/> class.
        /// </summary>
        /// <param name="guid">The unique identifier for the client.</param>
        /// <param name="tcpClient">The TCP client connection.</param>
        /// <param name="remoteEndPoint">The remote endpoint of the client.</param>
        /// <exception cref="ArgumentNullException">Thrown when tcpClient or remoteEndPoint is null.</exception>
        /// <remarks>
        /// Creates a new client info instance with the specified connection details.
        /// The connected timestamp is automatically set to the current UTC time.
        /// </remarks>
        public ClientInfo(Guid guid, TcpClient tcpClient, IPEndPoint remoteEndPoint)
        {
            GUID = guid;
            TcpClient = tcpClient ?? throw new ArgumentNullException(nameof(tcpClient));
            RemoteEndPoint = remoteEndPoint ?? throw new ArgumentNullException(nameof(remoteEndPoint));
            ConnectedUtc = DateTime.UtcNow;
        }

        #endregion


        #region Private-Methods

        /// <summary>
        /// Gets or sets the size of the connection's receive buffer, for tests and diagnostics.
        /// </summary>
        internal int ReceiveBufferBytes { get; set; } = 0;

        /// <summary>
        /// Sets the stream replies are written to and whether it is a TLS stream.
        /// </summary>
        internal void SetStream(Stream stream, bool isTls, X509Certificate remoteCertificate)
        {
            _Stream = stream;
            _IsTls = isTls;
            _RemoteCertificate = remoteCertificate;
        }

        /// <summary>
        /// Records why the server is closing the connection. The first reason wins.
        /// </summary>
        /// <returns>True when this call set the reason.</returns>
        internal bool RequestClose(string reason, string telemetryReason)
        {
            if (Interlocked.CompareExchange(ref _CloseReason, reason, null) != null) return false;
            Volatile.Write(ref _CloseTelemetryReason, telemetryReason);
            return true;
        }

        /// <summary>
        /// Gets the reason recorded by <see cref="RequestClose"/>, or null.
        /// </summary>
        internal string CloseReason
        {
            get { return Volatile.Read(ref _CloseReason); }
        }

        /// <summary>
        /// Gets the telemetry close reason recorded by <see cref="RequestClose"/>, or null.
        /// </summary>
        internal string CloseTelemetryReason
        {
            get { return Volatile.Read(ref _CloseTelemetryReason); }
        }

        /// <summary>
        /// Completes <see cref="Closed"/>.
        /// </summary>
        internal void MarkClosed()
        {
            _Closed.TrySetResult(true);
        }

        #endregion

    }
}
