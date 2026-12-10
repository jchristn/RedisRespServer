namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Text;
    using RedisResp;
    using Redish.Server.Security;
    using Redish.Server.Settings;
    using Redish.Server.Telemetry;
    using SyslogLogging;

    using ClientInfo = Models.ClientInfo;

    /// <summary>
    /// Handles Redis connection commands including AUTH, HELLO, SELECT, and the CLIENT subcommands.
    /// </summary>
    public class ConnectionHandler
    {
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning disable CS8602 // Dereference of a possibly null reference.

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly LoggingModule _Logging;
        private readonly RespInterface _Resp;
        private readonly ConcurrentDictionary<Guid, ClientInfo> _ClientInfos;
        private readonly ServerSettings _Settings;
        private readonly AclUserStore _Users;
        private readonly string _Header = "[RedishServer] "; // matches the server so log output is unchanged

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ConnectionHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="resp">The RESP interface, used for authentication and connection management.</param>
        /// <param name="clientInfos">The per-client connection state, keyed by client GUID.</param>
        /// <param name="settings">The server settings.</param>
        /// <param name="users">The configured users.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public ConnectionHandler(LoggingModule logging, RespInterface resp, ConcurrentDictionary<Guid, ClientInfo> clientInfos, ServerSettings settings, AclUserStore users)
        {
            _Users = users ?? throw new ArgumentNullException(nameof(users));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Resp = resp ?? throw new ArgumentNullException(nameof(resp));
            _ClientInfos = clientInfos ?? throw new ArgumentNullException(nameof(clientInfos));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the AUTH command, with Redis semantics: <c>AUTH &lt;password&gt;</c> authenticates as <c>default</c>,
        /// <c>AUTH &lt;user&gt; &lt;password&gt;</c> as the named user.
        /// </summary>
        /// <remarks>
        /// When <see cref="RespInterface.Authenticate"/> is set (an embedding host's callback), it decides whether the
        /// password is right instead of the configured passwords; a user it approves that is not configured gets every
        /// permission.
        /// </remarks>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="clientGuid">The GUID of the client that issued the command.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleAuthCommand(string[] commandArgs, Guid clientGuid)
        {
            if (commandArgs.Length < 2)
            {
                RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeInvalidArguments);
                return "-ERR wrong number of arguments for 'auth' command\r\n";
            }

            if (commandArgs.Length > 3)
            {
                RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeInvalidArguments);
                return "-ERR syntax error\r\n";
            }

            string? username = commandArgs.Length == 3 ? commandArgs[1] : null;
            string password = commandArgs[commandArgs.Length - 1];

            if (username == null && _Resp.Authenticate == null
                && _Users.TryGet("default", out AclUser? defaultUser) && defaultUser != null && defaultUser.Enabled && defaultUser.NoPass)
            {
                RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeNotRequired);
                _Logging.Debug(_Header + "executed: AUTH [password] -> ERR (no password configured for default)");
                return "-ERR AUTH <password> called without any password configured for the default user. Are you sure your configuration is correct?\r\n";
            }

            AclUser? user = Authenticate(username ?? "default", password);
            if (user == null)
            {
                RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeFailure);
                _Logging.Debug(_Header + "executed: AUTH -> WRONGPASS");
                return "-WRONGPASS invalid username-password pair or user is disabled.\r\n";
            }

            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo clientInfo)) clientInfo.User = user;
            RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeSuccess);
            _Logging.Debug(_Header + "executed: AUTH -> OK (" + user.Name + ")");
            return "+OK\r\n";
        }

        /// <summary>
        /// Handles the RESET command: authenticates the connection as it was when it connected (unauthenticated when
        /// <c>default</c> needs a password), and resets its database, protocol, and name.
        /// </summary>
        /// <param name="clientGuid">The GUID of the client that issued the command.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleResetCommand(Guid clientGuid)
        {
            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo clientInfo))
            {
                clientInfo.User = _Users.InitialUser;
                clientInfo.SelectedDatabase = 0;
                clientInfo.RespVersion = RespVersionEnum.RESP2;
                clientInfo.Name = null;
            }

            return "+RESET\r\n";
        }

        /// <summary>
        /// Handles the CLIENT command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="clientGuid">The GUID of the client that issued the command.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleClientCommand(string[] commandArgs, Guid clientGuid)
        {
            if (commandArgs.Length < 2)
            {
                return "-ERR wrong number of arguments for 'client' command\r\n";
            }

            string subCommand = commandArgs[1].ToUpperInvariant();
            switch (subCommand)
            {
                case "SETNAME":
                    if (commandArgs.Length < 3)
                    {
                        return "-ERR wrong number of arguments for 'client setname' command\r\n";
                    }
                    
                    if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo clientInfo))
                    {
                        clientInfo.Name = commandArgs[2];
                        
                        // Also set the name in the RespListener's ClientInfo if available
                        RedisResp.ClientInfo respClientInfo = _Resp.Listener.RetrieveClientByGuid(clientGuid);
                        if (respClientInfo != null)
                        {
                            respClientInfo.Name = commandArgs[2];
                        }
                        
                        _Logging.Debug(_Header + $"executed: CLIENT SETNAME {commandArgs[2]} -> OK");
                        return "+OK\r\n";
                    }
                    return "-ERR client not found\r\n";

                case "SETINFO":
                    if (commandArgs.Length < 4)
                    {
                        return "-ERR wrong number of arguments for 'client setinfo' command\r\n";
                    }
                    
                    if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo info))
                    {
                        string infoType = commandArgs[2].ToLowerInvariant();
                        string infoValue = commandArgs[3];
                        
                        switch (infoType)
                        {
                            case "lib-name":
                                info.LibraryName = infoValue;
                                break;
                            case "lib-ver":
                                info.LibraryVersion = infoValue;
                                break;
                        }
                        
                        _Logging.Debug(_Header + $"executed: CLIENT SETINFO {commandArgs[2]} {commandArgs[3]} -> OK");
                        return "+OK\r\n";
                    }
                    return "-ERR client not found\r\n";

                case "ID":
                    if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo idInfo))
                    {
                        _Logging.Debug(_Header + $"executed: CLIENT ID -> {idInfo.ClientId}");
                        return $":{idInfo.ClientId}\r\n";
                    }
                    return "-ERR client not found\r\n";

                case "GETNAME":
                    if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo nameInfo))
                    {
                        if (string.IsNullOrEmpty(nameInfo.Name))
                        {
                            _Logging.Debug(_Header + "executed: CLIENT GETNAME -> (nil)");
                            return "$-1\r\n";
                        }
                        _Logging.Debug(_Header + $"executed: CLIENT GETNAME -> {nameInfo.Name}");
                        return $"${nameInfo.Name.Length}\r\n{nameInfo.Name}\r\n";
                    }
                    return "-ERR client not found\r\n";

                case "LIST":
                    return HandleClientListCommand();

                case "KILL":
                    return HandleClientKillCommand(commandArgs, clientGuid);

                case "INFO":
                    return HandleClientInfoCommand(clientGuid);

                default:
                    _Logging.Warn(_Header + $"unknown CLIENT subcommand: {subCommand}");
                    return $"-ERR unknown subcommand '{subCommand}'\r\n";
            }
        }

        /// <summary>
        /// Handles the HELLO command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="clientGuid">The GUID of the client that issued the command.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHelloCommand(string[] commandArgs, Guid clientGuid)
        {
            // HELLO [protover [AUTH username password] [SETNAME clientname]]
            _ClientInfos.TryGetValue(clientGuid, out ClientInfo clientInfo);
            int protocolVersion = clientInfo != null && clientInfo.RespVersion == RespVersionEnum.RESP3 ? 3 : 2;

            if (commandArgs.Length > 1)
            {
                if (!int.TryParse(commandArgs[1], out int requested) || requested < 0)
                {
                    return "-ERR Protocol version is not an integer or out of range\r\n";
                }

                if (requested != 2 && requested != 3) return "-NOPROTO unsupported protocol version\r\n";
                protocolVersion = requested;
            }

            string? authUser = null;
            string? authPassword = null;
            string? setName = null;
            for (int i = 2; i < commandArgs.Length; i++)
            {
                string option = commandArgs[i].ToUpperInvariant();
                if (option == "AUTH" && i + 2 < commandArgs.Length)
                {
                    authUser = commandArgs[i + 1];
                    authPassword = commandArgs[i + 2];
                    i += 2;
                }
                else if (option == "SETNAME" && i + 1 < commandArgs.Length)
                {
                    setName = commandArgs[i + 1];
                    i += 1;
                }
                else
                {
                    return "-ERR Syntax error in HELLO option '" + commandArgs[i] + "'\r\n";
                }
            }

            if (setName != null && !IsValidClientName(setName))
            {
                return "-ERR Client names cannot contain spaces, newlines or special characters.\r\n";
            }

            if (authUser != null)
            {
                AclUser? user = Authenticate(authUser, authPassword ?? "");
                if (user == null)
                {
                    RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeFailure);
                    return "-WRONGPASS invalid username-password pair or user is disabled.\r\n";
                }

                RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeSuccess);
                if (clientInfo != null) clientInfo.User = user;
            }
            else if (clientInfo != null && clientInfo.User == null)
            {
                return "-NOAUTH HELLO must be called with the client already authenticated, otherwise the HELLO <proto> AUTH <user> <pass> option can be used to authenticate the client and select the RESP protocol version at the same time\r\n";
            }

            if (clientInfo != null)
            {
                clientInfo.RespVersion = (RespVersionEnum)protocolVersion;
                if (setName != null) clientInfo.Name = setName;
            }

            _Logging.Debug(_Header + $"executed: HELLO -> RESP{protocolVersion}");

            string version = _Settings.RedisCompatibilityVersion ?? "7.0.0";
            long id = clientInfo?.ClientId ?? 0;
            StringBuilder response = new StringBuilder();
            response.Append(protocolVersion == 3 ? "%7\r\n" : "*14\r\n");
            response.Append("$6\r\nserver\r\n$5\r\nredis\r\n");
            response.Append("$7\r\nversion\r\n$").Append(version.Length).Append("\r\n").Append(version).Append("\r\n");
            response.Append("$5\r\nproto\r\n:").Append(protocolVersion).Append("\r\n");
            response.Append("$2\r\nid\r\n:").Append(id).Append("\r\n");
            response.Append("$4\r\nmode\r\n$10\r\nstandalone\r\n");
            response.Append("$4\r\nrole\r\n$6\r\nmaster\r\n");
            response.Append("$7\r\nmodules\r\n*0\r\n");
            return response.ToString();
        }

        /// <summary>
        /// Handles the SELECT command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="clientGuid">The GUID of the client that issued the command.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleSelectCommand(string[] commandArgs, Guid clientGuid)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'select' command\r\n";
            }

            if (!int.TryParse(commandArgs[1], out int databaseIndex) || databaseIndex < 0)
            {
                return "-ERR invalid DB index\r\n";
            }

            // Check if the database index is within the configured range
            if (databaseIndex >= _Settings.DatabaseCount)
            {
                _Logging.Debug(_Header + $"executed: SELECT {databaseIndex} -> ERR (out of range, max: {_Settings.DatabaseCount - 1})");
                return "-ERR DB index is out of range\r\n";
            }

            // Track the selected database for this client
            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo clientInfo))
            {
                clientInfo.SelectedDatabase = databaseIndex;
            }

            _Logging.Debug(_Header + $"executed: SELECT {databaseIndex} -> OK");
            return "+OK\r\n";
        }

        #endregion


        #region Private-Methods

        private AclUser? Authenticate(string username, string password)
        {
            if (_Resp.Authenticate == null) return _Users.Authenticate(username, password);

            // An embedding host's callback decides; null user name means the default user, as before.
            bool approved = _Resp.Authenticate(username == "default" ? null : username, password);
            if (!approved) return null;
            if (_Users.TryGet(username, out AclUser? configured) && configured != null) return configured.Enabled ? configured : null;
            return new AclUser(username, true, true, new List<string>(), new List<string> { "+@all" }, new List<string> { "*" });
        }

        private static bool IsValidClientName(string name)
        {
            foreach (char c in name)
            {
                if (c < '!' || c > '~') return false;
            }

            return true;
        }

        // CLIENT KILL ip:port (old form: +OK or an error), or CLIENT KILL <filter> <value> ... (new form: the number of
        // clients closed). Filters: ID, ADDR, USER, MAXAGE, SKIPME (default yes). A client that kills itself is closed
        // once its replies are written.
        private string HandleClientKillCommand(string[] commandArgs, Guid clientGuid)
        {
            if (commandArgs.Length == 3)
            {
                string address = commandArgs[2];
                foreach (KeyValuePair<Guid, ClientInfo> kvp in _ClientInfos)
                {
                    if (!string.Equals(AddressOf(kvp.Key), address, StringComparison.Ordinal)) continue;
                    KillClient(kvp.Key, kvp.Value, clientGuid);
                    _Logging.Debug(_Header + $"executed: CLIENT KILL {address} -> OK");
                    return "+OK\r\n";
                }

                return "-ERR No such client\r\n";
            }

            if ((commandArgs.Length - 2) % 2 != 0) return "-ERR syntax error\r\n";

            long? id = null;
            string? addr = null;
            string? user = null;
            long? maxAge = null;
            bool skipMe = true;
            for (int i = 2; i < commandArgs.Length; i += 2)
            {
                string filter = commandArgs[i].ToUpperInvariant();
                string value = commandArgs[i + 1];
                switch (filter)
                {
                    case "ID":
                        if (!long.TryParse(value, out long parsedId) || parsedId <= 0) return "-ERR client-id should be greater than 0\r\n";
                        id = parsedId;
                        break;
                    case "ADDR":
                        addr = value;
                        break;
                    case "USER":
                        user = value;
                        break;
                    case "MAXAGE":
                        if (!long.TryParse(value, out long parsedAge)) return "-ERR value is not an integer or out of range\r\n";
                        maxAge = parsedAge;
                        break;
                    case "SKIPME":
                        string yesNo = value.ToLowerInvariant();
                        if (yesNo != "yes" && yesNo != "no") return "-ERR syntax error\r\n";
                        skipMe = yesNo == "yes";
                        break;
                    default:
                        return "-ERR syntax error\r\n";
                }
            }

            int killed = 0;
            foreach (KeyValuePair<Guid, ClientInfo> kvp in _ClientInfos)
            {
                ClientInfo candidate = kvp.Value;
                if (skipMe && kvp.Key == clientGuid) continue;
                if (id != null && candidate.ClientId != id.Value) continue;
                if (addr != null && !string.Equals(AddressOf(kvp.Key), addr, StringComparison.Ordinal)) continue;
                if (user != null && !string.Equals(candidate.User?.Name ?? "default", user, StringComparison.Ordinal)) continue;
                if (maxAge != null && (long)(DateTime.UtcNow - candidate.ConnectedAt).TotalSeconds < maxAge.Value) continue;
                KillClient(kvp.Key, candidate, clientGuid);
                killed++;
            }

            _Logging.Debug(_Header + $"executed: CLIENT KILL -> {killed}");
            return $":{killed}\r\n";
        }

        private void KillClient(Guid target, ClientInfo info, Guid caller)
        {
            if (target == caller)
            {
                info.CloseAfterReplies = true;
                return;
            }

            _Resp.Listener.DisconnectClientByGuid(target, "client kill");
        }

        private string AddressOf(Guid clientGuid)
        {
            RedisResp.ClientInfo? respClientInfo = _Resp.Listener.RetrieveClientByGuid(clientGuid);
            return respClientInfo?.RemoteEndPoint?.ToString() ?? "unknown:0";
        }

        private string HandleClientListCommand()
        {
            StringBuilder sb = new System.Text.StringBuilder();

            foreach (KeyValuePair<Guid, ClientInfo> kvp in _ClientInfos)
            {
                Guid guid = kvp.Key;
                ClientInfo clientInfo = kvp.Value;

                // Try to get additional connection info from RespListener
                RedisResp.ClientInfo? respClientInfo = _Resp.Listener.RetrieveClientByGuid(guid);
                string addr = respClientInfo?.RemoteEndPoint?.ToString() ?? "unknown:0";

                // Calculate age and idle time in seconds
                long age = (long)(DateTime.UtcNow - clientInfo.ConnectedAt).TotalSeconds;
                long idle = (long)(DateTime.UtcNow - clientInfo.LastActivityUtc).TotalSeconds;

                // Build the client info line in Redis format
                // Format: id=<id> addr=<addr> name=<name> age=<age> idle=<idle> flags=<flags> db=<db> sub=<sub> psub=<psub> ...
                sb.Append($"id={clientInfo.ClientId} ");
                sb.Append($"addr={addr} ");
                sb.Append($"name={clientInfo.Name ?? ""} ");
                sb.Append($"age={age} ");
                sb.Append($"idle={idle} ");
                sb.Append($"flags=N ");  // N = normal
                sb.Append($"db={clientInfo.SelectedDatabase} ");
                sb.Append($"sub=0 ");
                sb.Append($"psub=0 ");
                sb.Append($"multi=-1 ");
                sb.Append($"resp={GetRespVersionNumber(clientInfo.RespVersion)} ");
                if (!string.IsNullOrEmpty(clientInfo.LibraryName))
                {
                    sb.Append($"lib-name={clientInfo.LibraryName} ");
                }
                if (!string.IsNullOrEmpty(clientInfo.LibraryVersion))
                {
                    sb.Append($"lib-ver={clientInfo.LibraryVersion} ");
                }
                if (!string.IsNullOrEmpty(clientInfo.LastCommand))
                {
                    sb.Append($"cmd={clientInfo.LastCommand} ");
                }
                sb.Append($"user={clientInfo.User?.Name ?? "default"} ");
                sb.Append('\n');
            }

            string result = sb.ToString().TrimEnd('\n');
            _Logging.Debug(_Header + $"executed: CLIENT LIST -> {_ClientInfos.Count} clients");
            return $"${result.Length}\r\n{result}\r\n";
        }

        private string HandleClientInfoCommand(Guid clientGuid)
        {
            if (!_ClientInfos.TryGetValue(clientGuid, out ClientInfo clientInfo))
            {
                return "-ERR client not found\r\n";
            }

            RedisResp.ClientInfo? respClientInfo = _Resp.Listener.RetrieveClientByGuid(clientGuid);
            string addr = respClientInfo?.RemoteEndPoint?.ToString() ?? "unknown:0";

            long age = (long)(DateTime.UtcNow - clientInfo.ConnectedAt).TotalSeconds;
            long idle = (long)(DateTime.UtcNow - clientInfo.LastActivityUtc).TotalSeconds;

            StringBuilder sb = new System.Text.StringBuilder();
            sb.Append($"id={clientInfo.ClientId} ");
            sb.Append($"addr={addr} ");
            sb.Append($"name={clientInfo.Name ?? ""} ");
            sb.Append($"age={age} ");
            sb.Append($"idle={idle} ");
            sb.Append($"flags=N ");
            sb.Append($"db={clientInfo.SelectedDatabase} ");
            sb.Append($"sub=0 ");
            sb.Append($"psub=0 ");
            sb.Append($"multi=-1 ");
            sb.Append($"resp={GetRespVersionNumber(clientInfo.RespVersion)} ");
            if (!string.IsNullOrEmpty(clientInfo.LibraryName))
            {
                sb.Append($"lib-name={clientInfo.LibraryName} ");
            }
            if (!string.IsNullOrEmpty(clientInfo.LibraryVersion))
            {
                sb.Append($"lib-ver={clientInfo.LibraryVersion} ");
            }
            if (!string.IsNullOrEmpty(clientInfo.LastCommand))
            {
                sb.Append($"cmd={clientInfo.LastCommand} ");
            }
            sb.Append($"user={clientInfo.User?.Name ?? "default"} ");

            string result = sb.ToString().TrimEnd();
            _Logging.Debug(_Header + $"executed: CLIENT INFO -> {result}");
            return $"${result.Length}\r\n{result}\r\n";
        }

        private int GetRespVersionNumber(RespVersionEnum version)
        {
            return version switch
            {
                RespVersionEnum.RESP2 => 2,
                RespVersionEnum.RESP3 => 3,
                _ => 2
            };
        }

        #endregion

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}
