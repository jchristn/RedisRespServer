namespace RedisResp
{
    using System;
    using System.Net;

    /// <summary>
    /// Settings for a <see cref="RespListener"/>: request framing, limits, protocol error handling, sockets, and TLS.
    /// </summary>
    /// <remarks>
    /// The listener reads <see cref="Framing"/>, <see cref="DecodeValues"/>, <see cref="RetainMessageBytes"/>,
    /// <see cref="ValidateBulkTerminator"/>, and <see cref="NoDelay"/> when a connection is accepted;
    /// <see cref="ListenAddress"/>, <see cref="ListenBacklog"/>, and <see cref="Tls"/> when it starts; and the limits
    /// (<see cref="MaxBulkLength"/>, <see cref="MaxBulkLengthProvider"/>, <see cref="MaxMultibulkLength"/>,
    /// <see cref="AuthenticationRequired"/>) on every header, so a host can change them at runtime.
    /// </remarks>
    public class RespListenerSettings
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets how requests are framed. Default <see cref="RespFramingEnum.Typed"/>.
        /// </summary>
        public RespFramingEnum Framing { get; set; } = RespFramingEnum.Typed;

        /// <summary>
        /// Gets or sets the largest bulk string a client may send, in bytes. Default 536870912 (512 MiB, Redis's
        /// <c>proto-max-bulk-len</c>). A longer bulk string is <c>Protocol error: invalid bulk length</c>.
        /// </summary>
        /// <remarks>
        /// A bulk string's array is allocated at its declared length when its length line arrives, so this value
        /// bounds what one header can make the server allocate. Lower it, or set <see cref="AuthenticationRequired"/>,
        /// on servers exposed to untrusted clients.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is not positive or is above <see cref="int.MaxValue"/>.</exception>
        public long MaxBulkLength
        {
            get { return _MaxBulkLength; }
            set
            {
                if (value < 1 || value > Int32.MaxValue) throw new ArgumentOutOfRangeException(nameof(MaxBulkLength), "MaxBulkLength must be between 1 and 2147483647.");
                _MaxBulkLength = value;
            }
        }

        /// <summary>
        /// Gets or sets a function called on every bulk header instead of reading <see cref="MaxBulkLength"/>, for
        /// hosts that change the limit at runtime (for example with <c>CONFIG SET proto-max-bulk-len</c>). Default null.
        /// </summary>
        public Func<long> MaxBulkLengthProvider { get; set; } = null;

        /// <summary>
        /// Gets or sets the largest element count of an array. Default <see cref="int.MaxValue"/>, Redis's only limit.
        /// A larger count is <c>Protocol error: invalid multibulk length</c>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 1.</exception>
        public int MaxMultibulkLength
        {
            get { return _MaxMultibulkLength; }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxMultibulkLength), "MaxMultibulkLength must be at least 1.");
                _MaxMultibulkLength = value;
            }
        }

        /// <summary>
        /// Gets or sets the size, in bytes, from which a request's bulk string is received into its own array rather than
        /// read from the shared receive buffer. Such an argument is handed over without a copy by
        /// <see cref="RespRequest.TakeArgument"/>; a smaller one is copied once. Default 16384; at least 1024.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 1024.</exception>
        public int OwnedBulkThreshold
        {
            get { return _OwnedBulkThreshold; }
            set
            {
                if (value < 1024) throw new ArgumentOutOfRangeException(nameof(OwnedBulkThreshold), "OwnedBulkThreshold must be at least 1024.");
                _OwnedBulkThreshold = value;
            }
        }

        /// <summary>
        /// Gets or sets a function that returns true when a connection must still authenticate. For such a
        /// connection Redis's unauthenticated limits apply: an array of more than 10 elements or a bulk string longer
        /// than 16384 bytes is a protocol error. Default null (never).
        /// </summary>
        /// <remarks>
        /// The function is called while a request is parsed, which for a host that runs requests asynchronously may be
        /// before an earlier <c>AUTH</c> in the same pipeline has run. Redis evaluates it after earlier requests ran.
        /// </remarks>
        public Func<Guid, bool> AuthenticationRequired { get; set; } = null;

        /// <summary>
        /// Gets or sets whether a request whose command is <c>POST</c> or <c>Host:</c> closes the connection without a
        /// reply, as Redis does to stop cross-protocol scripting. Default true.
        /// </summary>
        public bool CloseOnCrossProtocolCommands { get; set; } = true;

        /// <summary>
        /// Gets or sets how long a host that set <see cref="RespProtocolErrorEventArgs.Handled"/> may take to close the
        /// connection before the listener closes it. Default 30 seconds. When no subscriber handles the error, the
        /// listener writes the reply and closes the connection once the client has closed or within one second.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is not positive.</exception>
        public TimeSpan ProtocolErrorCloseTimeout
        {
            get { return _ProtocolErrorCloseTimeout; }
            set
            {
                if (value <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ProtocolErrorCloseTimeout), "ProtocolErrorCloseTimeout must be positive.");
                _ProtocolErrorCloseTimeout = value;
            }
        }

        /// <summary>
        /// Gets or sets whether requests also carry their arguments as Latin-1 strings (one character per byte) in
        /// <see cref="RespDataReceivedEventArgs.Value"/>. Default false: requests have <c>Value = null</c>, and their
        /// arguments are read as bytes from <see cref="RespDataReceivedEventArgs.Arguments"/> or, without copies, from
        /// <see cref="RespListener.RequestReceived"/>. Turning it on costs one string, at two bytes per byte, per
        /// argument. Values that are not requests are always decoded.
        /// </summary>
        public bool DecodeValues { get; set; } = false;

        /// <summary>
        /// Gets or sets whether <see cref="RespDataReceivedEventArgs.MessageBytes"/> holds a copy of each message's wire
        /// bytes. Default true. <see cref="RespDataReceivedEventArgs.MessageSize"/> is always set.
        /// </summary>
        public bool RetainMessageBytes { get; set; } = true;

        /// <summary>
        /// Gets or sets whether the two bytes after a bulk string must be CRLF and every header line must end in CRLF.
        /// Default false, as Redis, which skips the two bytes unchecked and accepts any byte after a header's CR. When
        /// true, a misframed bulk string is <c>Protocol error: invalid bulk length</c> (a misframed array count line is
        /// <c>Protocol error: invalid multibulk length</c>). Proxies that must not forward misframed bytes enable it.
        /// </summary>
        public bool ValidateBulkTerminator { get; set; } = false;

        /// <summary>
        /// Gets or sets the address to listen on. Default <see cref="IPAddress.Any"/>. <see cref="IPAddress.IPv6Any"/>
        /// listens on IPv6 and, where the operating system supports dual mode, IPv4.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when the value is null.</exception>
        public IPAddress ListenAddress
        {
            get { return _ListenAddress; }
            set { _ListenAddress = value ?? throw new ArgumentNullException(nameof(ListenAddress)); }
        }

        /// <summary>
        /// Gets or sets the listen backlog: connections the operating system queues before they are accepted. Default 512.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 1.</exception>
        public int ListenBacklog
        {
            get { return _ListenBacklog; }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(ListenBacklog), "ListenBacklog must be at least 1.");
                _ListenBacklog = value;
            }
        }

        /// <summary>
        /// Gets or sets whether accepted sockets disable Nagle's algorithm (<c>TCP_NODELAY</c>), so a reply written in
        /// more than one send is not delayed. Default true.
        /// </summary>
        public bool NoDelay { get; set; } = true;

        /// <summary>
        /// Gets or sets the TLS settings. Off by default.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when the value is null.</exception>
        public RespTlsSettings Tls
        {
            get { return _Tls; }
            set { _Tls = value ?? throw new ArgumentNullException(nameof(Tls)); }
        }

        #endregion


        #region Private-Members

        private long _MaxBulkLength = 536870912;
        private int _MaxMultibulkLength = Int32.MaxValue;
        private int _OwnedBulkThreshold = 16384;
        private TimeSpan _ProtocolErrorCloseTimeout = TimeSpan.FromSeconds(30);
        private IPAddress _ListenAddress = IPAddress.Any;
        private int _ListenBacklog = 512;
        private RespTlsSettings _Tls = new RespTlsSettings();

        #endregion


        #region Public-Methods

        /// <summary>
        /// Returns the bulk length limit in effect now: <see cref="MaxBulkLengthProvider"/> when set, otherwise
        /// <see cref="MaxBulkLength"/>.
        /// </summary>
        /// <returns>The largest bulk string length accepted, in bytes.</returns>
        public long GetMaxBulkLength()
        {
            Func<long> provider = MaxBulkLengthProvider;
            if (provider != null)
            {
                try
                {
                    long value = provider();
                    if (value > 0) return value;
                }
                catch
                {
                    // A failing provider falls back to the static limit.
                }
            }

            return _MaxBulkLength;
        }

        #endregion

    }
}
