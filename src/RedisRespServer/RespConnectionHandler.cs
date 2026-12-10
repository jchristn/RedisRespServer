namespace RedisResp
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The read loop of one client connection: receives bytes, parses them, raises the listener's events, and handles
    /// protocol errors.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The receive buffer is rented from <see cref="ArrayPool{T}.Shared"/> at <see cref="RespListener.ReadChunkBytes"/>
    /// and each receive asks for at most that many bytes, as Redis reads, so the 64 KiB line limit is checked at the
    /// same points Redis checks it. Unconsumed bytes are moved to the front only when space is needed; the buffer
    /// doubles only when it is full of them, and a buffer above 64 KiB is returned when it drains.
    /// </para>
    /// <para>
    /// The rest of a bulk string of 8 KiB or more is received straight into its argument when the buffer is empty.
    /// Receives use the <see cref="Memory{T}"/> overloads, which return a <see cref="ValueTask{TResult}"/> backed by the
    /// socket's reusable awaitable, so a waiting read allocates nothing. Parsing and dispatch are synchronous.
    /// </para>
    /// </remarks>
    internal sealed class RespConnectionHandler
    {

        #region Private-Members

        private static readonly TimeSpan _ErrorLinger = TimeSpan.FromSeconds(1);

        private const int RetainedBufferBytes = 65536;

        private readonly RespListener _Listener;
        private readonly ClientInfo _Client;
        private readonly Socket _Socket;
        private readonly Stream _TlsStream;
        private readonly RespListenerSettings _Settings;
        private readonly RespFrameParser _Parser;
        private readonly List<RespRequest> _Batch = new List<RespRequest>();
        private readonly Stack<RespRequest> _FreeRequests = new Stack<RespRequest>();
        private readonly RespRequestsParsedEventArgs _BatchArgs = new RespRequestsParsedEventArgs();
        private byte[] _Buffer = null;
        private int _Start = 0;
        private int _End = 0;
        private int _BatchCount = 0;
        private long _BatchBytes = 0;
        private RespProtocolErrorEnum _PendingError = RespProtocolErrorEnum.None;
        private byte _PendingErrorByte = 0;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes the read loop of a connection.
        /// </summary>
        /// <param name="listener">The listener whose events are raised.</param>
        /// <param name="client">The connection.</param>
        /// <param name="tlsStream">The TLS stream to read from, or null to read the socket.</param>
        /// <param name="settings">The listener settings.</param>
        internal RespConnectionHandler(RespListener listener, ClientInfo client, Stream tlsStream, RespListenerSettings settings)
        {
            _Listener = listener;
            _Client = client;
            _Socket = client.TcpClient.Client;
            _TlsStream = tlsStream;
            _Settings = settings;
            _Parser = new RespFrameParser(settings, settings.Framing, settings.ValidateBulkTerminator, client.GUID, false);
            _BatchArgs.ClientGUID = client.GUID;
            _BatchArgs.Client = client;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Runs the read loop until the client closes the connection, the connection is closed by the server, or a
        /// protocol error has been handled.
        /// </summary>
        /// <param name="initial">Bytes already read from the connection (past a PROXY protocol header).</param>
        /// <returns>A task that completes when the loop ends.</returns>
        internal async Task RunAsync(byte[] initial)
        {
            int initialLength = initial == null ? 0 : initial.Length;
            _Buffer = ArrayPool<byte>.Shared.Rent(Math.Max(RespListener.ReadChunkBytes, initialLength));
            _Client.ReceiveBufferBytes = _Buffer.Length;

            try
            {
                if (initialLength > 0)
                {
                    Buffer.BlockCopy(initial, 0, _Buffer, 0, initialLength);
                    _End = initialLength;
                    RespInstrumentation.BytesRead(initialLength);
                    if (!ProcessRound())
                    {
                        await HandleProtocolErrorAsync().ConfigureAwait(false);
                        return;
                    }
                }

                while (true)
                {
                    int read;
                    if (_Start == _End && _Parser.HasPendingBulk && _Parser.PendingBulk.Length >= RespWire.DirectReceiveThreshold)
                    {
                        // The rest of a large bulk string goes from the socket straight into its argument: no receive
                        // buffer grows to the value's size and nothing is copied out of one. Its CRLF, and whatever
                        // follows, arrive through the buffer.
                        read = await ReceiveAsync(_Parser.PendingBulk).ConfigureAwait(false);
                        if (read <= 0) return;
                        RespInstrumentation.BytesRead(read);
                        _Parser.AdvanceBulk(read);
                        continue;
                    }

                    PrepareBuffer();
                    int space = Math.Min(RespListener.ReadChunkBytes, _Buffer.Length - _End);
                    read = await ReceiveAsync(new Memory<byte>(_Buffer, _End, space)).ConfigureAwait(false);
                    if (read <= 0) return;
                    RespInstrumentation.BytesRead(read);
                    _End += read;

                    if (!ProcessRound())
                    {
                        await HandleProtocolErrorAsync().ConfigureAwait(false);
                        return;
                    }
                }
            }
            finally
            {
                EndBatch();
                _Parser.Reset();
                ArrayPool<byte>.Shared.Return(_Buffer);
                _Buffer = null;
            }
        }

        #endregion


        #region Private-Methods

        private ValueTask<int> ReceiveAsync(Memory<byte> memory)
        {
            if (_TlsStream != null) return _TlsStream.ReadAsync(memory, CancellationToken.None);
            return _Socket.ReceiveAsync(memory, SocketFlags.None, CancellationToken.None);
        }

        /// <summary>
        /// Parses and raises every complete message in the buffer, ends the batch, and checks the line limit.
        /// </summary>
        /// <returns>False when a protocol error ends the connection.</returns>
        private bool ProcessRound()
        {
            _Parser.RetainWire = _Settings.RetainMessageBytes && _Listener.NeedsDataEventArgs;
            RespListener.EnterDispatch(_Client.GUID);

            try
            {
                while (_Start < _End)
                {
                    if (_Parser.Target == null) _Parser.Target = RentRequest();

                    RespParseStatusEnum status = _Parser.TryRead(new ReadOnlySpan<byte>(_Buffer, _Start, _End - _Start), out int consumed);
                    if (status == RespParseStatusEnum.Error)
                    {
                        _Start += consumed;
                        EndBatch();
                        _PendingError = _Parser.ErrorKind;
                        _PendingErrorByte = _Parser.ErrorByte;
                        return false;
                    }

                    if (status == RespParseStatusEnum.Incomplete)
                    {
                        _Start += consumed;
                        break;
                    }

                    int windowStart = _Start + _Parser.ResultWindowOffset;
                    _Start += consumed;
                    if (_Parser.ResultIsEmpty) continue;

                    if (_Parser.ResultIsRequest)
                    {
                        RespRequest request = _Parser.Target;
                        _Parser.Target = null;
                        request.Complete(_Buffer, windowStart, _Parser.ResultWireLength, _Parser.ResultSize, _Parser.ResultIsInline);
                        _Batch.Add(request);
                        _Listener.DispatchRequest(_Client, request, _Parser.ResultMessageBytes);
                    }
                    else
                    {
                        _Listener.DispatchValue(_Client, _Parser.ResultPrefix, _Parser.ResultValue, _Parser.ResultRawBytes, _Parser.ResultSize, _Parser.ResultMessageBytes);
                    }

                    _BatchCount++;
                    _BatchBytes += _Parser.ResultSize;
                }

                EndBatch();
            }
            finally
            {
                RespListener.ExitDispatch();
            }

            // Redis's 64 KiB line limit, checked once per read after every complete message was taken.
            if (_Parser.TryGetLineLimitError(_End - _Start, out RespProtocolErrorEnum tooBig))
            {
                _PendingError = tooBig;
                _PendingErrorByte = 0;
                return false;
            }

            if (_Start == _End)
            {
                _Start = 0;
                _End = 0;
                if (_Buffer.Length > RetainedBufferBytes)
                {
                    // Do not hold a large request's buffer for the life of an idle connection.
                    ArrayPool<byte>.Shared.Return(_Buffer);
                    _Buffer = ArrayPool<byte>.Shared.Rent(RespListener.ReadChunkBytes);
                    _Client.ReceiveBufferBytes = _Buffer.Length;
                }
            }

            return true;
        }

        private void EndBatch()
        {
            if (_BatchCount > 0)
            {
                _BatchArgs.Count = _BatchCount;
                _BatchArgs.Bytes = _BatchBytes;
                _BatchArgs.Timestamp = DateTime.UtcNow;
                _Listener.RaiseRequestsParsed(_BatchArgs);
            }

            for (int i = 0; i < _Batch.Count; i++)
            {
                RespRequest request = _Batch[i];
                request.Reset();
                _FreeRequests.Push(request);
            }

            _Batch.Clear();
            _BatchCount = 0;
            _BatchBytes = 0;
        }

        private RespRequest RentRequest()
        {
            if (_FreeRequests.Count > 0) return _FreeRequests.Pop();
            RespRequest request = new RespRequest();
            request.RequestEventArgs = new RespRequestEventArgs
            {
                ClientGUID = _Client.GUID,
                Client = _Client,
                Request = request
            };
            return request;
        }

        /// <summary>
        /// Makes room to receive: slides unconsumed bytes to the front when the free space runs low, and doubles the
        /// buffer only when it is full of them.
        /// </summary>
        private void PrepareBuffer()
        {
            int pending = _End - _Start;
            if (pending == 0)
            {
                _Start = 0;
                _End = 0;
                return;
            }

            if (_Start > 0 && (_End == _Buffer.Length || _Buffer.Length - _End < 4096))
            {
                Buffer.BlockCopy(_Buffer, _Start, _Buffer, 0, pending);
                _Start = 0;
                _End = pending;
            }

            if (_End == _Buffer.Length)
            {
                byte[] grown = ArrayPool<byte>.Shared.Rent(_Buffer.Length * 2);
                Buffer.BlockCopy(_Buffer, _Start, grown, 0, pending);
                ArrayPool<byte>.Shared.Return(_Buffer);
                _Buffer = grown;
                _Client.ReceiveBufferBytes = _Buffer.Length;
                _Start = 0;
                _End = pending;
            }
        }

        /// <summary>
        /// Raises <see cref="RespListener.ProtocolError"/> after the earlier requests, then answers and closes (or lets
        /// the host do it), discarding everything the client sends meanwhile.
        /// </summary>
        private async Task HandleProtocolErrorAsync()
        {
            RespProtocolErrorEnum kind = _PendingError;
            bool security = kind == RespProtocolErrorEnum.SecurityWarning;
            string text = RespWire.ErrorText(kind, _PendingErrorByte);

            if (security)
            {
                _Client.RequestClose(RespListener.ReasonSecurityWarning, RespTelemetry.CloseSecurityWarning);
                _Listener.LogSecurityWarning(_Client);
            }
            else
            {
                _Client.RequestClose(RespListener.ReasonProtocolError, RespTelemetry.CloseProtocolError);
                RespInstrumentation.ParseFailed(RespWire.TelemetryErrorType(kind));
                _Listener.LogDebug("client " + _Client.GUID + " protocol error: " + text);
            }

            RespProtocolErrorEventArgs args = new RespProtocolErrorEventArgs
            {
                ClientGUID = _Client.GUID,
                RemoteEndPoint = _Client.RemoteEndPoint,
                Kind = kind,
                Message = text,
                Reply = RespWire.ErrorReply(text)
            };

            _Listener.RaiseProtocolError(args);

            TimeSpan timeout = _Settings.ProtocolErrorCloseTimeout;
            if (args.Handled)
            {
                // The host sends the reply after its own replies to the earlier requests, then closes.
                bool closed = await DrainAsync(timeout).ConfigureAwait(false);
                if (!closed)
                {
                    _Listener.LogWarn("client " + _Client.GUID + " not closed within " + timeout.TotalMilliseconds + " ms after a handled protocol error; closing");
                }

                return;
            }

            if (args.Reply.Length > 0)
            {
                try
                {
                    Stream stream = _Client.Stream;
                    if (stream != null)
                    {
                        await stream.WriteAsync(args.Reply, 0, args.Reply.Length).ConfigureAwait(false);
                        await stream.FlushAsync().ConfigureAwait(false);
                    }
                }
                catch
                {
                    // The client went away.
                }
            }

            // Close gracefully: stop sending, then read until the client closes (at most one second), so unread bytes
            // cannot turn the close into a reset that destroys the reply in flight. Redis closes at once; the short
            // linger only protects the reply and does not hold the connection open for a client that never closes.
            try
            {
                _Socket.Shutdown(SocketShutdown.Send);
            }
            catch
            {
            }

            await DrainAsync(timeout < _ErrorLinger ? timeout : _ErrorLinger).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads and discards until the connection closes or the timeout passes.
        /// </summary>
        /// <returns>True when the connection closed before the timeout.</returns>
        private async Task<bool> DrainAsync(TimeSpan timeout)
        {
            if (_Buffer == null) return true;

            using (CancellationTokenSource cts = new CancellationTokenSource(timeout))
            {
                try
                {
                    while (true)
                    {
                        int read = _TlsStream != null
                            ? await _TlsStream.ReadAsync(new Memory<byte>(_Buffer), cts.Token).ConfigureAwait(false)
                            : await _Socket.ReceiveAsync(new Memory<byte>(_Buffer), SocketFlags.None, cts.Token).ConfigureAwait(false);
                        if (read <= 0) return true;
                        RespInstrumentation.BytesRead(read);
                    }
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch
                {
                    // Closed by the host, or reset by the client.
                    return true;
                }
            }
        }

        #endregion

    }
}
