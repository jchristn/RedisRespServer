namespace RedisResp
{
    using System;
    using System.Net;
    using System.Security.Authentication;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// Provides data for events raised when a client connects to the server.
    /// </summary>
    /// <remarks>
    /// This event argument class contains information about a newly connected client,
    /// including the unique client identifier, remote endpoint, and connection timestamp.
    /// It is used by the ClientConnected event in the RespListener.
    /// </remarks>
    public class ClientConnectedEventArgs : EventArgs
    {
        /// <summary>
        /// Gets or sets the unique identifier for the connected client.
        /// </summary>
        /// <value>A GUID uniquely identifying the client session.</value>
        public Guid GUID { get; set; }

        /// <summary>
        /// Gets or sets the remote endpoint information of the connected client.
        /// </summary>
        /// <value>The IP address and port of the client connection.</value>
        public IPEndPoint RemoteEndPoint { get; set; }

        /// <summary>
        /// Gets or sets the timestamp when the client connected.
        /// </summary>
        /// <value>The UTC timestamp of the connection establishment.</value>
        public DateTime ConnectedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Gets or sets the PROXY protocol header the connection started with, or null for a direct client.
        /// When a header carried a client address, <see cref="RemoteEndPoint"/> is that address.
        /// </summary>
        /// <value>The PROXY protocol header, or null.</value>
        public ProxyProtocolHeader ProxyHeader { get; set; } = null;

        /// <summary>
        /// Gets or sets the local endpoint of the socket the client connected to: the listener's address and port.
        /// A host with several listeners can tell them apart without a lookup.
        /// </summary>
        /// <value>The socket's local endpoint, or null when it could not be read.</value>
        /// <remarks>
        /// With PROXY protocol this is still the socket's own address (the proxy's connection to this server). The
        /// address the original client connected to is <see cref="ProxyProtocolHeader.DestinationEndPoint"/>, which
        /// is also what <see cref="ClientInfo.LocalEndPoint"/> reports.
        /// </remarks>
        public IPEndPoint LocalEndPoint { get; set; } = null;

        /// <summary>
        /// Gets or sets the client: the same object <see cref="RespListener.RetrieveClientByGuid"/> returns, so a host
        /// can attach state to <see cref="ClientInfo.Metadata"/> at connect time without a lookup.
        /// </summary>
        /// <value>The connected client.</value>
        public ClientInfo Client { get; set; } = null;

        /// <summary>
        /// Gets or sets whether the connection uses TLS.
        /// </summary>
        /// <value>True for a TLS connection.</value>
        public bool IsTls { get; set; } = false;

        /// <summary>
        /// Gets or sets the negotiated TLS protocol, or <see cref="SslProtocols.None"/> for a plain connection.
        /// </summary>
        /// <value>The negotiated protocol.</value>
        public SslProtocols TlsProtocol { get; set; } = SslProtocols.None;

        /// <summary>
        /// Gets or sets the certificate the client presented during the TLS handshake, or null when none was presented.
        /// </summary>
        /// <value>The client certificate, or null.</value>
        public X509Certificate ClientCertificate { get; set; } = null;
    }
}