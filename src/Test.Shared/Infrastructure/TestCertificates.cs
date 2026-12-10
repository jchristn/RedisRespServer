namespace Test.Shared.Infrastructure
{
    using System;
    using System.Net;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// Self-signed certificates for the TLS cases, generated once per process with <see cref="CertificateRequest"/>.
    /// </summary>
    public static class TestCertificates
    {

        #region Public-Members

        /// <summary>
        /// Gets a server certificate for 127.0.0.1 and localhost, with its private key.
        /// </summary>
        public static X509Certificate2 Server
        {
            get { return _Server.Value; }
        }

        /// <summary>
        /// Gets a client certificate with its private key.
        /// </summary>
        public static X509Certificate2 Client
        {
            get { return _Client.Value; }
        }

        /// <summary>
        /// Gets the server certificate without its private key.
        /// </summary>
        public static X509Certificate2 ServerPublicOnly
        {
            get { return new X509Certificate2(_Server.Value.Export(X509ContentType.Cert)); }
        }

        #endregion


        #region Private-Members

        private static readonly Lazy<X509Certificate2> _Server = new Lazy<X509Certificate2>(() => Create("CN=127.0.0.1", true));
        private static readonly Lazy<X509Certificate2> _Client = new Lazy<X509Certificate2>(() => Create("CN=redisresp-test-client", false));

        #endregion


        #region Private-Methods

        private static X509Certificate2 Create(string subject, bool server)
        {
            using (RSA rsa = RSA.Create(2048))
            {
                CertificateRequest request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                OidCollection usages = new OidCollection();
                usages.Add(new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2"));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, false));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                if (server)
                {
                    SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
                    san.AddIpAddress(IPAddress.Loopback);
                    san.AddDnsName("localhost");
                    request.CertificateExtensions.Add(san.Build());
                }

                using (X509Certificate2 created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30)))
                {
                    // Round-trip through PFX so the key is usable by SslStream on every platform.
                    return new X509Certificate2(created.Export(X509ContentType.Pfx, "test"), "test", X509KeyStorageFlags.Exportable);
                }
            }
        }

        #endregion

    }
}
