namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Text;
    using RedisResp;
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
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public ConnectionHandler(LoggingModule logging, RespInterface resp, ConcurrentDictionary<Guid, ClientInfo> clientInfos, ServerSettings settings)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Resp = resp ?? throw new ArgumentNullException(nameof(resp));
            _ClientInfos = clientInfos ?? throw new ArgumentNullException(nameof(clientInfos));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the AUTH command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleAuthCommand(string[] commandArgs)
        {
            // Redis AUTH command can have 1 or 2 arguments:
            // AUTH password (for default user)
            // AUTH username password (for specific user)
            
            if (commandArgs.Length == 2)
            {
                // AUTH password (default user authentication)
                string password = commandArgs[1];
                
                // Use RespInterface.Authenticate if set, otherwise allow by default
                if (_Resp.Authenticate != null)
                {
                    bool authSuccess = _Resp.Authenticate(null, password);
                    RedishInstrumentation.AuthAttempt(authSuccess ? RedishTelemetry.OutcomeSuccess : RedishTelemetry.OutcomeFailure);
                    if (authSuccess)
                    {
                        _Logging.Debug(_Header + $"executed: AUTH [password] -> OK (authenticated)");
                        return "+OK\r\n";
                    }
                    else
                    {
                        _Logging.Debug(_Header + $"executed: AUTH [password] -> WRONGPASS (authentication failed)");
                        return "-WRONGPASS invalid username-password pair\r\n";
                    }
                }
                else
                {
                    RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeNotRequired);
                    _Logging.Debug(_Header + $"executed: AUTH [password] -> OK (no authentication required)");
                    return "+OK\r\n";
                }
            }
            else if (commandArgs.Length == 3)
            {
                // AUTH username password
                string username = commandArgs[1];
                string password = commandArgs[2];
                
                // Use RespInterface.Authenticate if set, otherwise allow by default
                if (_Resp.Authenticate != null)
                {
                    bool authSuccess = _Resp.Authenticate(username, password);
                    RedishInstrumentation.AuthAttempt(authSuccess ? RedishTelemetry.OutcomeSuccess : RedishTelemetry.OutcomeFailure);
                    if (authSuccess)
                    {
                        _Logging.Debug(_Header + $"executed: AUTH {username} [password] -> OK (authenticated)");
                        return "+OK\r\n";
                    }
                    else
                    {
                        _Logging.Debug(_Header + $"executed: AUTH {username} [password] -> WRONGPASS (authentication failed)");
                        return "-WRONGPASS invalid username-password pair\r\n";
                    }
                }
                else
                {
                    RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeNotRequired);
                    _Logging.Debug(_Header + $"executed: AUTH {username} [password] -> OK (no authentication required)");
                    return "+OK\r\n";
                }
            }
            else
            {
                RedishInstrumentation.AuthAttempt(RedishTelemetry.OutcomeInvalidArguments);
                return "-ERR wrong number of arguments for 'auth' command\r\n";
            }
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
            // For basic compatibility, support HELLO without authentication
            
            int protocolVersion = 2; // Default to RESP2
            
            if (commandArgs.Length > 1 && int.TryParse(commandArgs[1], out int requestedVersion))
            {
                if (requestedVersion == 3)
                {
                    protocolVersion = 3;
                }
                else if (requestedVersion != 2)
                {
                    return "-NOPROTO unsupported protocol version\r\n";
                }
            }

            // Update client info with negotiated RESP version
            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo clientInfo))
            {
                clientInfo.RespVersion = (RespVersionEnum)protocolVersion;
                _Logging.Debug(_Header + $"client {clientGuid} negotiated RESP{protocolVersion}");
            }

            _Logging.Debug(_Header + $"executed: HELLO -> RESP{protocolVersion} (simplified response)");
            
            // Return response format based on negotiated protocol version
            if (protocolVersion == 3)
            {
                // RESP3 format using Map type (% prefix)
                StringBuilder response = new StringBuilder();
                response.Append("%7\r\n"); // 7 key-value pairs in map format
                response.Append("$6\r\nserver\r\n$5\r\nredis\r\n");
                response.Append("$7\r\nversion\r\n$5\r\n7.0.0\r\n");
                response.Append("$5\r\nproto\r\n:").Append(protocolVersion).Append("\r\n");
                response.Append("$2\r\nid\r\n:1\r\n");
                response.Append("$4\r\nmode\r\n$10\r\nstandalone\r\n");
                response.Append("$4\r\nrole\r\n$6\r\nmaster\r\n");
                response.Append("$7\r\nmodules\r\n*0\r\n");
                return response.ToString();
            }
            else
            {
                // RESP2 format using Array type (* prefix) - existing format
                StringBuilder response = new StringBuilder();
                response.Append("*14\r\n"); // 7 key-value pairs
                response.Append("$6\r\nserver\r\n$5\r\nredis\r\n");
                response.Append("$7\r\nversion\r\n$5\r\n7.0.0\r\n");
                response.Append("$5\r\nproto\r\n:").Append(protocolVersion).Append("\r\n");
                response.Append("$2\r\nid\r\n:1\r\n");
                response.Append("$4\r\nmode\r\n$10\r\nstandalone\r\n");
                response.Append("$4\r\nrole\r\n$6\r\nmaster\r\n");
                response.Append("$7\r\nmodules\r\n*0\r\n");
                return response.ToString();
            }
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
