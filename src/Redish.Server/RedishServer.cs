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
    /// Requests arrive as <see cref="RespRequest"/> views and are read through <see cref="CommandArguments"/>: keys and
    /// names as Latin-1 strings, values as byte arrays taken from the request. Handlers write replies into the
    /// connection's <see cref="RespReplyBuffer"/>, so a stored value is written from its array (by reference from
    /// 64 KiB) and is never turned into a string.
    /// </remarks>
    public class RedishServer : IDisposable
    {
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning disable CS8602 // Dereference of a possibly null reference.

        #region Public-Members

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

        #endregion


        #region Private-Members

        private static readonly bool _EnableDebugLogging = false;
        private const int ReplyHeadBytes = 32;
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

        #endregion


        #region Constructors-and-Factories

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

        #endregion


        #region Public-Methods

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
        /// Gets a string value's bytes.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The stored bytes, or null when the key does not exist, has expired, or does not hold a string.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        /// <remarks>
        /// The array returned is the stored array itself, not a copy (pending replies may be writing it too): do not
        /// change it. Copy it to keep a version that must not change.
        /// </remarks>
        public byte[]? Get(string key)
        {
            return _StringHandler.Get(key);
        }

        /// <summary>
        /// Gets a string value decoded as UTF-8: a convenience over <see cref="Get"/> for text values.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The text, or null when the key does not exist, has expired, or does not hold a string. Bytes that
        /// are not valid UTF-8 decode to U+FFFD.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        public string? GetString(string key)
        {
            byte[]? value = _StringHandler.Get(key);
            return value == null ? null : Encoding.UTF8.GetString(value);
        }

        /// <summary>
        /// Sets a string value, replacing any value the key holds, and commits it.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The bytes. The array is stored as is, not copied: do not change it afterwards.</param>
        /// <exception cref="ArgumentNullException">Thrown when key or value is null.</exception>
        /// <remarks>
        /// This is SET for an embedding host. Keys are strings whose characters are bytes (Latin-1), as clients see
        /// them: a key a client sends as the bytes <c>caf\xC3\xA9</c> is the string <c>"caf\u00C3\u00A9"</c> here.
        /// </remarks>
        public void Set(string key, byte[] value)
        {
            _StringHandler.Set(key, value);
            _Storage.Commit();
        }

        /// <summary>
        /// Sets a string value from text, encoded as UTF-8: a convenience over <see cref="Set(string, byte[])"/>.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The text.</param>
        /// <exception cref="ArgumentNullException">Thrown when key or value is null.</exception>
        public void Set(string key, string value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            Set(key, Encoding.UTF8.GetBytes(value));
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

        #endregion


        #region Private-Methods

        private void OnRequestReceived(object? sender, RespRequestEventArgs e)
        {
            try
            {
                // The request is a view over the receive buffer, valid until the batch's RequestsParsed: handlers read
                // names and keys as Latin-1 strings and take values as byte arrays (CommandArguments), with no copy of
                // a large value.
                RespRequest request = e.Request;
                if (request.Count == 0) return;
                if (!_ReplyBuffers.TryGetValue(e.ClientGUID, out RespReplyBuffer? buffer)) return;

                CommandArguments args = new CommandArguments(request);
                if (_EnableDebugLogging) LogDebug($"received {(request.IsInline ? "inline" : "multibulk")} command: {string.Join(" ", args)}");
                HandleRedisCommand(args, e.ClientGUID, buffer);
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

        private void HandleRedisCommand(CommandArguments args, Guid clientGuid, RespReplyBuffer replies)
        {
            if (args.Count == 0) return;

            string command = args.String(0).ToUpperInvariant();

            // Track client activity; the buffer's logical writers (null, map, set, boolean) follow the connection's
            // protocol, which HELLO and RESET change.
            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo activityInfo))
            {
                activityInfo.LastActivityUtc = DateTime.UtcNow;
                activityInfo.LastCommand = command;
            }

            replies.Protocol = activityInfo?.RespVersion ?? RespVersionEnum.RESP2;

            Interlocked.Increment(ref _CommandsProcessed);
            CommandInfo? commandInfo = CommandTable.Resolve(args);
            int database = activityInfo?.SelectedDatabase ?? 0;
            List<string> commandKeys = KeysOf(commandInfo, args);

            // Telemetry: one span per command (child of the library's resp.dispatch span) with execute and respond stages.
            string operation = RedishInstrumentation.NormalizeOperation(command);
            long commandStart = Stopwatch.GetTimestamp();
            Activity? commandActivity = RedishInstrumentation.StartCommand(operation, clientGuid, args.Count - 1);
            string outcome = RedishTelemetry.OutcomeOk;
            string? errorType = null;
            Exception? failure = null;
            int replyStart = replies.Length;
            bool hadReferences = replies.HasReferences;
            bool executeOpen = true;
            long stageStart = Stopwatch.GetTimestamp();
            Activity? stageActivity = RedishInstrumentation.StartStage(RedishTelemetry.StageExecute);

            try
            {
                string? refusal = CheckAccess(commandInfo, args, commandKeys, activityInfo);

                // The command runs against its connection's database, holding the locks of the keys it names, so it is
                // atomic with respect to other commands on those keys. Whole-database commands lock in storage.
                using (DatabaseSelection selection = _Router.Select(database))
                using (KeyLockScope? keyLocks = refusal == null && commandKeys.Count > 0 && commandInfo != null && !commandInfo.IsKeyspaceWide
                    ? _Locks.Acquire(database, commandKeys)
                    : null)
                {
                    if (refusal != null)
                    {
                        RespReplies.Raw(replies, refusal);
                        if (commandInfo == null) outcome = RedishTelemetry.OutcomeUnknownCommand;
                    }
                    else if (!Dispatch(command, args, clientGuid, activityInfo, replies))
                    {
                        RespReplies.Raw(replies, UnknownCommandReply(args));
                        outcome = RedishTelemetry.OutcomeUnknownCommand;
                    }

                    // Values changed in place (HSET on a cached hash, for example) are marked so storage saves them.
                    if (refusal == null && commandInfo != null && commandInfo.IsWrite)
                    {
                        foreach (string key in commandKeys) _Storage.MarkWritten(key);
                    }
                }

                executeOpen = false;
                RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageExecute, operation, stageStart, null);

                // The reply was written by the handler; the respond stage reads its outcome from the bytes written.
                stageStart = Stopwatch.GetTimestamp();
                stageActivity = RedishInstrumentation.StartStage(RedishTelemetry.StageRespond);
                Span<byte> head = stackalloc byte[ReplyHeadBytes];
                int headLength = ReadReplyHead(replies, replyStart, hadReferences, head);
                RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageRespond, operation, stageStart, null);

                errorType = RedishInstrumentation.ErrorReplyCode(head.Slice(0, headLength));
                if (errorType != null && outcome == RedishTelemetry.OutcomeOk) outcome = RedishTelemetry.OutcomeError;
                RedishInstrumentation.RecordLookup(operation, head.Slice(0, headLength));
            }
            catch (Exception ex)
            {
                if (executeOpen) RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageExecute, operation, stageStart, ex);
                else RedishInstrumentation.StageCompleted(stageActivity, RedishTelemetry.StageRespond, operation, stageStart, ex);

                outcome = RedishTelemetry.OutcomeException;
                errorType = ex.GetType().Name;
                failure = ex;

                _Logging.Warn(_Header + $"error processing command{Environment.NewLine}{ex.ToString()}");
                RespReplies.Error(replies, "ERR internal server error");
            }
            finally
            {
                RedishInstrumentation.CommandCompleted(commandActivity, operation, commandStart, outcome, errorType, replies.Length - replyStart, failure);
            }
        }

        // Runs a command's handler, which writes its reply. Returns false for a command with no handler.
        private bool Dispatch(string command, CommandArguments args, Guid clientGuid, ClientInfo? activityInfo, RespReplyBuffer replies)
        {
            switch (command)
            {
                case "PING":
                    RespReplies.Status(replies, "PONG");
                    return true;

                case "ECHO":
                    replies.AppendBulk(args.Span(1));
                    return true;

                case "GET":
                    _StringHandler.HandleGetCommand(args, replies);
                    return true;

                case "SET":
                    // Not the public Set: it commits, and committing while holding key locks inverts the store's lock
                    // order (writer lock, then stripes) and deadlocks concurrent writers. The batch commit in
                    // OnRequestsParsed saves the write before the reply goes out.
                    _StringHandler.HandleSetCommand(args, replies);
                    return true;

                case "DEL":
                    long deleted = 0;
                    for (int i = 1; i < args.Count; i++)
                    {
                        if (_Storage.TryRemove(args.String(i), out _)) deleted++;
                    }
                    replies.AppendInteger(deleted);
                    return true;

                case "EXISTS":
                    long existing = 0;
                    for (int i = 1; i < args.Count; i++)
                    {
                        if (Exists(args.String(i))) existing++;
                    }
                    replies.AppendInteger(existing);
                    return true;

                case "KEYS":
                    string[] keys = Keys(args.Count > 1 ? args.String(1) : "*");
                    replies.AppendArrayHeader(keys.Length);
                    foreach (string key in keys) RespReplies.Bulk(replies, key);
                    return true;

                case "FLUSHDB":
                    _Storage.Clear();
                    RespReplies.Status(replies, "OK");
                    return true;

                case "FLUSHALL":
                    _Router.ClearAll();
                    RespReplies.Status(replies, "OK");
                    return true;

                case "RANDOMKEY":
                    string? randomKey = _Storage.RandomKey();
                    if (randomKey != null) RespReplies.Bulk(replies, randomKey);
                    else replies.AppendNull();
                    return true;

                case "QUIT":
                    RespReplies.Status(replies, "OK");
                    if (activityInfo != null) activityInfo.CloseAfterReplies = true;
                    return true;

                case "SCAN": HandleScanCommand(args, replies); return true;

                case "AUTH": _ConnectionHandler.HandleAuthCommand(args, clientGuid, replies); return true;
                case "HELLO": _ConnectionHandler.HandleHelloCommand(args, clientGuid, replies); return true;
                case "CLIENT": _ConnectionHandler.HandleClientCommand(args, clientGuid, replies); return true;
                case "SELECT": _ConnectionHandler.HandleSelectCommand(args, clientGuid, replies); return true;
                case "RESET": _ConnectionHandler.HandleResetCommand(clientGuid, replies); return true;

                case "INFO": _ServerInfoHandler.HandleInfoCommand(args, replies); return true;
                case "DBSIZE": _ServerInfoHandler.HandleDbsizeCommand(args, replies); return true;

                case "CONFIG": _ServerHandler.HandleConfigCommand(args, replies); return true;
                case "SENTINEL": _ServerHandler.HandleSentinelCommand(args, replies); return true;
                case "CLUSTER": _ServerHandler.HandleClusterCommand(args, replies); return true;
                case "SUBSCRIBE": _ServerHandler.HandleSubscribeCommand(args, clientGuid, replies); return true;
                case "UNSUBSCRIBE": _ServerHandler.HandleUnsubscribeCommand(args, clientGuid, replies); return true;
                case "PUBLISH": _ServerHandler.HandlePublishCommand(args, replies); return true;
                case "COMMAND": _ServerHandler.HandleCommandCommand(args, replies); return true;
                case "ROLE": _ServerHandler.HandleRoleCommand(args, replies); return true;
                case "TIME": _ServerHandler.HandleTimeCommand(args, replies); return true;
                case "MEMORY": _ServerHandler.HandleMemoryCommand(args, replies); return true;
                case "MODULE": _ServerHandler.HandleModuleCommand(args, replies); return true;
                case "LATENCY": _ServerHandler.HandleLatencyCommand(args, replies); return true;

                case "ACL": _AclHandler.HandleAclCommand(args, activityInfo?.User, replies); return true;

                case "TYPE": _KeyHandler.HandleTypeCommand(args, replies); return true;
                case "TTL": _KeyHandler.HandleTtlCommand(args, replies); return true;
                case "EXPIRE": _KeyHandler.HandleExpireCommand(args, replies); return true;
                case "PERSIST": _KeyHandler.HandlePersistCommand(args, replies); return true;

                case "MGET": _StringHandler.HandleMgetCommand(args, replies); return true;
                case "MSET": _StringHandler.HandleMsetCommand(args, replies); return true;
                case "INCR": _StringHandler.HandleIncrCommand(args, replies); return true;
                case "INCRBY": _StringHandler.HandleIncrByCommand(args, replies); return true;
                case "DECR": _StringHandler.HandleDecrCommand(args, replies); return true;
                case "INCRBYFLOAT": _StringHandler.HandleIncrByFloatCommand(args, replies); return true;
                case "STRLEN": _StringHandler.HandleStrlenCommand(args, replies); return true;
                case "GETRANGE": _StringHandler.HandleGetrangeCommand(args, replies); return true;
                case "APPEND": _StringHandler.HandleAppendCommand(args, replies); return true;
                case "SETRANGE": _StringHandler.HandleSetrangeCommand(args, replies); return true;

                case "HSET": _HashHandler.HandleHsetCommand(args, replies); return true;
                case "HMSET": _HashHandler.HandleHmsetCommand(args, replies); return true;
                case "HGET": _HashHandler.HandleHgetCommand(args, replies); return true;
                case "HGETALL": _HashHandler.HandleHgetallCommand(args, replies); return true;
                case "HDEL": _HashHandler.HandleHdelCommand(args, replies); return true;
                case "HLEN": _HashHandler.HandleHlenCommand(args, replies); return true;
                case "HSCAN": _HashHandler.HandleHscanCommand(args, replies); return true;
                case "HEXISTS": _HashHandler.HandleHexistsCommand(args, replies); return true;

                case "RPUSH": _ListHandler.HandleRpushCommand(args, replies); return true;
                case "LPUSH": _ListHandler.HandleLpushCommand(args, replies); return true;
                case "RPOP": _ListHandler.HandleRpopCommand(args, replies); return true;
                case "LPOP": _ListHandler.HandleLpopCommand(args, replies); return true;
                case "LRANGE": _ListHandler.HandleLrangeCommand(args, replies); return true;
                case "LLEN": _ListHandler.HandleLlenCommand(args, replies); return true;

                case "SADD": _SetHandler.HandleSaddCommand(args, replies); return true;
                case "SREM": _SetHandler.HandleSremCommand(args, replies); return true;
                case "SMEMBERS": _SetHandler.HandleSmembersCommand(args, replies); return true;
                case "SISMEMBER": _SetHandler.HandleSismemberCommand(args, replies); return true;
                case "SCARD": _SetHandler.HandleScardCommand(args, replies); return true;
                case "SPOP": _SetHandler.HandleSpopCommand(args, replies); return true;
                case "SRANDMEMBER": _SetHandler.HandleSrandmemberCommand(args, replies); return true;

                case "ZADD": _SortedSetHandler.HandleZaddCommand(args, replies); return true;
                case "ZREM": _SortedSetHandler.HandleZremCommand(args, replies); return true;
                case "ZSCORE": _SortedSetHandler.HandleZscoreCommand(args, replies); return true;
                case "ZCARD": _SortedSetHandler.HandleZcardCommand(args, replies); return true;
                case "ZRANGE": _SortedSetHandler.HandleZrangeCommand(args, replies); return true;
                case "ZINCRBY": _SortedSetHandler.HandleZincrbyCommand(args, replies); return true;

                case "JSON.SET": _JsonHandler.HandleJsonSetCommand(args, replies); return true;
                case "JSON.GET": _JsonHandler.HandleJsonGetCommand(args, replies); return true;
                case "JSON.DEL": _JsonHandler.HandleJsonDelCommand(args, replies); return true;

                case "XADD": _StreamHandler.HandleXaddCommand(args, replies); return true;
                case "XRANGE": _StreamHandler.HandleXrangeCommand(args, replies); return true;
                case "XLEN": _StreamHandler.HandleXlenCommand(args, replies); return true;
                case "XDEL": _StreamHandler.HandleXdelCommand(args, replies); return true;
                case "XINFO": _StreamHandler.HandleXinfoCommand(args, replies); return true;

                default:
                    return false;
            }
        }

        // Copies the first bytes of the reply a command wrote (from replyStart) into head, for its telemetry outcome.
        // Without values held by reference the written bytes are contiguous. A reference this command added means
        // the reply carries a large value: not an error and not null, which a bulk marker conveys. Only a command after
        // a large value earlier in the same batch reads through the (segmented) written sequence.
        private static int ReadReplyHead(RespReplyBuffer replies, int replyStart, bool hadReferences, Span<byte> head)
        {
            int available = replies.Length - replyStart;
            if (available <= 0) return 0;
            int length = Math.Min(available, head.Length);

            if (!replies.HasReferences)
            {
                replies.WrittenSpan.Slice(replyStart, length).CopyTo(head);
                return length;
            }

            if (!hadReferences)
            {
                head[0] = (byte)'$';
                return 1;
            }

            System.Buffers.BuffersExtensions.CopyTo(replies.WrittenSequence.Slice(replyStart, length), head);
            return length;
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
        // 128 characters in all. Only the bytes shown are decoded.
        private static string UnknownCommandReply(CommandArguments args)
        {
            string name = Latin1Prefix(args.Span(0), 128);
            StringBuilder text = new StringBuilder();
            for (int i = 1; i < args.Count && text.Length < 128; i++)
            {
                int room = 128 - text.Length;
                text.Append('\'').Append(Latin1Prefix(args.Span(i), room)).Append("' ");
            }

            string suffix = args.Count > 1 ? ", with args beginning with: " + Sanitize(text.ToString()) : "";
            return "-ERR unknown command '" + Sanitize(name) + "'" + suffix + "\r\n";
        }

        private static string Latin1Prefix(ReadOnlySpan<byte> bytes, int maxLength)
        {
            return Encoding.Latin1.GetString(bytes.Length > maxLength ? bytes.Slice(0, maxLength) : bytes);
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

        private static List<string> KeysOf(CommandInfo? info, CommandArguments args)
        {
            List<string> keys = new List<string>(2);
            info?.AddKeys(args, keys);
            return keys;
        }

        // Redis's order: unknown command and wrong arity first (the switch reports unknown commands), then
        // authentication, then command permission, then key permission.
        private static string? CheckAccess(CommandInfo? info, CommandArguments args, List<string> keys, ClientInfo? client)
        {
            // A connection with no state (it should not happen) is treated as unauthenticated.
            AclUser? user = client?.User;

            // Fail closed: a command without a table entry is unknown, as it is to Redis, so a command added to the
            // dispatch switch without a CommandTable entry can never bypass authentication or permissions.
            if (info == null) return UnknownCommandReply(args);

            if (!info.AcceptsArgumentCount(args.Count))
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

        private void HandleScanCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 2)
            {
                RespReplies.WrongArguments(replies, "scan");
                return;
            }

            if (!ulong.TryParse(args.String(1), out ulong cursor))
            {
                RespReplies.Error(replies, "ERR invalid cursor");
                return;
            }

            string? pattern = null;
            string? type = null;
            int count = 10;
            for (int i = 2; i < args.Count; i++)
            {
                if (i + 1 >= args.Count)
                {
                    RespReplies.Error(replies, RespReplies.SyntaxError);
                    return;
                }

                if (args.Is(i, "MATCH"))
                {
                    pattern = args.String(++i);
                }
                else if (args.Is(i, "COUNT"))
                {
                    if (!args.TryGetInt32(++i, out count))
                    {
                        RespReplies.Error(replies, RespReplies.NotInteger);
                        return;
                    }

                    if (count < 1)
                    {
                        RespReplies.Error(replies, RespReplies.SyntaxError);
                        return;
                    }
                }
                else if (args.Is(i, "TYPE"))
                {
                    type = args.String(++i).ToLowerInvariant();
                }
                else
                {
                    RespReplies.Error(replies, RespReplies.SyntaxError);
                    return;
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

            RespReplies.ScanHeader(replies, page.NextCursor, keys.Count);
            foreach (string key in keys) RespReplies.Bulk(replies, key);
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

        #endregion

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}