namespace Test.Shared.Infrastructure
{
    using System;
    using System.Net.Sockets;
    using System.Threading.Tasks;

    /// <summary>
    /// The pinned Redis the byte-exact protocol vectors are checked against first: <c>redis:8.12.1</c>, by default on
    /// <c>127.0.0.1:6391</c> (start it with <c>docker compose -f docker/compose.test.yaml up -d --wait</c>), or the
    /// endpoint in the environment variable <c>REDISRESP_TEST_REDIS</c>. When it is not reachable, the library half of
    /// each vector still runs.
    /// </summary>
    public static class RedisReference
    {

        #region Public-Members

        /// <summary>
        /// Gets the endpoint, <c>host:port</c>.
        /// </summary>
        public static string Endpoint
        {
            get
            {
                string value = Environment.GetEnvironmentVariable("REDISRESP_TEST_REDIS");
                return String.IsNullOrWhiteSpace(value) ? "127.0.0.1:6391" : value.Trim();
            }
        }

        #endregion


        #region Private-Members

        private static readonly object _Lock = new object();
        private static bool? _Available = null;

        #endregion


        #region Public-Methods

        /// <summary>
        /// Probes the endpoint once with a 2-second TCP connect and caches the result.
        /// </summary>
        /// <returns>True when the reference Redis is reachable.</returns>
        public static bool IsAvailable()
        {
            lock (_Lock)
            {
                if (_Available.HasValue) return _Available.Value;
                _Available = Probe(Endpoint);
                return _Available.Value;
            }
        }

        #endregion


        #region Private-Methods

        private static bool Probe(string endpoint)
        {
            try
            {
                string[] parts = endpoint.Split(':');
                using (TcpClient client = new TcpClient())
                {
                    Task connect = client.ConnectAsync(parts[0], Int32.Parse(parts[1]));
                    return connect.Wait(TimeSpan.FromSeconds(2)) && client.Connected;
                }
            }
            catch
            {
                return false;
            }
        }

        #endregion

    }
}
