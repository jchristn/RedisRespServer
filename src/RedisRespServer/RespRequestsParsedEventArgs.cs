namespace RedisResp
{
    using System;

    /// <summary>
    /// Event data for <see cref="RespListener.RequestsParsed"/>: the end of a batch of messages parsed from one read.
    /// </summary>
    /// <remarks>
    /// A host that buffers replies flushes them when this event is raised, so a pipeline of requests costs one send
    /// instead of one per request. The listener reuses one instance per connection: do not keep a reference to it
    /// after the handler returns.
    /// </remarks>
    public class RespRequestsParsedEventArgs : EventArgs
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the GUID of the client connection.
        /// </summary>
        public Guid ClientGUID { get; set; }

        /// <summary>
        /// Gets or sets the client connection.
        /// </summary>
        public ClientInfo Client { get; set; }

        /// <summary>
        /// Gets or sets the number of messages raised in the batch. Ignored requests (<c>*0</c>, <c>*-1</c>, blank
        /// inline lines) are not counted.
        /// </summary>
        public int Count { get; set; }

        /// <summary>
        /// Gets or sets the wire size in bytes of the messages raised in the batch.
        /// </summary>
        public long Bytes { get; set; }

        /// <summary>
        /// Gets or sets when the batch ended (UTC).
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        #endregion

    }
}
