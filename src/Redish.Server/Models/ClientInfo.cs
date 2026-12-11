namespace Redish.Server.Models
{
    using System;
    using RedisResp;

    /// <summary>
    /// Represents information about a connected Redis client.
    /// </summary>
    /// <remarks>
    /// This class stores client-specific information used by administrative
    /// commands such as CLIENT SETNAME, CLIENT SETINFO, and CLIENT ID.
    /// It tracks client metadata, connection details, and protocol version.
    /// </remarks>
    public class ClientInfo
    {
        /// <summary>
        /// Gets or sets the unique client identifier assigned by the server.
        /// </summary>
        /// <value>The client ID, automatically assigned when the client connects.</value>
        public long ClientId { get; set; }

        /// <summary>
        /// Gets or sets the client name set by CLIENT SETNAME command.
        /// </summary>
        /// <value>The client name or null if not set.</value>
        public string? Name { get; set; }

        /// <summary>
        /// Gets or sets the client library name set by CLIENT SETINFO command.
        /// </summary>
        /// <value>The library name or null if not set.</value>
        public string? LibraryName { get; set; }

        /// <summary>
        /// Gets or sets the client library version set by CLIENT SETINFO command.
        /// </summary>
        /// <value>The library version or null if not set.</value>
        public string? LibraryVersion { get; set; }

        /// <summary>
        /// Gets or sets the time when the client connected.
        /// </summary>
        /// <value>The connection timestamp in UTC.</value>
        public DateTime ConnectedAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Gets or sets the RESP protocol version negotiated with this client.
        /// </summary>
        /// <value>The RESP version, defaults to RESP2.</value>
        public RespVersionEnum RespVersion { get; set; } = RespVersionEnum.RESP2;

        /// <summary>
        /// Gets or sets the currently selected database index for this client.
        /// </summary>
        /// <value>The database index (default: 0).</value>
        public int SelectedDatabase { get; set; } = 0;

        /// <summary>
        /// Gets or sets the time of the last interaction with this client.
        /// </summary>
        /// <value>The last activity timestamp in UTC.</value>
        public DateTime LastActivityUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Gets or sets the authenticated user, or null while the connection has not authenticated.
        /// </summary>
        public Redish.Server.Security.AclUser? User { get; set; }

        /// <summary>
        /// Gets or sets whether the connection closes once its pending replies are written (QUIT).
        /// </summary>
        public bool CloseAfterReplies { get; set; }

        /// <summary>
        /// Gets or sets the last command executed by this client.
        /// </summary>
        /// <value>The last command string or null if no command has been executed.</value>
        public string? LastCommand { get; set; }

        /// <summary>
        /// Gets or sets the client's address as Redis reports it (<c>addr</c>): ip:port, captured at connect.
        /// </summary>
        /// <value>The remote address.</value>
        public string Address { get; set; } = "unknown:0";

        /// <summary>
        /// Gets or sets the local address the client connected to (<c>laddr</c>): ip:port, captured at connect.
        /// </summary>
        /// <value>The local address.</value>
        public string LocalAddress { get; set; } = "unknown:0";

        /// <summary>
        /// Gets or sets the listener's record of the connection, from the connect event.
        /// </summary>
        /// <value>The connection, or null.</value>
        public RedisResp.ClientInfo? Connection { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientInfo"/> class.
        /// </summary>
        /// <remarks>
        /// Creates a new ClientInfo instance with default values.
        /// The connection time is set to the current UTC time.
        /// </remarks>
        public ClientInfo()
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientInfo"/> class with the specified client ID.
        /// </summary>
        /// <param name="clientId">The unique client identifier.</param>
        public ClientInfo(long clientId)
        {
            ClientId = clientId;
        }
    }
}