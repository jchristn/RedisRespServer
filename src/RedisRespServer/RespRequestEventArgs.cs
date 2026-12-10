namespace RedisResp
{
    using System;

    /// <summary>
    /// Event data for <see cref="RespListener.RequestReceived"/>: one client request as a view over the receive buffer.
    /// </summary>
    /// <remarks>
    /// The listener reuses instances. The request is valid only until the <see cref="RespListener.RequestsParsed"/>
    /// event of its batch has been raised; see <see cref="RespRequest"/>.
    /// </remarks>
    public class RespRequestEventArgs : EventArgs
    {

        #region Public-Members

        /// <summary>
        /// Gets the GUID of the client connection.
        /// </summary>
        public Guid ClientGUID { get; internal set; }

        /// <summary>
        /// Gets the client connection.
        /// </summary>
        public ClientInfo Client { get; internal set; }

        /// <summary>
        /// Gets the request.
        /// </summary>
        public RespRequest Request { get; internal set; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance.
        /// </summary>
        internal RespRequestEventArgs()
        {
        }

        #endregion

    }
}
