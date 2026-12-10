 namespace Redish.Server
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net.Sockets;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;
    using RedisResp;
    using Redish.Server.Handlers;
    using Redish.Server.Settings;
    using Redish.Server.Storage;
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
        public int KeyCount => _Storage.GetActiveKeys().Count();

        /// <summary>
        /// Gets the RespInterface instance used by this server.
        /// </summary>
        /// <value>The RespInterface providing event handling and authentication functionality.</value>
        public RespInterface RespInterface => _Resp;

        private readonly ServerSettings _Settings;
        private readonly RespInterface _Resp;
        private readonly StorageBase _Storage;
        private readonly ConcurrentDictionary<Guid, TcpClient> _Clients = new();
        private readonly ConcurrentDictionary<Guid, ClientInfo> _ClientInfos = new();
        private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _ClientWriteLocks = new();
        private readonly DateTime _StartUtc = DateTime.UtcNow;
        private long _NextClientId = 1;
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
        private InlineCommandHandler _InlineCommandHandler;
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
            
            _Storage = CreateStorage(_Settings.Storage);
            RespListener listener = new RespListener(_Settings.Port);
            _Resp = new RespInterface(listener);

            // Expose state to the observable gauges (keys, clients, build and config facts)
            _TelemetrySource = new ServerTelemetrySource(
                _Settings.Storage.Mode.ToString(),
                _Settings.RedisCompatibilityVersion,
                _Settings.DatabaseCount,
                _StartUtc,
                () => _Storage.Count,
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
            _ConnectionHandler = new ConnectionHandler(_Logging, _Resp, _ClientInfos, _Settings);
            _ServerHandler = new ServerHandler(_Logging, _Settings);
            _ServerInfoHandler = new ServerInfoHandler(_Logging, _Settings, Port, _StartUtc, () => KeyCount, () => _NextClientId);
            _InlineCommandHandler = new InlineCommandHandler(_Logging, this);

            // Subscribe to events using traditional event handlers
            _Resp.ArrayReceived += OnArrayReceived;
            _Resp.BulkStringReceived += OnBulkStringReceived;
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
            _Clients.Clear();
            _ClientWriteLocks.Clear();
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

            return _Storage.TryRemove(key, out _);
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

        private async void OnArrayReceived(object? sender, RespDataReceivedEventArgs e)
        {
            try
            {
                if (e.Value is not object[] arrayData || arrayData.Length == 0) return;

                // Convert array elements to strings and process as Redis command
                List<string> commandArgs = new List<string>();
                List<object?> rawElements = new List<object?>(); // Preserve raw data for binary commands
                
                foreach (object element in arrayData)
                {
                    rawElements.Add(element);
                    if (element != null)
                    {
                        commandArgs.Add(element.ToString()!);
                    }
                }

                if (commandArgs.Count > 0)
                {
                    Log($"received array command: {string.Join(" ", commandArgs)}");
                    if (_EnableDebugLogging)
                    {
                        LogDebug($"OnArrayReceived: e.RawBytes = {(e.RawBytes == null ? "null" : $"byte[{e.RawBytes.Length}]")}");
                    }
                    await HandleRedisCommand(commandArgs.ToArray(), e.ClientGUID, rawElements?.Cast<object>().ToArray(), e.RawBytes, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Log($"error handling array command:{Environment.NewLine}{ex.ToString()}", true);
            }
        }

        private async void OnBulkStringReceived(object? sender, RespDataReceivedEventArgs e)
        {
            try
            {
                if (e.Value is not string command) return;

                Log($"received bulk string command: {command}");
                await _InlineCommandHandler.HandleSimpleCommand(command, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"error handling bulk string command:{Environment.NewLine}{ex.ToString()}", true);
            }
        }

        private void OnClientConnected(object? sender, ClientConnectedEventArgs e)
        {
            Log($"client connected: {e.GUID} from {e.RemoteEndPoint}");
            
            // Retrieve and store client connection for response sending
            RedisResp.ClientInfo? clientInfo = _Resp.Listener.RetrieveClientByGuid(e.GUID);
            if (clientInfo?.TcpClient != null)
            {
                _ClientWriteLocks.TryAdd(e.GUID, new SemaphoreSlim(1, 1));
                _Clients[e.GUID] = clientInfo.TcpClient;
                
                // Create client info entry
                int clientId = (int)System.Threading.Interlocked.Increment(ref _NextClientId);
                _ClientInfos[e.GUID] = new ClientInfo
                {
                    ClientId = clientId,
                    ConnectedAt = DateTime.UtcNow
                };
            }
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
            
            _Clients.TryRemove(e.GUID, out _);
            _ClientInfos.TryRemove(e.GUID, out _);
            _ClientWriteLocks.TryRemove(e.GUID, out _);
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

        private async Task HandleRedisCommand(
            string[] commandArgs, 
            Guid clientGuid, 
            object[]? rawElements = null, 
            byte[]? arrayRawBytes = null,
            CancellationToken cancellationToken = default)
        {
            if (commandArgs.Length == 0) return;

            string command = commandArgs[0].ToUpperInvariant();
            string response;
            byte[]? binaryResponse = null;

            // Track client activity
            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo activityInfo))
            {
                activityInfo.LastActivityUtc = DateTime.UtcNow;
                activityInfo.LastCommand = command;
            }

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
                switch (command)
                {
                    case "PING":
                        response = "+PONG\r\n";
                        _Logging.Debug(_Header + "executed: PING -> PONG");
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
                            _Logging.Debug(_Header + $"executed: ECHO (binary preserved) -> {echoBytes.Length} bytes");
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
                            response = value != null ? $"${value.Length}\r\n{value}\r\n" : FormatNullResponse(clientGuid);
                            _Logging.Debug(_Header + $"executed: GET {commandArgs[1]} -> {value ?? "(null)"}");
                        }
                        else
                        {
                            response = "-ERR wrong number of arguments for 'get' command\r\n";
                        }
                        break;

                    case "SET":
                        if (commandArgs.Length > 2)
                        {
                            Set(commandArgs[1], commandArgs[2]);
                            response = "+OK\r\n";
                            _Logging.Debug(_Header + $"executed: SET {commandArgs[1]} {commandArgs[2]} -> OK");
                        }
                        else
                        {
                            response = "-ERR wrong number of arguments for 'set' command\r\n";
                        }
                        break;

                    case "DEL":
                        if (commandArgs.Length > 1)
                        {
                            bool deleted = Delete(commandArgs[1]);
                            response = FormatBooleanResponse(deleted, clientGuid);
                            _Logging.Debug(_Header + $"executed: DEL {commandArgs[1]} -> {(deleted ? 1 : 0)}");
                        }
                        else
                        {
                            response = "-ERR wrong number of arguments for 'del' command\r\n";
                        }
                        break;

                    case "EXISTS":
                        if (commandArgs.Length > 1)
                        {
                            bool exists = Exists(commandArgs[1]);
                            response = FormatBooleanResponse(exists, clientGuid);
                            _Logging.Debug(_Header + $"executed: EXISTS {commandArgs[1]} -> {(exists ? 1 : 0)}");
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
                        _Logging.Debug(_Header + $"executed: KEYS {pattern} -> [{string.Join(", ", keys)}]");
                        break;

                    case "FLUSHDB":
                        FlushDatabase();
                        response = "+OK\r\n";
                        _Logging.Debug(_Header + "executed: FLUSHDB -> OK");
                        break;

                    case "AUTH":
                        response = _ConnectionHandler.HandleAuthCommand(commandArgs);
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
                        response = _ServerHandler.HandleAclCommand(commandArgs);
                        break;

                    case "MODULE":
                        response = _ServerHandler.HandleModuleCommand(commandArgs);
                        break;

                    case "LATENCY":
                        response = _ServerHandler.HandleLatencyCommand(commandArgs);
                        break;

                    case "SCAN":
                        string scanCursor = commandArgs.Length > 1 ? commandArgs[1] : "0";
                        string scanPattern = "*"; // default pattern
                        
                        // Parse MATCH parameter if present
                        for (int i = 2; i < commandArgs.Length - 1; i++)
                        {
                            if (commandArgs[i].ToUpperInvariant() == "MATCH")
                            {
                                scanPattern = commandArgs[i + 1];
                                break;
                            }
                        }
                        
                        string[] scanKeys = Keys(scanPattern);
                        string scanKeysArray = string.Join("", scanKeys.Select(k => $"${k.Length}\r\n{k}\r\n"));
                        
                        // SCAN returns: [new_cursor, [key1, key2, ...]]
                        // We'll always return cursor "0" to indicate iteration is complete
                        response = $"*2\r\n$1\r\n0\r\n*{scanKeys.Length}\r\n{scanKeysArray}";
                        _Logging.Debug(_Header + $"executed: SCAN {scanCursor} MATCH {scanPattern} -> [{string.Join(", ", scanKeys)}]");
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

                    default:
                        response = $"-ERR unknown command '{command}'\r\n";
                        outcome = RedishTelemetry.OutcomeUnknownCommand;
                        _Logging.Debug(_Header + $"unknown command: {command}");
                        break;
                }

                executeOpen = false;
                RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageExecute, operation, stageStart, null);

                stageStart = Stopwatch.GetTimestamp();
                stageActivity = RedishInstrumentation.StartStage(RedishTelemetry.StageRespond);
                responseBytes = binaryResponse != null
                    ? await SendBinaryResponse(clientGuid, binaryResponse, cancellationToken).ConfigureAwait(false)
                    : await SendStringResponse(clientGuid, response, cancellationToken).ConfigureAwait(false);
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
                responseBytes = await SendStringResponse(clientGuid, "-ERR internal server error\r\n", cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                RedishInstrumentation.CommandCompleted(commandActivity, operation, commandStart, outcome, errorType, responseBytes, failure);
            }
        }

        private Task<int> SendStringResponse(
            Guid clientGuid, 
            string response,
            CancellationToken cancellationToken = default)
        {
            return WriteResponse(clientGuid, System.Text.Encoding.UTF8.GetBytes(response), "response", cancellationToken);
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

        private Task<int> SendBinaryResponse(
            Guid clientGuid, 
            byte[] binaryData,
            CancellationToken cancellationToken = default)
        {
            return WriteResponse(clientGuid, binaryData, "binary response", cancellationToken);
        }

        private async Task<int> WriteResponse(
            Guid clientGuid,
            byte[] data,
            string description,
            CancellationToken cancellationToken)
        {
            try
            {
                // Command handlers run concurrently (the listener raises events without awaiting them), so writes
                // to one client are serialized here; otherwise pipelined replies could interleave or reorder.
                // TCP flow control already applies backpressure when the client is slow to read.
                if (_Clients.TryGetValue(clientGuid, out TcpClient client)
                    && _ClientWriteLocks.TryGetValue(clientGuid, out SemaphoreSlim writeLock)
                    && client.Connected)
                {
                    await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        // ClientInfo.Stream is the TLS stream on a TLS listener, the socket stream otherwise.
                        System.IO.Stream stream = _Resp.Listener.RetrieveClientByGuid(clientGuid)?.Stream ?? client.GetStream();
                        await stream.WriteAsync(data, 0, data.Length, cancellationToken).ConfigureAwait(false);
                        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                        return data.Length;
                    }
                    finally
                    {
                        writeLock.Release();
                    }
                }
                else
                {
                    RedishInstrumentation.ResponseFailed(RedishTelemetry.ErrorClientGone);
                    _Logging.Debug(_Header + $"client {clientGuid} not found or disconnected");
                    return 0;
                }
            }
            catch (Exception ex)
            {
                RedishInstrumentation.ResponseFailed(ex.GetType().Name);
                _Logging.Warn(_Header + $"error sending {description} to client {clientGuid}{Environment.NewLine}{ex.ToString()}");
                // Remove disconnected client
                _Clients.TryRemove(clientGuid, out _);
                _ClientInfos.TryRemove(clientGuid, out _);
                _ClientWriteLocks.TryRemove(clientGuid, out _);
                return 0;
            }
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

        private StorageBase CreateStorage(StorageSettings? settings)
        {
            settings = settings ?? new StorageSettings();
            switch (settings.Mode)
            {
                case StorageModeEnum.Ram:
                default:
                    _Logging.Debug(_Header + "initializing RAM storage");
                    return new DictionaryStorage();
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