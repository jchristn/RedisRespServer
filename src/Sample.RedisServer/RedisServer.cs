namespace Sample.RedisServer
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading.Tasks;
    using RedisResp;

    /// <summary>
    /// A Redis-compatible server implementation with in-memory storage.
    /// </summary>
    /// <remarks>
    /// This class implements a subset of Redis commands using the RedisRespServer library
    /// for protocol handling and in-memory storage for data persistence. Supported commands
    /// include GET, SET, DEL, EXISTS, KEYS, PING, and FLUSHDB.
    /// </remarks>
    public class RedisServer : IDisposable
    {
        private static readonly bool _DebugLogging = false;

        /// <summary>
        /// Gets the port number on which the server is listening.
        /// </summary>
        /// <value>The TCP port number.</value>
        public int Port { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the server is currently running.
        /// </summary>
        /// <value>true if the server is running; otherwise, false.</value>
        public bool IsRunning => _RespListener?.IsListening ?? false;

        /// <summary>
        /// Gets the current number of keys stored in the database.
        /// </summary>
        /// <value>The count of stored key-value pairs.</value>
        public int KeyCount => _Storage.Count(kvp => !kvp.Value.IsExpired);

        private readonly RespListener _RespListener;
        private readonly ConcurrentDictionary<string, RedisValue> _Storage = new();
        private readonly ConcurrentDictionary<Guid, TcpClient> _ClientConnections = new();
        private readonly ConcurrentDictionary<Guid, ClientInfo> _ClientInfos = new();
        private readonly DateTime _StartUtc = DateTime.UtcNow;
        private long _NextClientId = 1;
        private readonly StringHandler _StringHandler;
        private readonly HashHandler _HashHandler;
        private readonly KeyHandler _KeyHandler;
        private readonly ConnectionHandler _ConnectionHandler;
        private readonly ServerHandler _ServerHandler;

        /// <summary>
        /// Initializes a new instance of the <see cref="RedisServer"/> class.
        /// </summary>
        /// <param name="port">The port number to listen on. Defaults to 6379 (standard Redis port).</param>
        /// <remarks>
        /// Creates a new Redis server instance that will listen on the specified port.
        /// The server uses in-memory storage and supports a subset of Redis commands.
        /// Call <see cref="StartAsync"/> to begin accepting client connections.
        /// </remarks>
        public RedisServer(int port = 6379)
        {
            Port = port;
            _RespListener = new RespListener(port);

            _StringHandler = new StringHandler(_Storage);
            _HashHandler = new HashHandler(_Storage);
            _KeyHandler = new KeyHandler(_Storage);
            _ConnectionHandler = new ConnectionHandler(_ClientInfos);
            _ServerHandler = new ServerHandler();

            _RespListener.ArrayReceived += OnArrayReceived;
            _RespListener.BulkStringReceived += OnBulkStringReceived;
            _RespListener.ClientConnected += OnClientConnected;
            _RespListener.ClientDisconnected += OnClientDisconnected;
            _RespListener.ErrorOccurred += OnErrorOccurred;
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
            if (IsRunning)
            {
                throw new InvalidOperationException("Server is already running.");
            }

            Console.WriteLine($"Redis Server starting on port {Port}...");
            await _RespListener.StartAsync(cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"Redis Server ready to accept connections on port {Port}");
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

            Console.WriteLine("Shutting down Redis Server...");
            _RespListener.Stop();
            _ClientConnections.Clear();
            Console.WriteLine("Redis Server stopped.");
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

            return _Storage.TryGetValue(key, out RedisValue? value) && !value.IsExpired;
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
                return _Storage.Where(kvp => !kvp.Value.IsExpired).Select(kvp => kvp.Key).ToArray();
            }

            // Simple pattern matching - could be enhanced with proper glob pattern support
            return _Storage.Where(kvp => !kvp.Value.IsExpired && kvp.Key.Contains(pattern.Replace("*", "")))
                          .Select(kvp => kvp.Key).ToArray();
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
        /// Releases all resources used by the <see cref="RedisServer"/>.
        /// </summary>
        /// <remarks>
        /// This method stops the server if it's running and disposes of the underlying listener.
        /// After calling this method, the server instance cannot be reused.
        /// </remarks>
        public void Dispose()
        {
            Stop();
            _RespListener?.Dispose();
        }

        private async void OnArrayReceived(object? sender, RespDataReceivedEventArgs e)
        {
            try
            {
                // Requests carry their arguments as bytes; this sample works with strings, so it decodes them
                // explicitly (Latin-1 keeps every byte).
                if (e.Arguments == null || e.Arguments.Count == 0) return;
                object[] arrayData = new object[e.Arguments.Count];
                for (int i = 0; i < arrayData.Length; i++) arrayData[i] = System.Text.Encoding.Latin1.GetString(e.Arguments[i]);

                // Convert array elements to strings and process as Redis command
                List<string> commandArgs = new List<string>();
                List<object> rawElements = new List<object>(); // Preserve raw data for binary commands
                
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
                    Console.WriteLine($"Received array command: {string.Join(" ", commandArgs)}");
                    if (_DebugLogging)
                    {
                        Console.WriteLine($"DEBUG OnArrayReceived: e.RawBytes = {(e.RawBytes == null ? "null" : $"byte[{e.RawBytes.Length}]")}");
                    }
                    await HandleRedisCommand(commandArgs.ToArray(), e.ClientGUID, rawElements.ToArray(), e.RawBytes, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error handling array command: {ex.Message}");
            }
        }

        private async void OnBulkStringReceived(object? sender, RespDataReceivedEventArgs e)
        {
            try
            {
                if (e.Value is not string command) return;

                Console.WriteLine($"Received command: {command}");
                await HandleSimpleCommand(command, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error handling bulk string command: {ex.Message}");
            }
        }

        private void OnClientConnected(object? sender, ClientConnectedEventArgs e)
        {
            Console.WriteLine($"Client connected: {e.GUID} from {e.RemoteEndPoint}");
            
            // Retrieve and store client connection for response sending
            RedisResp.ClientInfo clientInfo = _RespListener.RetrieveClientByGuid(e.GUID);
            if (clientInfo?.TcpClient != null)
            {
                _ClientConnections[e.GUID] = clientInfo.TcpClient;
                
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
            if (_ClientInfos.TryGetValue(e.GUID, out ClientInfo? clientInfo))
            {
                TimeSpan duration = DateTime.UtcNow - clientInfo.ConnectedAt;
                Console.WriteLine($"Client disconnected: {e.GUID} - {e.Reason} (connected for {duration.TotalSeconds:F2}s, lib: {clientInfo.LibraryName} {clientInfo.LibraryVersion})");
            }
            else
            {
                Console.WriteLine($"Client disconnected: {e.GUID} - {e.Reason}");
            }
            
            _ClientConnections.TryRemove(e.GUID, out _);
            _ClientInfos.TryRemove(e.GUID, out _);
        }

        private void OnErrorOccurred(object? sender, ErrorEventArgs e)
        {
            string clientInfo = e.GUID.HasValue ? $" (Client: {e.GUID})" : "";
            Console.WriteLine($"Error occurred: {e.Message}{clientInfo}");
            
            if (e.Exception != null)
            {
                Console.WriteLine($"Exception details: {e.Exception}");
            }
        }

        private async Task HandleSimpleCommand(string commandData, CancellationToken cancellationToken = default)
        {
            try
            {
                // Parse basic commands from the raw data
                // This is a simplified parser - real Redis protocol parsing is more complex
                string[] lines = commandData.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return;

                // Extract command and arguments
                List<string> commandParts = new List<string>();
                
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.StartsWith("*") || line.StartsWith("$")) continue;
                    if (line.StartsWith("+") || line.StartsWith("-") || line.StartsWith(":")) continue;
                    
                    commandParts.Add(line);
                }

                if (commandParts.Count == 0) return;

                string command = commandParts[0].ToUpperInvariant();
                
                switch (command)
                {
                    case "PING":
                        Console.WriteLine("Executed: PING -> PONG");
                        break;
                        
                    case "GET":
                        if (commandParts.Count > 1)
                        {
                            string? value = Get(commandParts[1]);
                            Console.WriteLine($"Executed: GET {commandParts[1]} -> {value ?? "(null)"}");
                        }
                        break;
                        
                    case "SET":
                        if (commandParts.Count > 2)
                        {
                            Set(commandParts[1], commandParts[2]);
                            Console.WriteLine($"Executed: SET {commandParts[1]} {commandParts[2]} -> OK");
                        }
                        break;
                        
                    case "DEL":
                        if (commandParts.Count > 1)
                        {
                            bool deleted = Delete(commandParts[1]);
                            Console.WriteLine($"Executed: DEL {commandParts[1]} -> {(deleted ? 1 : 0)}");
                        }
                        break;
                        
                    case "EXISTS":
                        if (commandParts.Count > 1)
                        {
                            bool exists = Exists(commandParts[1]);
                            Console.WriteLine($"Executed: EXISTS {commandParts[1]} -> {(exists ? 1 : 0)}");
                        }
                        break;
                        
                    case "KEYS":
                        string pattern = commandParts.Count > 1 ? commandParts[1] : "*";
                        string[] keys = Keys(pattern);
                        Console.WriteLine($"Executed: KEYS {pattern} -> [{string.Join(", ", keys)}]");
                        break;
                        
                    case "FLUSHDB":
                        FlushDatabase();
                        Console.WriteLine("Executed: FLUSHDB -> OK");
                        break;
                        
                    case "TYPE":
                        if (commandParts.Count > 1)
                        {
                            string key = commandParts[1];
                            bool exists = Exists(key);
                            string type = exists ? "string" : "none";
                            Console.WriteLine($"Executed: TYPE {key} -> {type}");
                        }
                        break;

                    case "TTL":
                        if (commandParts.Count > 1)
                        {
                            string key = commandParts[1];
                            Console.WriteLine($"Executed: TTL {key} -> -1 (no expiration)");
                        }
                        break;

                    case "STRLEN":
                        if (commandParts.Count > 1)
                        {
                            string key = commandParts[1];
                            string? value = Get(key);
                            int length = value?.Length ?? 0;
                            Console.WriteLine($"Executed: STRLEN {key} -> {length}");
                        }
                        break;

                    case "GETRANGE":
                        if (commandParts.Count > 3)
                        {
                            string key = commandParts[1];
                            string value = Get(key) ?? "";
                            Console.WriteLine($"Executed: GETRANGE {key} -> substring");
                        }
                        break;
                        
                    default:
                        Console.WriteLine($"Unknown command: {command}");
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error processing command: {ex.Message}");
            }

            await Task.CompletedTask.ConfigureAwait(false);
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

            try
            {
                switch (command)
                {
                    case "PING":
                        response = "+PONG\r\n";
                        Console.WriteLine("Executed: PING -> PONG");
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
                            
                            await SendBinaryResponse(clientGuid, respResponse, cancellationToken).ConfigureAwait(false);
                            Console.WriteLine($"Executed: ECHO (binary preserved) -> {echoBytes.Length} bytes");
                            return; // Skip the normal response handling since we sent binary response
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
                            response = value != null ? $"${value.Length}\r\n{value}\r\n" : "$-1\r\n";
                            Console.WriteLine($"Executed: GET {commandArgs[1]} -> {value ?? "(null)"}");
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
                            Console.WriteLine($"Executed: SET {commandArgs[1]} {commandArgs[2]} -> OK");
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
                            response = $":{(deleted ? 1 : 0)}\r\n";
                            Console.WriteLine($"Executed: DEL {commandArgs[1]} -> {(deleted ? 1 : 0)}");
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
                            response = $":{(exists ? 1 : 0)}\r\n";
                            Console.WriteLine($"Executed: EXISTS {commandArgs[1]} -> {(exists ? 1 : 0)}");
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
                        Console.WriteLine($"Executed: KEYS {pattern} -> [{string.Join(", ", keys)}]");
                        break;

                    case "SCAN":
                        // SCAN cursor [MATCH pattern] [COUNT count]
                        // For simplicity, we'll implement a basic SCAN that ignores cursor and always returns all keys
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
                        Console.WriteLine($"Executed: SCAN {scanCursor} MATCH {scanPattern} -> [{string.Join(", ", scanKeys)}]");
                        break;

                    case "FLUSHDB":
                        FlushDatabase();
                        response = "+OK\r\n";
                        Console.WriteLine("Executed: FLUSHDB -> OK");
                        break;

                    case "CLIENT":
                        response = _ConnectionHandler.HandleClientCommand(commandArgs, clientGuid);
                        break;

                    case "INFO":
                        response = HandleInfoCommand(commandArgs);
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

                    case "AUTH":
                        response = _ConnectionHandler.HandleAuthCommand(commandArgs);
                        break;

                    case "HELLO":
                        response = _ConnectionHandler.HandleHelloCommand(commandArgs);
                        break;

                    case "COMMAND":
                        response = _ServerHandler.HandleCommandCommand(commandArgs);
                        break;

                    case "SELECT":
                        response = _ConnectionHandler.HandleSelectCommand(commandArgs);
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

                    case "TYPE":
                        response = _KeyHandler.HandleTypeCommand(commandArgs);
                        break;

                    case "TTL":
                        response = _KeyHandler.HandleTtlCommand(commandArgs);
                        break;

                    case "STRLEN":
                        response = _StringHandler.HandleStrlenCommand(commandArgs);
                        break;

                    case "GETRANGE":
                        response = _StringHandler.HandleGetrangeCommand(commandArgs);
                        break;

                    case "MGET":
                        response = _StringHandler.HandleMgetCommand(commandArgs);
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

                    case "HGETALL":
                        response = _HashHandler.HandleHgetallCommand(commandArgs);
                        break;

                    case "HLEN":
                        response = _HashHandler.HandleHlenCommand(commandArgs);
                        break;

                    case "INCRBYFLOAT":
                        response = _StringHandler.HandleIncrByFloatCommand(commandArgs);
                        break;

                    case "EXPIRE":
                        response = _KeyHandler.HandleExpireCommand(commandArgs);
                        break;

                    case "PERSIST":
                        response = _KeyHandler.HandlePersistCommand(commandArgs);
                        break;

                    // String commands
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

                    default:
                        response = $"-ERR unknown command '{command}'\r\n";
                        Console.WriteLine($"Unknown command: {command}");
                        break;
                }

                await SendStringResponse(clientGuid, response, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error processing command: {ex.Message}");
                await SendStringResponse(clientGuid, "-ERR internal server error\r\n", cancellationToken).ConfigureAwait(false);
            }
        }

        private string HandleInfoCommand(string[] commandArgs)
        {
            string section = commandArgs.Length > 1 ? commandArgs[1].ToLowerInvariant() : "default";
            
            double uptime = (DateTime.UtcNow - _StartUtc).TotalSeconds;
            StringBuilder info = new StringBuilder();
            
            switch (section)
            {
                case "server":
                    info.Append("# Server\r\n");
                    info.Append("redis_version:7.0.0\r\n");
                    info.Append("redis_git_sha1:00000000\r\n");
                    info.Append("redis_git_dirty:0\r\n");
                    info.Append("redis_build_id:0\r\n");
                    info.Append("redis_mode:standalone\r\n");
                    info.Append("os:Windows\r\n");
                    info.Append("arch_bits:64\r\n");
                    info.Append($"multiplexing_api:select\r\n");
                    info.Append($"process_id:{Environment.ProcessId}\r\n");
                    info.Append($"tcp_port:{Port}\r\n");
                    info.Append($"uptime_in_seconds:{(int)uptime}\r\n");
                    info.Append($"uptime_in_days:{(int)(uptime / 86400)}\r\n");
                    break;
                    
                case "replication":
                    info.Append("# Replication\r\n");
                    info.Append("role:master\r\n");
                    info.Append("connected_slaves:0\r\n");
                    info.Append("master_repl_offset:0\r\n");
                    info.Append("repl_backlog_active:0\r\n");
                    info.Append("repl_backlog_size:1048576\r\n");
                    break;
                    
                default:
                    info.Append("# Server\r\n");
                    info.Append("redis_version:7.0.0\r\n");
                    info.Append("redis_git_sha1:00000000\r\n");
                    info.Append("redis_git_dirty:0\r\n");
                    info.Append("redis_build_id:0\r\n");
                    info.Append("redis_mode:standalone\r\n");
                    info.Append("os:Windows\r\n");
                    info.Append("arch_bits:64\r\n");
                    info.Append($"process_id:{Environment.ProcessId}\r\n");
                    info.Append($"tcp_port:{Port}\r\n");
                    info.Append($"uptime_in_seconds:{(int)uptime}\r\n");
                    info.Append("\r\n");
                    info.Append("# Replication\r\n");
                    info.Append("role:master\r\n");
                    info.Append("connected_slaves:0\r\n");
                    info.Append("master_repl_offset:0\r\n");
                    break;
            }
            
            string infoString = info.ToString().TrimEnd('\r', '\n');
            byte[] infoBytes = System.Text.Encoding.UTF8.GetBytes(infoString);
            Console.WriteLine($"Executed: INFO {section} -> {infoBytes.Length} bytes");
            return $"${infoBytes.Length}\r\n{infoString}\r\n";
        }

        private async Task SendStringResponse(
            Guid clientGuid, 
            string response,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (_ClientConnections.TryGetValue(clientGuid, out TcpClient? client) && client.Connected)
                {
                    byte[] data = System.Text.Encoding.UTF8.GetBytes(response);
                    System.IO.Stream stream = _RespListener.RetrieveClientByGuid(clientGuid)?.Stream ?? client.GetStream();
                    await stream.WriteAsync(data, 0, data.Length, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    Console.WriteLine($"Client {clientGuid} not found or disconnected");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error sending response to client {clientGuid}: {ex.Message}");
                // Remove disconnected client
                _ClientConnections.TryRemove(clientGuid, out _);
                _ClientInfos.TryRemove(clientGuid, out _);
            }
        }

        private async Task SendBinaryResponse(
            Guid clientGuid, 
            byte[] binaryData,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (_ClientConnections.TryGetValue(clientGuid, out TcpClient? client) && client.Connected)
                {
                    System.IO.Stream stream = _RespListener.RetrieveClientByGuid(clientGuid)?.Stream ?? client.GetStream();
                    await stream.WriteAsync(binaryData, 0, binaryData.Length, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    Console.WriteLine($"Client {clientGuid} not found or disconnected");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error sending binary response to client {clientGuid}: {ex.Message}");
                // Remove disconnected client
                _ClientConnections.TryRemove(clientGuid, out _);
                _ClientInfos.TryRemove(clientGuid, out _);
            }
        }
    }
}