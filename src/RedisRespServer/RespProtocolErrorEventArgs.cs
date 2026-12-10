namespace RedisResp
{
    using System;
    using System.Net;

    /// <summary>
    /// Event data for <see cref="RespListener.ProtocolError"/>: a client sent bytes that are not a valid request.
    /// </summary>
    /// <remarks>
    /// The event is raised on the connection's read loop after every earlier request of the connection was raised,
    /// and after <see cref="RespListener.RequestsParsed"/> for them. Nothing the client sent after the bad bytes is
    /// parsed. If no subscriber sets <see cref="Handled"/>, the listener writes <see cref="Reply"/> to the client and
    /// closes the connection. A host that answers requests asynchronously sets <see cref="Handled"/>, sends
    /// <see cref="Reply"/> after its replies to the earlier requests, and then calls
    /// <see cref="RespListener.DisconnectClientByGuid(System.Guid)"/>; if it does not close the connection within
    /// <see cref="RespListenerSettings.ProtocolErrorCloseTimeout"/>, the listener closes it.
    /// </remarks>
    public class RespProtocolErrorEventArgs : EventArgs
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the GUID of the client connection.
        /// </summary>
        public Guid ClientGUID { get; set; }

        /// <summary>
        /// Gets or sets the client's remote endpoint.
        /// </summary>
        public IPEndPoint RemoteEndPoint { get; set; }

        /// <summary>
        /// Gets or sets the kind of error.
        /// </summary>
        public RespProtocolErrorEnum Kind { get; set; } = RespProtocolErrorEnum.None;

        /// <summary>
        /// Gets or sets Redis's error text without the <c>-ERR </c> prefix and without CRLF, for example
        /// <c>Protocol error: invalid bulk length</c>. Null for <see cref="RespProtocolErrorEnum.SecurityWarning"/>.
        /// </summary>
        public string Message { get; set; } = null;

        /// <summary>
        /// Gets or sets the exact reply bytes Redis sends, for example
        /// <c>-ERR Protocol error: invalid bulk length\r\n</c>. Empty (never null) for
        /// <see cref="RespProtocolErrorEnum.SecurityWarning"/>, which closes without a reply.
        /// </summary>
        public byte[] Reply
        {
            get { return _Reply; }
            set { _Reply = value ?? Array.Empty<byte>(); }
        }

        /// <summary>
        /// Gets or sets whether a subscriber takes over sending <see cref="Reply"/> and closing the connection.
        /// </summary>
        public bool Handled { get; set; } = false;

        /// <summary>
        /// Gets or sets when the error was detected (UTC).
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        #endregion


        #region Private-Members

        private byte[] _Reply = Array.Empty<byte>();

        #endregion

    }
}
