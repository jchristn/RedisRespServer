namespace Redish.Server.Settings
{
    using System;

    /// <summary>
    /// TLS settings for the RESP listener. Off by default.
    /// </summary>
    public class TlsSettings
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets whether clients must connect with TLS. Default false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Gets or sets the path of the server certificate, a PKCS#12 (.pfx) file with its private key.
        /// </summary>
        public string? CertificateFile { get; set; } = null;

        /// <summary>
        /// Gets or sets the password of <see cref="CertificateFile"/>, or null for none.
        /// </summary>
        public string? CertificatePassword { get; set; } = null;

        /// <summary>
        /// Gets or sets how long a client has to complete the TLS handshake, in milliseconds. Default 10000.
        /// </summary>
        public int HandshakeTimeoutMs
        {
            get => _HandshakeTimeoutMs;
            set => _HandshakeTimeoutMs = (value < 100 ? throw new ArgumentOutOfRangeException(nameof(HandshakeTimeoutMs), "HandshakeTimeoutMs must be at least 100.") : value);
        }

        #endregion


        #region Private-Members

        private int _HandshakeTimeoutMs = 10000;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="TlsSettings"/> class.
        /// </summary>
        public TlsSettings()
        {
        }

        #endregion

    }
}
