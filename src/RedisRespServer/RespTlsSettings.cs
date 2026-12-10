namespace RedisResp
{
    using System;
    using System.Net.Security;
    using System.Security.Authentication;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// TLS settings for a <see cref="RespListener"/>. Off by default.
    /// </summary>
    /// <remarks>
    /// One listener serves one port, plain or TLS. A server that offers both runs two listeners, as Redis does with
    /// <c>port</c> and <c>tls-port</c>. When TLS is enabled, hosts must write replies to <see cref="ClientInfo.Stream"/>.
    /// Unlike Redis's <c>tls-auth-clients</c> (default yes), client certificates are not required by default.
    /// </remarks>
    public class RespTlsSettings
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets whether connections are served over TLS. Default false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Gets or sets the server certificate, which must have a private key. Required when <see cref="Enabled"/> is true.
        /// </summary>
        public X509Certificate2 Certificate { get; set; } = null;

        /// <summary>
        /// Gets or sets how long a client has to complete the TLS handshake, in milliseconds. Default 10000, minimum 100.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is below 100.</exception>
        public int HandshakeTimeoutMs
        {
            get { return _HandshakeTimeoutMs; }
            set
            {
                if (value < 100) throw new ArgumentOutOfRangeException(nameof(HandshakeTimeoutMs), "HandshakeTimeoutMs must be at least 100.");
                _HandshakeTimeoutMs = value;
            }
        }

        /// <summary>
        /// Gets or sets whether clients must present a certificate. Default false.
        /// </summary>
        public bool ClientCertificateRequired { get; set; } = false;

        /// <summary>
        /// Gets or sets the callback that validates client certificates. Null uses the operating system's validation.
        /// </summary>
        public RemoteCertificateValidationCallback ClientCertificateValidation { get; set; } = null;

        /// <summary>
        /// Gets or sets the TLS protocol versions to allow. Default <see cref="SslProtocols.None"/>, which lets the
        /// operating system choose.
        /// </summary>
        public SslProtocols EnabledProtocols { get; set; } = SslProtocols.None;

        #endregion


        #region Private-Members

        private int _HandshakeTimeoutMs = 10000;

        #endregion

    }
}
