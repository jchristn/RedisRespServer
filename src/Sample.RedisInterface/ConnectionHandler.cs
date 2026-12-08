namespace Sample.RedisInterface
{
    using System;
    using System.Collections.Concurrent;
    using System.Text;
    using RedisResp;

    /// <summary>
    /// Handles Redis connection commands including AUTH, HELLO, SELECT, and the CLIENT subcommands.
    /// </summary>
    public class ConnectionHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly RespInterface _RespInterface;
        private readonly ConcurrentDictionary<Guid, ClientInfo> _ClientInfos;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ConnectionHandler"/> class.
        /// </summary>
        /// <param name="respInterface">The RESP interface, used for authentication and connection management.</param>
        /// <param name="clientInfos">The per-client connection state, keyed by client GUID.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public ConnectionHandler(RespInterface respInterface, ConcurrentDictionary<Guid, ClientInfo> clientInfos)
        {
            _RespInterface = respInterface ?? throw new ArgumentNullException(nameof(respInterface));
            _ClientInfos = clientInfos ?? throw new ArgumentNullException(nameof(clientInfos));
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
                if (_RespInterface.Authenticate != null)
                {
                    bool authResult = _RespInterface.Authenticate(null, password);
                    if (authResult)
                    {
                        Console.WriteLine($"Executed: AUTH [password] -> OK (authenticated)");
                        return "+OK\r\n";
                    }
                    else
                    {
                        Console.WriteLine($"Executed: AUTH [password] -> WRONGPASS (authentication failed)");
                        return "-WRONGPASS invalid username-password pair\r\n";
                    }
                }
                else
                {
                    Console.WriteLine($"Executed: AUTH [password] -> OK (no authentication required)");
                    return "+OK\r\n";
                }
            }
            else if (commandArgs.Length == 3)
            {
                // AUTH username password
                string username = commandArgs[1];
                string password = commandArgs[2];
                
                // Use RespInterface.Authenticate if set, otherwise allow by default
                if (_RespInterface.Authenticate != null)
                {
                    bool authResult = _RespInterface.Authenticate(username, password);
                    if (authResult)
                    {
                        Console.WriteLine($"Executed: AUTH {username} [password] -> OK (authenticated)");
                        return "+OK\r\n";
                    }
                    else
                    {
                        Console.WriteLine($"Executed: AUTH {username} [password] -> WRONGPASS (authentication failed)");
                        return "-WRONGPASS invalid username-password pair\r\n";
                    }
                }
                else
                {
                    Console.WriteLine($"Executed: AUTH {username} [password] -> OK (no authentication required)");
                    return "+OK\r\n";
                }
            }
            else
            {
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
                    
                    if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo? clientInfo))
                    {
                        clientInfo.Name = commandArgs[2];
                        
                        // Also set the name in the RespListener's ClientInfo if available
                        RedisResp.ClientInfo respClientInfo = _RespInterface.Listener.RetrieveClientByGuid(clientGuid);
                        if (respClientInfo != null)
                        {
                            respClientInfo.Name = commandArgs[2];
                        }
                        
                        Console.WriteLine($"Executed: CLIENT SETNAME {commandArgs[2]} -> OK");
                        return "+OK\r\n";
                    }
                    return "-ERR client not found\r\n";

                case "SETINFO":
                    if (commandArgs.Length < 4)
                    {
                        return "-ERR wrong number of arguments for 'client setinfo' command\r\n";
                    }
                    
                    if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo? info))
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
                        
                        Console.WriteLine($"Executed: CLIENT SETINFO {commandArgs[2]} {commandArgs[3]} -> OK");
                        return "+OK\r\n";
                    }
                    return "-ERR client not found\r\n";

                case "ID":
                    if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo? idInfo))
                    {
                        Console.WriteLine($"Executed: CLIENT ID -> {idInfo.ClientId}");
                        return $":{idInfo.ClientId}\r\n";
                    }
                    return "-ERR client not found\r\n";

                default:
                    Console.WriteLine($"Unknown CLIENT subcommand: {subCommand}");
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
            if (_ClientInfos.TryGetValue(clientGuid, out ClientInfo? clientInfo))
            {
                clientInfo.RespVersion = (RespVersionEnum)protocolVersion;
                Console.WriteLine($"Client {clientGuid} negotiated RESP{protocolVersion}");
            }

            Console.WriteLine($"Executed: HELLO -> RESP{protocolVersion} (simplified response)");
            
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
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleSelectCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'select' command\r\n";
            }

            if (!int.TryParse(commandArgs[1], out int databaseIndex) || databaseIndex < 0)
            {
                return "-ERR invalid DB index\r\n";
            }

            // For basic compatibility, only support database 0
            if (databaseIndex == 0)
            {
                Console.WriteLine($"Executed: SELECT {databaseIndex} -> OK");
                return "+OK\r\n";
            }
            else
            {
                Console.WriteLine($"Executed: SELECT {databaseIndex} -> ERR (only database 0 supported)");
                return "-ERR DB index is out of range\r\n";
            }
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
