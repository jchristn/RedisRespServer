namespace Test.Shared.Infrastructure
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;

    /// <summary>
    /// A host that answers PING, ECHO, SET, and GET (other commands get an error) from <see cref="RespListener.RequestReceived"/> into a per-connection
    /// <see cref="RespReplyBuffer"/> and flushes it on <see cref="RespListener.RequestsParsed"/>: one write per batch.
    /// </summary>
    public sealed class BatchingHost : IDisposable
    {

        #region Public-Members

        /// <summary>
        /// Gets the listener.
        /// </summary>
        public RespListener Listener
        {
            get { return _Listener; }
        }

        /// <summary>
        /// Gets the port.
        /// </summary>
        public int Port
        {
            get { return _Port; }
        }

        /// <summary>
        /// Gets the number of flushes.
        /// </summary>
        public int Flushes
        {
            get { return Volatile.Read(ref _Flushes); }
        }

        /// <summary>
        /// Gets the number of requests answered.
        /// </summary>
        public int Requests
        {
            get { return Volatile.Read(ref _Requests); }
        }

        /// <summary>
        /// Gets the Count of every RequestsParsed event, in order.
        /// </summary>
        public IReadOnlyList<int> BatchCounts
        {
            get { lock (_Lock) { return _BatchCounts.ToList(); } }
        }

        #endregion


        #region Private-Members

        private static readonly byte[] _Pong = System.Text.Encoding.ASCII.GetBytes("+PONG\r\n");

        private readonly RespListener _Listener;
        private readonly int _Port;
        private readonly object _Lock = new object();
        private readonly List<int> _BatchCounts = new List<int>();
        private readonly ConcurrentDictionary<Guid, RespReplyBuffer> _Buffers = new ConcurrentDictionary<Guid, RespReplyBuffer>();
        private readonly ConcurrentDictionary<string, byte[]> _Store = new ConcurrentDictionary<string, byte[]>();
        private int _Flushes = 0;
        private int _Requests = 0;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Creates a host on a free port.
        /// </summary>
        /// <param name="settings">Listener settings, or null for the defaults.</param>
        public BatchingHost(RespListenerSettings settings = null)
        {
            _Port = PortAllocator.GetFreePort();
            _Listener = new RespListener(_Port, settings ?? new RespListenerSettings());
            _Listener.RequestReceived += OnRequest;
            _Listener.RequestsParsed += OnBatch;
            _Listener.ClientDisconnected += (s, e) =>
            {
                if (_Buffers.TryRemove(e.GUID, out RespReplyBuffer buffer)) buffer.Dispose();
            };
        }

        /// <summary>
        /// Creates and starts a host.
        /// </summary>
        /// <param name="settings">Listener settings, or null for the defaults.</param>
        /// <returns>The started host.</returns>
        public static async Task<BatchingHost> StartAsync(RespListenerSettings settings = null)
        {
            BatchingHost host = new BatchingHost(settings);
            await host._Listener.StartAsync().ConfigureAwait(false);
            return host;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Stops the listener.
        /// </summary>
        public void Dispose()
        {
            try { _Listener.Dispose(); } catch { }
        }

        #endregion


        #region Private-Methods

        private void OnRequest(object sender, RespRequestEventArgs e)
        {
            RespReplyBuffer buffer = _Buffers.GetOrAdd(e.ClientGUID, g => new RespReplyBuffer());
            RespRequest request = e.Request;
            ReadOnlySpan<byte> name = request[0];
            if (name.Length == 4 && (name[0] | 0x20) == 'p')
            {
                buffer.AppendRaw(_Pong);
            }
            else if (name.Length == 4 && (name[0] | 0x20) == 'e' && request.Count == 2)
            {
                buffer.AppendBulk(request[1]);
            }
            else if (name.Length == 3 && (name[0] | 0x20) == 's' && (name[1] | 0x20) == 'e' && request.Count >= 3)
            {
                _Store[System.Text.Encoding.Latin1.GetString(request[1])] = request.ToArray(2);
                buffer.AppendSimpleString("OK");
            }
            else if (name.Length == 3 && (name[0] | 0x20) == 'g' && request.Count == 2)
            {
                if (_Store.TryGetValue(System.Text.Encoding.Latin1.GetString(request[1]), out byte[] value)) buffer.AppendBulk(value);
                else buffer.AppendNullBulk();
            }
            else
            {
                buffer.AppendError("ERR unknown command '" + System.Text.Encoding.Latin1.GetString(name) + "'");
            }

            Interlocked.Increment(ref _Requests);
        }

        private void OnBatch(object sender, RespRequestsParsedEventArgs e)
        {
            lock (_Lock)
            {
                _BatchCounts.Add(e.Count);
            }

            if (!_Buffers.TryGetValue(e.ClientGUID, out RespReplyBuffer buffer) || buffer.Length == 0) return;
            try
            {
                buffer.FlushAsync(e.Client.Stream).AsTask().GetAwaiter().GetResult();
                Interlocked.Increment(ref _Flushes);
            }
            catch
            {
                buffer.Clear();
            }
        }

        #endregion

    }
}
