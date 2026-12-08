namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;

    /// <summary>
    /// Handles inline commands that arrive as a bulk string instead of a RESP array.
    /// </summary>
    public class InlineCommandHandler
    {
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning disable CS8602 // Dereference of a possibly null reference.

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly LoggingModule _Logging;
        private readonly RedishServer _Server;
        private readonly string _Header = "[RedishServer] "; // matches the server so log output is unchanged

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="InlineCommandHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="server">The server whose key-value operations inline commands invoke.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public InlineCommandHandler(LoggingModule logging, RedishServer server)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Server = server ?? throw new ArgumentNullException(nameof(server));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles an inline (non-array) command by applying it to the server; inline commands produce no reply.
        /// </summary>
        /// <param name="commandData">The raw command text received from the client.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A task that completes when the command has been applied.</returns>
        public async Task HandleSimpleCommand(string commandData, CancellationToken cancellationToken = default)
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
                        _Logging.Debug(_Header + "executed: PING -> PONG");
                        break;
                        
                    case "GET":
                        if (commandParts.Count > 1)
                        {
                            string? value = _Server.Get(commandParts[1]);
                            _Logging.Debug(_Header + $"executed: GET {commandParts[1]} -> {value ?? "(null)"}");
                        }
                        break;
                        
                    case "SET":
                        if (commandParts.Count > 2)
                        {
                            _Server.Set(commandParts[1], commandParts[2]);
                            _Logging.Debug(_Header + $"executed: SET {commandParts[1]} {commandParts[2]} -> OK");
                        }
                        break;
                        
                    case "DEL":
                        if (commandParts.Count > 1)
                        {
                            bool deleted = _Server.Delete(commandParts[1]);
                            _Logging.Debug(_Header + $"executed: DEL {commandParts[1]} -> {(deleted ? 1 : 0)}");
                        }
                        break;
                        
                    case "EXISTS":
                        if (commandParts.Count > 1)
                        {
                            bool exists = _Server.Exists(commandParts[1]);
                            _Logging.Debug(_Header + $"executed: EXISTS {commandParts[1]} -> {(exists ? 1 : 0)}");
                        }
                        break;
                        
                    case "KEYS":
                        string pattern = commandParts.Count > 1 ? commandParts[1] : "*";
                        string[] keys = _Server.Keys(pattern);
                        _Logging.Debug(_Header + $"executed: KEYS {pattern} -> [{string.Join(", ", keys)}]");
                        break;
                        
                    case "FLUSHDB":
                        _Server.FlushDatabase();
                        _Logging.Debug(_Header + "executed: FLUSHDB -> OK");
                        break;
                        
                    default:
                        _Logging.Debug(_Header + $"unknown command: {command}");
                        break;
                }
            }
            catch (Exception ex)
            {
                _Logging.Debug(_Header + $"error processing command:{Environment.NewLine}{ex.ToString()}");
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        #endregion


        #region Private-Methods

        #endregion

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}
