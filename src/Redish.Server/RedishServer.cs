 namespace Redish.Server
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Redish.Server.Commands;
    using Redish.Server.Handlers;
    using Redish.Server.Security;
    using Redish.Server.Settings;
    using Redish.Server.Storage;
    using Redish.Server.Storage.Sqlite;
    using Redish.Server.Telemetry;
    using Redish.Server.Utilities;
    using SyslogLogging;

    using ClientInfo = Models.ClientInfo;

    /// <summary>
    /// A Redis-compatible server implementation using RespInterface with in-memory storage.
    /// </summary>
    /// <remarks>
    /// This class implements a subset of Redis commands using the RespInterface class
    /// for protocol handling and in-memory storage for data persistence. Supported commands
    /// include GET, SET, DEL, EXISTS, KEYS, PING, and FLUSHDB.
    /// </remarks>
    public class RedishServer : IDisposable
    {
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning disable CS8602 // Dereference of a possibly null reference.

        private static readonly bool _EnableDebugLogging = false;

        /// <summary>
        /// Gets the port number on which the server is listening.
        /// </summary>
        /// <value>The TCP port number.</value>
        public int Port { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the server is currently running.
        /// </summary>
        /// <value>true if the server is running; otherwise, false.</value>
        public bool IsRunning => _Resp?.Listener?.IsListening ?? false;

        /// <summary>
        /// Gets the current number of keys stored in the database.
        /// </summary>
        /// <value>The count of stored key-value pairs.</value>
        public int KeyCount => _Storage.Count;

        /// <summary>
        /// Gets the RespInterface instance used by this server.
        /// </summary>
        /// <value>The RespInterface providing event handling and authentication functionality.</value>
        public RespInterface RespInterface => _Resp;

        private readonly ServerSettings _Settings;
        private readonly RespInterface _Resp;
        private readonly StorageBase _Storage;
        private readonly KeyspaceRouter _Router;
        private readonly KeyLockTable _Locks = new KeyLockTable();
        private readonly AclUserStore _Users;
        private readonly ConcurrentDictionary<Guid, ClientInfo> _ClientInfos = new();
        private readonly ConcurrentDictionary<Guid, RespReplyBuffer> _ReplyBuffers = new();
        private readonly DateTime _StartUtc = DateTime.UtcNow;
        private long _NextClientId = 1;
        private long _CommandsProcessed = 0;
        private SqliteStore? _SqliteStore;
        private LoggingModule? _Logging;
        private readonly string _Header = "[RedishServer] ";
        private SetHandler _SetHandler;
        private SortedSetHandler _SortedSetHandler;
        private JsonHandler _JsonHandler;
        private StreamHandler _StreamHandler;
        private StringHandler _StringHandler;
        private HashHandler _HashHandler;
        private ListHandler _ListHandler;
        private KeyHandler _KeyHandler;
        private ConnectionHandler _ConnectionHandler;
        private ServerHandler _ServerHandler;
        private ServerInfoHandler _ServerInfoHandler;
        private AclHandler _AclHandler;
        private readonly ServerTelemetrySource _TelemetrySource;

        /// <summary>
        /// Initializes a new instance of the <see cref="RedishServer"/> class.
        /// </summary>
        /// <param name="settings">The server settings for configuration.</param>
        /// <param name="logging">The logging module instance for operation tracking.</param>
        /// <remarks>
        /// Creates a new Redis server instance that will listen on the specified port.
        /// The server uses in-memory storage and supports a subset of Redis commands.
        /// Call <see cref="StartAsync"/> to begin accepting client connections.
        /// </remarks>
        public RedishServer(ServerSettings settings, LoggingModule logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));

            Port = _Settings.Port;
            
            _Users = new AclUserStore(_Settings.Authentication);
            _Router = CreateStorage(_Settings);
            _Storage = _Router;

            // Until a connection authenticates, Redis's limits for unauthenticated clients apply (arrays of at most 10
            // elements, bulk strings of at most 16384 bytes).
            RespListenerSettings listenerSettings = CreateListenerSettings(_Settings);
            listenerSettings.AuthenticationRequired = guid => _ClientInfos.TryGetValue(guid, out ClientInfo info) ? info.User == null : _Users.InitialUser == null;
            RespListener listener = new RespListener(_Settings.Port, listenerSettings);
            _Resp = new RespInterface(listener);

            // Expose state to the observable gauges (keys, clients, build and config facts)
            _TelemetrySource = new ServerTelemetrySource(
                _Settings.Storage.Mode.ToString(),
                _Settings.RedisCompatibilityVersion,
                _Settings.DatabaseCount,
                _StartUtc,
                () => TotalKeyCount(),
                () => _ClientInfos.Values.Select(c => c.RespVersion).ToList());
            RedishInstrumentation.RegisterServer(_TelemetrySource);

            // Initialize handler instances
            _SetHandler = new SetHandler(_Logging, _Storage);
            _SortedSetHandler = new SortedSetHandler(_Logging, _Storage);
            _JsonHandler = new JsonHandler(_Logging, _Storage);
            _StreamHandler = new StreamHandler(_Logging, _Storage);
            _StringHandler = new StringHandler(_Logging, _Storage);
            _HashHandler = new HashHandler(_Logging, _Storage);
            _ListHandler = new ListHandler(_Logging, _Storage);
            _KeyHandler = new KeyHandler(_Logging, _Storage);
            _ConnectionHandler = new ConnectionHandler(_Logging, _Resp, _ClientInfos, _Settings, _Users);
            _AclHandler = new AclHandler(_Logging, _Users);
            _ServerHandler = new ServerHandler(_Logging, _Settings);
            _ServerInfoHandler = new ServerInfoHandler(_Logging, _Settings, Port, _StartUtc, () => _Storage.Count, db => _Router.Database(db).Count, () => _NextClientId,
                () => _ClientInfos.Count, () => Interlocked.Read(ref _CommandsProcessed), () => _SqliteStore?.Statistics());

            // Requests (multibulk or inline) are executed in order on the connection's read loop. Each reply is
            // appended to the connection's reply buffer, and the buffer is written once per batch of requests read
            // together (RequestsParsed), so pipelined replies keep their order and share one write.
            _Resp.RequestReceived += OnRequestReceived;
            _Resp.RequestsParsed += OnRequestsParsed;
            _Resp.ProtocolError += OnProtocolError;
            _Resp.ClientConnected += OnClientConnected;
            _Resp.ClientDisconnected += OnClientDisconnected;
            _Resp.ErrorOccurred += OnErrorOccurred;

            // Also demonstrate functional approach by setting up Action handlers
            _Resp.ClientConnectedAction = (e) => 
            {
                _Logging.Info(_Header + $"client {e.GUID} connected from {e.RemoteEndPoint}");
            };

            _Resp.ErrorAction = (e) =>
            {
                _Logging.Warn(_Header + $"exception for client " + (e.GUID.HasValue ? $" (Client: {e.GUID})" : "") + Environment.NewLine + e.ToString());
            };
        }

        /// <summary>
        /// Starts the Redis server and begins listening for client connections.
        /// </summary>
        /// <returns>A task representing the asynchronous start operation.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the server is already running.</exception>
        /// <exception cref="SocketException">Thrown if the port is already in use or other socket errors occur.</exception>
        /// <remarks>
        /// This method starts the underlying RESP listener and begins accepting client connections.
        /// The server will handle Redis commands asynchronously until <see cref="Stop"/> is called.
        /// </remarks>
        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            if (IsRunning) throw new InvalidOperationException("Server is already running.");
            _Logging.Info(_Header + $"Redish Server starting on port {Port}");

            await _Resp.Listener.StartAsync(cancellationToken).ConfigureAwait(false);
            _Logging.Info(_Header + $"Redish Server ready to accept connections on port {Port}");
        }

        /// <summary>
        /// Stops the Redis server and disconnects all clients.
        /// </summary>
        /// <remarks>
        /// This method stops the underlying RESP listener, disconnects all connected clients,
        /// and clears the client connection tracking. The in-memory storage is preserved.
        /// </remarks>
        public void Stop()
        {
            if (!IsRunning) return;
            _Logging.Info(_Header + "Shutting down Redis Interface Server...");

            _Resp.Listener.Stop();
            _Logging.Info(_Header + "Redis Interface Server stopped.");
        }

        /// <summary>
        /// Gets the value associated with the specified key.
        /// </summary>
        /// <param name="key">The key to retrieve the value for.</param>
        /// <returns>The value associated with the key, or null if the key does not exist.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        /// <remarks>
        /// This method implements the Redis GET command functionality.
        /// Returns null if the key does not exist in the storage.
        /// </remarks>
        public string? Get(string key)
        {
            return _StringHandler.Get(key);
        }

        /// <summary>
        /// Sets the value for the specified key.
        /// </summary>
        /// <param name="key">The key to set the value for.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        /// <remarks>
        /// This method implements the Redis SET command functionality.
        /// If the key already exists, its value will be overwritten.
        /// </remarks>
        public void Set(string key, string value)
        {
            _StringHandler.Set(key, value);
            _Storage.Commit();
        }

        /// <summary>
        /// Removes the specified key and its associated value from storage.
        /// </summary>
        /// <param name="key">The key to remove.</param>
        /// <returns>true if the key was found and removed; otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        /// <remarks>
        /// This method implements the Redis DEL command functionality.
        /// Returns false if the key does not exist.
        /// </remarks>
        public bool Delete(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));

            bool removed = _Storage.TryRemove(key, out _);
            _Storage.Commit();
            return removed;
        }

        /// <summary>
        /// Checks if the specified key exists in storage.
        /// </summary>
        /// <param name="key">The key to check for existence.</param>
        /// <returns>true if the key exists; otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        /// <remarks>
        /// This method implements the Redis EXISTS command functionality.
        /// </remarks>
        public bool Exists(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));

            return _Storage.TryGetValue(key, out RedisValue value) && !value.IsExpired;
        }

        /// <summary>
        /// Gets all keys that match the specified pattern.
        /// </summary>
        /// <param name="pattern">The pattern to match keys against. Use "*" for all keys.</param>
        /// <returns>An array of keys that match the pattern.</returns>
        /// <exception cref="ArgumentNullException">Thrown when pattern is null.</exception>
        /// <remarks>
        /// This method implements the Redis KEYS command functionality.
        /// Currently supports simple "*" wildcard pattern matching.
        /// For performance reasons, avoid using this command in production with large datasets.
        /// </remarks>
        public string[] Keys(string pattern = "*")
        {
            if (pattern == null) throw new ArgumentNullException(nameof(pattern));

            if (pattern == "*")
            {
                return _Storage.GetActiveKeys().ToArray();
            }

            return _Storage.GetKeysByPattern(pattern).ToArray();
        }

        /// <summary>
        /// Removes all keys from the current database.
        /// </summary>
        /// <remarks>
        /// This method implements the Redis FLUSHDB command functionality.
        /// All stored key-value pairs will be permanently removed.
        /// </remarks>
        public void FlushDatabase()
        {
            _Storage.Clear();
            _Storage.Commit();
        }

        /// <summary>
        /// Releases all resources used by the <see cref="RedishServer"/>.
        /// </summary>
        /// <remarks>
        /// This method stops the server if it's running and disposes of the underlying RespInterface.
        /// After calling this method, the server instance cannot be reused.
        /// </remarks>
        public void Dispose()
        {
            RedishInstrumentation.UnregisterServer(_TelemetrySource);
            Stop();
            _Resp?.Dispose();
            _Storage?.Dispose();
        }

        private void OnRequestReceived(object? sender, RespRequestEventArgs e)
        {
            try
            {
                // The request is a view over the receive buffer: each argument is decoded from it once, with no copy.
                RespRequest request = e.Request;
                int count = request.Count;
                if (count == 0) return;
                if (!_ReplyBuffers.TryGetValue(e.ClientGUID, out RespReplyBuffer? buffer)) return;

                // Latin-1 maps each byte to one char, so values round-trip byte for byte (replies are encoded the same way).
                string[] commandArgs = new string[count];
                for (int i = 0; i < count; i++) commandArgs[i] = Encoding.Latin1.GetString(request[i]);

                if (_EnableDebugLogging) LogDebug($"received {(request.IsInline ? "inline" : "multibulk")} command: {string.Join(" ", commandArgs)}");
                HandleRedisCommand(commandArgs, e.ClientGUID, buffer);
            }
            catch (Exception ex)
            {
                Log($"error handling command:{Environment.NewLine}{ex.ToString()}", true);
            }
        }

        private void OnRequestsParsed(object? sender, RespRequestsParsedEventArgs e)
        {
            if (!_ReplyBuffers.TryGetValue(e.ClientGUID, out RespReplyBuffer? buffer) || buffer.Length == 0) return;

            // Changes made by this batch are saved before its replies go out, so an acknowledged write is durable.
            try
            {
                _Storage.Commit();
            }
            catch (Exception ex)
            {
                buffer.Clear();
                RedishInstrumentation.ResponseFailed(ex.GetType().Name);
                _Logging.Warn(_Header + $"storage commit failed; closing client {e.ClientGUID} without replies:{Environment.NewLine}{ex}");
                _Resp.Listener.DisconnectClientByGuid(e.ClientGUID, "storage commit failed");
                return;
            }

            try
            {
                buffer.FlushAsync(e.Client.Stream).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                buffer.Clear();
                RedishInstrumentation.ResponseFailed(ex.GetType().Name);
                _Logging.Debug(_Header + $"error sending replies to client {e.ClientGUID}: {ex.Message}");
            }

            if (_ClientInfos.TryGetValue(e.ClientGUID, out ClientInfo client) && client.CloseAfterReplies)
            {
                _Resp.Listener.DisconnectClientByGuid(e.ClientGUID, "quit");
            }
        }

        private void OnProtocolError(object? sender, RespProtocolErrorEventArgs e)
        {
            // Not handled here: the library sends Redis's error reply after the replies to the earlier requests (they
            // were flushed on RequestsParsed) and closes the connection.
            _Logging.Debug(_Header + $"client {e.ClientGUID} protocol error: {e.Kind} {e.Message}");
        }

        private void OnClientConnected(object? sender, ClientConnectedEventArgs e)
        {
            Log($"client connected: {e.GUID} from {e.RemoteEndPoint}");
            
            // The connect event carries the connection itself and its local endpoint, so no lookup is needed.
            if (e.Client == null) return;
            _ReplyBuffers.TryAdd(e.GUID, new RespReplyBuffer());
            int clientId = (int)System.Threading.Interlocked.Increment(ref _NextClientId);
            _ClientInfos[e.GUID] = new ClientInfo
            {
                ClientId = clientId,
                ConnectedAt = DateTime.UtcNow,
                User = _Users.InitialUser,
                Address = e.RemoteEndPoint?.ToString() ?? "unknown:0",
                LocalAddress = (e.Client.LocalEndPoint ?? e.LocalEndPoint)?.ToString() ?? "unknown:0",
                Connection = e.Client
            };
        }

        private void OnClientDisconnected(object? sender, ClientDisconnectedEventArgs e)
        {
            if (_ClientInfos.TryGetValue(e.GUID, out ClientInfo clientInfo))
            {
                TimeSpan duration = DateTime.UtcNow - clientInfo.ConnectedAt;
                _Logging.Debug(_Header + $"client disconnected: {e.GUID} - {e.Reason} (connected for {duration.TotalSeconds:F2}s, lib: {clientInfo.LibraryName} {clientInfo.LibraryVersion})");
            }
            else
            {
                _Logging.Debug(_Header + $"client disconnected: {e.GUID} - {e.Reason}");
            }
            
            _ClientInfos.TryRemove(e.GUID, out _);
            if (_ReplyBuffers.TryRemove(e.GUID, out RespReplyBuffer? buffer)) buffer.Dispose();
        }

        private void OnErrorOccurred(object? sender, ErrorEventArgs e)
        {
            string clientInfo = e.GUID.HasValue ? $" (Client: {e.GUID})" : "";
            _Logging.Debug(_Header + $"error occurred for client {clientInfo}{Environment.NewLine}{e.ToString()}");
            
            if (e.Exception != null)
            {
                _Logging.Warn(_Header + $"exception details{Environment.NewLine}{e.Exception.ToString()}");
            }
        }

        private void HandleRedisCommand(string[] commandArgs, Guid clientGuid, RespReplyBuffer replies)
        {
            if (commandArgs.Length == 0) return;

            string command = commandArgs[0].ToUpperInvariant();
            string response;
            byte[]? binaryResponse = null;
            int directBytes = -1;

            // Track client activity
            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo activityInfo))
            {
                activityInfo.LastActivityUtc = DateTime.UtcNow;
                activityInfo.LastCommand = command;
            }

            Interlocked.Increment(ref _CommandsProcessed);
            CommandInfo? commandInfo = CommandTable.Resolve(commandArgs);
            int database = activityInfo?.SelectedDatabase ?? 0;
            List<string> commandKeys = KeysOf(commandInfo, commandArgs);

            // Telemetry: one span per command (child of the library's resp.dispatch span) with execute and respond stages.
            string operation = RedishInstrumentation.NormalizeOperation(command);
            long commandStart = Stopwatch.GetTimestamp();
            Activity? commandActivity = RedishInstrumentation.StartCommand(operation, clientGuid, commandArgs.Length - 1);
            string outcome = RedishTelemetry.OutcomeOk;
            string? errorType = null;
            Exception? failure = null;
            int responseBytes = 0;
            bool executeOpen = true;
            long stageStart = Stopwatch.GetTimestamp();
            Activity? stageActivity = RedishInstrumentation.StartStage(RedishTelemetry.StageExecute);

            try
            {
                string? refusal = CheckAccess(commandInfo, commandArgs, commandKeys, activityInfo);

                // The command runs against its connection's database, holding the locks of the keys it names, so it is
                // atomic with respect to other commands on those keys. Whole-database commands lock in storage.
                using (DatabaseSelection selection = _Router.Select(database))
                using (KeyLockScope? keyLocks = refusal == null && commandKeys.Count > 0 && commandInfo != null && !commandInfo.IsKeyspaceWide
                    ? _Locks.Acquire(database, commandKeys)
                    : null)
                {
                if (refusal != null)
                {
                    response = refusal;
                    if (commandInfo == null) outcome = RedishTelemetry.OutcomeUnknownCommand;
                }
                else
                switch (command)
                {
                    case "PING":
                        response = "+PONG\r\n";
                        break;

                    case "ECHO":
                        if (commandArgs.Length > 1)
                        {
                            string echoValue = commandArgs[1];
                            
                            // Convert the echo value to bytes using Latin1 to preserve binary data
                            byte[] echoBytes = System.Text.Encoding.Latin1.GetBytes(echoValue);
                            
                            // Build RESP bulk string response as raw bytes to avoid UTF-8 corruption
                            byte[] lengthPrefix = System.Text.Encoding.ASCII.GetBytes($"${echoBytes.Length}\r\n");
                            byte[] terminator = System.Text.Encoding.ASCII.GetBytes("\r\n");
                            
                            byte[] respResponse = new byte[lengthPrefix.Length + echoBytes.Length + terminator.Length];
                            lengthPrefix.CopyTo(respResponse, 0);
                            echoBytes.CopyTo(respResponse, lengthPrefix.Length);
                            terminator.CopyTo(respResponse, lengthPrefix.Length + echoBytes.Length);
                            
                            // Sent as raw bytes below, skipping the string reply path
                            binaryResponse = respResponse;
                            response = string.Empty;
                        }
                        else
                        {
                            response = "-ERR wrong number of arguments for 'echo' command\r\n";
                        }
                        break;

                    case "GET":
                        if (commandArgs.Length > 1)
                        {
                            string? value = Get(commandArgs[1]);
                            if (value != null)
                            {
                                // Written straight into the reply buffer: no reply string, no intermediate array.
                                binaryResponse = Array.Empty<byte>();
                                directBytes = AppendLatin1Bulk(replies, value);
                                response = "$";
                            }
                            else
                            {
                                response = FormatNullResponse(clientGuid);
                            }
                        }
                        else
                        {
                            response = "-ERR wrong number of arguments for 'get' command\r\n";
                        }
                        break;

                    case "SET":
                        if (commandArgs.Length > 2)
                        {
                            // Not the public Set: it commits, and committing while holding key locks inverts the store's
                            // lock order (writer lock, then stripes) and deadlocks concurrent writers. The batch commit in
                            // OnRequestsParsed saves the write before the reply goes out.
                            _StringHandler.Set(commandArgs[1], commandArgs[2]);
                            response = "+OK\r\n";
                        }
                        else
                        {
                            response = "-ERR wrong number of arguments for 'set' command\r\n";
                        }
                        break;

                    case "DEL":
                        if (commandArgs.Length > 1)
                        {
                            long deleted = 0;
                            for (int i = 1; i < commandArgs.Length; i++)
                            {
                                if (_Storage.TryRemove(commandArgs[i], out _)) deleted++;
                            }
                            response = $":{deleted}\r\n";
                        }
                        else
                        {
                            response = "-ERR wrong number of arguments for 'del' command\r\n";
                        }
                        break;

                    case "EXISTS":
                        if (commandArgs.Length > 1)
                        {
                            long existing = 0;
                            for (int i = 1; i < commandArgs.Length; i++)
                            {
                                if (Exists(commandArgs[i])) existing++;
                            }
                            response = $":{existing}\r\n";
                        }
                        else
                        {
                            response = "-ERR wrong number of arguments for 'exists' command\r\n";
                        }
                        break;

                    case "KEYS":
                        string pattern = commandArgs.Length > 1 ? commandArgs[1] : "*";
                        string[] keys = Keys(pattern);
                        string keysArray = string.Join("", keys.Select(k => $"${k.Length}\r\n{k}\r\n"));
                        response = $"*{keys.Length}\r\n{keysArray}";
                        break;

                    case "FLUSHDB":
                        _Storage.Clear();
                        response = "+OK\r\n";
                        break;

                    case "AUTH":
                        response = _ConnectionHandler.HandleAuthCommand(commandArgs, clientGuid);
                        break;

                    case "INFO":
                        response = _ServerInfoHandler.HandleInfoCommand(commandArgs);
                        break;

                    case "CLIENT":
                        response = _ConnectionHandler.HandleClientCommand(commandArgs, clientGuid);
                        break;

                    case "CONFIG":
                        response = _ServerHandler.HandleConfigCommand(commandArgs);
                        break;

                    case "SENTINEL":
                        response = _ServerHandler.HandleSentinelCommand(commandArgs);
                        break;

                    case "CLUSTER":
                        response = _ServerHandler.HandleClusterCommand(commandArgs);
                        break;

                    case "SUBSCRIBE":
                        response = _ServerHandler.HandleSubscribeCommand(commandArgs, clientGuid);
                        break;

                    case "UNSUBSCRIBE":
                        response = _ServerHandler.HandleUnsubscribeCommand(commandArgs, clientGuid);
                        break;

                    case "PUBLISH":
                        response = _ServerHandler.HandlePublishCommand(commandArgs);
                        break;

                    case "HELLO":
                        response = _ConnectionHandler.HandleHelloCommand(commandArgs, clientGuid);
                        break;

                    case "COMMAND":
                        response = _ServerHandler.HandleCommandCommand(commandArgs);
                        break;

                    case "SELECT":
                        response = _ConnectionHandler.HandleSelectCommand(commandArgs, clientGuid);
                        break;

                    case "ROLE":
                        response = _ServerHandler.HandleRoleCommand(commandArgs);
                        break;

                    case "TIME":
                        response = _ServerHandler.HandleTimeCommand(commandArgs);
                        break;

                    case "MEMORY":
                        response = _ServerHandler.HandleMemoryCommand(commandArgs);
                        break;

                    case "ACL":
                        response = _AclHandler.HandleAclCommand(commandArgs, activityInfo?.User);
                        break;

                    case "MODULE":
                        response = _ServerHandler.HandleModuleCommand(commandArgs);
                        break;

                    case "LATENCY":
                        response = _ServerHandler.HandleLatencyCommand(commandArgs);
                        break;

                    case "SCAN":
                        response = HandleScanCommand(commandArgs);
                        break;

                    case "TYPE":
                        response = _KeyHandler.HandleTypeCommand(commandArgs);
                        break;

                    case "TTL":
                        response = _KeyHandler.HandleTtlCommand(commandArgs);
                        break;

                    case "MGET":
                        response = _StringHandler.HandleMgetCommand(commandArgs, GetClientRespVersion(clientGuid));
                        break;

                    case "MSET":
                        response = _StringHandler.HandleMsetCommand(commandArgs);
                        break;

                    case "INCR":
                        response = _StringHandler.HandleIncrCommand(commandArgs);
                        break;

                    case "INCRBY":
                        response = _StringHandler.HandleIncrByCommand(commandArgs);
                        break;

                    case "DECR":
                        response = _StringHandler.HandleDecrCommand(commandArgs);
                        break;

                    case "HMSET":
                        response = _HashHandler.HandleHmsetCommand(commandArgs);
                        break;

                    case "HGETALL":
                        response = _HashHandler.HandleHgetallCommand(commandArgs, GetClientRespVersion(clientGuid));
                        break;

                    case "INCRBYFLOAT":
                        response = _StringHandler.HandleIncrByFloatCommand(commandArgs, GetClientRespVersion(clientGuid));
                        break;

                    case "STRLEN":
                        response = _StringHandler.HandleStrlenCommand(commandArgs);
                        break;

                    case "GETRANGE":
                        response = _StringHandler.HandleGetrangeCommand(commandArgs);
                        break;

                    case "HSET":
                        response = _HashHandler.HandleHsetCommand(commandArgs);
                        break;

                    case "HGET":
                        response = _HashHandler.HandleHgetCommand(commandArgs);
                        break;

                    case "HDEL":
                        response = _HashHandler.HandleHdelCommand(commandArgs);
                        break;

                    case "HLEN":
                        response = _HashHandler.HandleHlenCommand(commandArgs);
                        break;

                    case "DBSIZE":
                        response = _ServerInfoHandler.HandleDbsizeCommand(commandArgs);
                        break;

                    case "EXPIRE":
                        response = _KeyHandler.HandleExpireCommand(commandArgs);
                        break;

                    case "PERSIST":
                        response = _KeyHandler.HandlePersistCommand(commandArgs);
                        break;

                    case "HSCAN":
                        response = _HashHandler.HandleHscanCommand(commandArgs);
                        break;

                    case "HEXISTS":
                        response = _HashHandler.HandleHexistsCommand(commandArgs);
                        break;

                    // List commands
                    case "RPUSH":
                        response = _ListHandler.HandleRpushCommand(commandArgs);
                        break;
                    case "LPUSH":
                        response = _ListHandler.HandleLpushCommand(commandArgs);
                        break;
                    case "RPOP":
                        response = _ListHandler.HandleRpopCommand(commandArgs);
                        break;
                    case "LPOP":
                        response = _ListHandler.HandleLpopCommand(commandArgs);
                        break;
                    case "LRANGE":
                        response = _ListHandler.HandleLrangeCommand(commandArgs);
                        break;
                    case "LLEN":
                        response = _ListHandler.HandleLlenCommand(commandArgs);
                        break;

                    // Set commands
                    case "SADD":
                        response = _SetHandler.HandleSaddCommand(commandArgs);
                        break;
                    case "SREM":
                        response = _SetHandler.HandleSremCommand(commandArgs);
                        break;
                    case "SMEMBERS":
                        response = _SetHandler.HandleSmembersCommand(commandArgs);
                        break;
                    case "SISMEMBER":
                        response = _SetHandler.HandleSismemberCommand(commandArgs);
                        break;
                    case "SCARD":
                        response = _SetHandler.HandleScardCommand(commandArgs);
                        break;
                    case "SPOP":
                        response = _SetHandler.HandleSpopCommand(commandArgs);
                        break;
                    case "SRANDMEMBER":
                        response = _SetHandler.HandleSrandmemberCommand(commandArgs);
                        break;

                    // Sorted Set commands
                    case "ZADD":
                        response = _SortedSetHandler.HandleZaddCommand(commandArgs);
                        break;
                    case "ZREM":
                        response = _SortedSetHandler.HandleZremCommand(commandArgs);
                        break;
                    case "ZSCORE":
                        response = _SortedSetHandler.HandleZscoreCommand(commandArgs);
                        break;
                    case "ZCARD":
                        response = _SortedSetHandler.HandleZcardCommand(commandArgs);
                        break;
                    case "ZRANGE":
                        response = _SortedSetHandler.HandleZrangeCommand(commandArgs);
                        break;
                    case "ZINCRBY":
                        response = _SortedSetHandler.HandleZincrbyCommand(commandArgs);
                        break;

                    // JSON commands
                    case "JSON.SET":
                        response = _JsonHandler.HandleJsonSetCommand(commandArgs);
                        break;
                    case "JSON.GET":
                        response = _JsonHandler.HandleJsonGetCommand(commandArgs);
                        break;
                    case "JSON.DEL":
                        response = _JsonHandler.HandleJsonDelCommand(commandArgs);
                        break;

                    // Stream commands
                    case "XADD":
                        response = _StreamHandler.HandleXaddCommand(commandArgs);
                        break;
                    case "XRANGE":
                        response = _StreamHandler.HandleXrangeCommand(commandArgs);
                        break;
                    case "XLEN":
                        response = _StreamHandler.HandleXlenCommand(commandArgs);
                        break;
                    case "XDEL":
                        response = _StreamHandler.HandleXdelCommand(commandArgs);
                        break;
                    case "XINFO":
                        response = _StreamHandler.HandleXinfoCommand(commandArgs);
                        break;

                    case "QUIT":
                        response = "+OK\r\n";
                        if (activityInfo != null) activityInfo.CloseAfterReplies = true;
                        break;

                    case "RESET":
                        response = _ConnectionHandler.HandleResetCommand(clientGuid);
                        break;

                    case "FLUSHALL":
                        _Router.ClearAll();
                        response = "+OK\r\n";
                        break;

                    case "RANDOMKEY":
                        string? randomKey = _Storage.RandomKey();
                        response = randomKey != null ? $"${randomKey.Length}\r\n{randomKey}\r\n" : FormatNullResponse(clientGuid);
                        break;

                    default:
                        response = UnknownCommandReply(commandArgs);
                        outcome = RedishTelemetry.OutcomeUnknownCommand;
                        break;
                }

                // Values changed in place (HSET on a cached hash, for example) are marked so storage saves them.
                if (refusal == null && commandInfo != null && commandInfo.IsWrite)
                {
                    foreach (string key in commandKeys) _Storage.MarkWritten(key);
                }
                }

                executeOpen = false;
                RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageExecute, operation, stageStart, null);

                stageStart = Stopwatch.GetTimestamp();
                stageActivity = RedishInstrumentation.StartStage(RedishTelemetry.StageRespond);
                responseBytes = directBytes >= 0
                    ? directBytes
                    : binaryResponse != null
                        ? AppendReply(replies, binaryResponse)
                        : AppendReply(replies, response);
                RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageRespond, operation, stageStart, null);

                errorType = RedishInstrumentation.ErrorReplyCode(response);
                if (errorType != null && outcome == RedishTelemetry.OutcomeOk) outcome = RedishTelemetry.OutcomeError;
                RedishInstrumentation.RecordLookup(operation, response);
            }
            catch (Exception ex)
            {
                if (executeOpen) RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageExecute, operation, stageStart, ex);
                else RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageRespond, operation, stageStart, ex);

                outcome = RedishTelemetry.OutcomeException;
                errorType = ex.GetType().Name;
                failure = ex;

                _Logging.Warn(_Header + $"error processing command{Environment.NewLine}{ex.ToString()}");
                responseBytes = AppendReply(replies, "-ERR internal server error\r\n");
            }
            finally
            {
                RedishInstrumentation.CommandCompleted(commandActivity, operation, commandStart, outcome, errorType, responseBytes, failure);
            }
        }

        private static int AppendReply(RespReplyBuffer replies, string response)
        {
            // Replies are built as strings whose chars are bytes (values were decoded as Latin-1, and bulk lengths
            // count chars), so they are encoded back as Latin-1, straight into the pooled reply buffer.
            int length = response.Length;
            if (length == 0) return 0;
            Span<byte> target = replies.GetSpan(length);
            int written = Encoding.Latin1.GetBytes(response, target);
            replies.Advance(written);
            return written;
        }

        private static int AppendLatin1Bulk(RespReplyBuffer replies, string value)
        {
            // $<len>\r\n<value>\r\n, with the value encoded in place.
            int before = replies.Length;
            using (RespBulkScope bulk = replies.BeginBulk())
            {
                if (value.Length > 0)
                {
                    Span<byte> target = bulk.GetSpan(value.Length);
                    bulk.Advance(Encoding.Latin1.GetBytes(value, target));
                }
            }

            return replies.Length - before;
        }

        private static int AppendReply(RespReplyBuffer replies, byte[] response)
        {
            replies.AppendRaw(response);
            return response.Length;
        }

        private RespVersionEnum GetClientRespVersion(Guid clientGuid)
        {
            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo clientInfo))
            {
                return clientInfo.RespVersion;
            }
            return RespVersionEnum.RESP2; // Default to RESP2
        }

        private string FormatBooleanResponse(bool value, Guid clientGuid)
        {
            return RespFormatter.FormatBoolean(value, GetClientRespVersion(clientGuid));
        }

        private string FormatNullResponse(Guid clientGuid)
        {
            return RespFormatter.FormatNull(GetClientRespVersion(clientGuid));
        }

        private static RespListenerSettings CreateListenerSettings(ServerSettings settings)
        {
            RespListenerSettings listenerSettings = new RespListenerSettings
            {
                Framing = RespFramingEnum.Redis,
                MaxBulkLength = settings.MaxBulkLength,
                DecodeValues = false,          // commands are read from Arguments
                RetainMessageBytes = false
            };

            if (settings.Tls.Enabled)
            {
                if (string.IsNullOrEmpty(settings.Tls.CertificateFile))
                    throw new ArgumentException("Tls.CertificateFile is required when Tls.Enabled is true.");
                listenerSettings.Tls.Enabled = true;
                listenerSettings.Tls.Certificate = new X509Certificate2(settings.Tls.CertificateFile, settings.Tls.CertificatePassword);
                listenerSettings.Tls.HandshakeTimeoutMs = settings.Tls.HandshakeTimeoutMs;
            }

            return listenerSettings;
        }

        private void Log(string message, bool isError = false)
        {
            if (_Logging != null)
            {
                if (isError)
                    _Logging.Warn(_Header + message);
                else
                    _Logging.Debug(_Header + message);
            }
            else
            {
                _Logging.Debug(_Header + message);
            }
        }

        private void LogDebug(string message)
        {
            if (!_EnableDebugLogging) return;
            _Logging.Debug(_Header + message);
        }

        private KeyspaceRouter CreateStorage(ServerSettings settings)
        {
            StorageSettings storage = settings.Storage ?? new StorageSettings();
            int databaseCount = Math.Max(1, settings.DatabaseCount);
            List<StorageBase> databases = new List<StorageBase>(databaseCount);

            switch (storage.Mode)
            {
                case StorageModeEnum.Sqlite:
                    SqliteStore store = new SqliteStore(storage.Sqlite, _Locks);
                    _SqliteStore = store;
                    _Logging.Info(_Header + $"SQLite storage: {store.DatabasePath} (cache {storage.Sqlite.CacheMaxBytes} bytes in {storage.Sqlite.CacheShards} shards, synchronous {storage.Sqlite.Synchronous})");
                    for (int i = 0; i < databaseCount; i++) databases.Add(new SqliteKeyspace(store, i));
                    return new KeyspaceRouter(databases, store.Commit, store);

                case StorageModeEnum.Ram:
                default:
                    _Logging.Debug(_Header + "initializing RAM storage");
                    for (int i = 0; i < databaseCount; i++) databases.Add(new DictionaryStorage());
                    return new KeyspaceRouter(databases, null, null);
            }
        }

        // Redis's text: the name as sent (up to 128 characters) and, when there are any, the first arguments, up to
        // 128 characters in all.
        private static string UnknownCommandReply(string[] commandArgs)
        {
            string name = commandArgs[0].Length > 128 ? commandArgs[0].Substring(0, 128) : commandArgs[0];
            StringBuilder args = new StringBuilder();
            for (int i = 1; i < commandArgs.Length && args.Length < 128; i++)
            {
                int room = 128 - args.Length;
                string arg = commandArgs[i].Length > room ? commandArgs[i].Substring(0, room) : commandArgs[i];
                args.Append('\'').Append(arg).Append("' ");
            }

            string suffix = commandArgs.Length > 1 ? ", with args beginning with: " + Sanitize(args.ToString()) : "";
            return "-ERR unknown command '" + Sanitize(name) + "'" + suffix + "\r\n";
        }

        // Error replies are one line: Redis replaces CR and LF in them with spaces.
        private static string Sanitize(string text)
        {
            return text.Replace('\r', ' ').Replace('\n', ' ');
        }

        private long TotalKeyCount()
        {
            long total = 0;
            for (int i = 0; i < _Router.DatabaseCount; i++) total += _Router.Database(i).Count;
            return total;
        }

        private static List<string> KeysOf(CommandInfo? info, string[] args)
        {
            List<string> keys = new List<string>(2);
            info?.AddKeys(args, keys);
            return keys;
        }

        // Redis's order: unknown command and wrong arity first (the switch reports unknown commands), then
        // authentication, then command permission, then key permission.
        private static string? CheckAccess(CommandInfo? info, string[] args, List<string> keys, ClientInfo? client)
        {
            // A connection with no state (it should not happen) is treated as unauthenticated.
            AclUser? user = client?.User;

            // Fail closed: a command without a table entry is unknown, as it is to Redis, so a command added to the
            // dispatch switch without a CommandTable entry can never bypass authentication or permissions.
            if (info == null) return UnknownCommandReply(args);

            if (!info.AcceptsArgumentCount(args.Length))
            {
                if (info.Name == "auth") RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeInvalidArguments);
                return $"-ERR wrong number of arguments for '{info.Name}' command\r\n";
            }

            if (user == null)
            {
                if (info.IsNoAuth) return null;
                RedishInstrumentation.AuthRejected(RedishTelemetry.ReasonNoAuth);
                return "-NOAUTH Authentication required.\r\n";
            }

            if (!user.CanRun(info))
            {
                RedishInstrumentation.AuthRejected(RedishTelemetry.ReasonNoPerm);
                return $"-NOPERM User {user.Name} has no permissions to run the '{info.Name}' command\r\n";
            }

            foreach (string key in keys)
            {
                if (!user.CanAccessKey(key))
                {
                    RedishInstrumentation.AuthRejected(RedishTelemetry.ReasonNoPerm);
                    return "-NOPERM No permissions to access a key\r\n";
                }
            }

            return null;
        }

        private string HandleScanCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 2) return "-ERR wrong number of arguments for 'scan' command\r\n";
            if (!ulong.TryParse(commandArgs[1], out ulong cursor)) return "-ERR invalid cursor\r\n";

            string? pattern = null;
            string? type = null;
            int count = 10;
            for (int i = 2; i < commandArgs.Length; i++)
            {
                string option = commandArgs[i].ToUpperInvariant();
                if (i + 1 >= commandArgs.Length) return "-ERR syntax error\r\n";
                if (option == "MATCH")
                {
                    pattern = commandArgs[++i];
                }
                else if (option == "COUNT")
                {
                    if (!int.TryParse(commandArgs[++i], out count)) return "-ERR value is not an integer or out of range\r\n";
                    if (count < 1) return "-ERR syntax error\r\n";
                }
                else if (option == "TYPE")
                {
                    type = commandArgs[++i].ToLowerInvariant();
                }
                else
                {
                    return "-ERR syntax error\r\n";
                }
            }

            ScanPage page = _Storage.Scan(cursor, count);
            List<string> keys = new List<string>();
            foreach (string key in page.Keys)
            {
                if (pattern != null && !GlobMatcher.IsMatch(pattern, key)) continue;
                if (type != null && TypeName(_Storage.GetType(key)) != type) continue;
                keys.Add(key);
            }

            string next = page.NextCursor.ToString();
            StringBuilder sb = new StringBuilder();
            sb.Append("*2\r\n$").Append(next.Length).Append("\r\n").Append(next).Append("\r\n");
            sb.Append('*').Append(keys.Count).Append("\r\n");
            foreach (string key in keys) sb.Append('$').Append(key.Length).Append("\r\n").Append(key).Append("\r\n");
            return sb.ToString();
        }

        private static string? TypeName(RedisValueType? type)
        {
            switch (type)
            {
                case RedisValueType.String: return "string";
                case RedisValueType.List: return "list";
                case RedisValueType.Set: return "set";
                case RedisValueType.SortedSet: return "zset";
                case RedisValueType.Hash: return "hash";
                case RedisValueType.Stream: return "stream";
                case RedisValueType.Json: return "rejson-rl";
                default: return null;
            }
        }

        private static string GetOperatingSystemName()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return "Windows";
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return "Linux";
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return "Darwin";
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.FreeBSD))
            {
                return "FreeBSD";
            }
            else
            {
                // Fallback to generic OS description
                return Environment.OSVersion.Platform.ToString();
            }
        }

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}