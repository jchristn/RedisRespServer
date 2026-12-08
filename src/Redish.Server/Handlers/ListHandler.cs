namespace Redish.Server.Handlers
{
    using System;
    using System.Linq;
    using RedisResp;
    using Redish.Server.Models;
    using Redish.Server.Storage;
    using SyslogLogging;

    /// <summary>
    /// Handles Redis list commands including RPUSH, LPUSH, RPOP, LPOP, LRANGE, and LLEN.
    /// </summary>
    public class ListHandler
    {
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning disable CS8602 // Dereference of a possibly null reference.

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly LoggingModule _Logging;
        private readonly StorageBase _Storage;
        private readonly string _Header = "[RedishServer] "; // matches the server so log output is unchanged

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ListHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The key-value storage.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public ListHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the RPUSH command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleRpushCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 3)
                return "-ERR wrong number of arguments for 'rpush' command\r\n";

            string key = commandArgs[1];
            string[] values = commandArgs.Skip(2).ToArray();
            
            ListValue listValue;
            if (_Storage.TryGetValue(key, out RedisValue existingValue) && !existingValue.IsExpired)
            {
                if (existingValue is ListValue existing)
                    listValue = existing;
                else
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
            }
            else
            {
                listValue = new ListValue();
                _Storage.AddOrUpdate(key, listValue, (k, v) => listValue);
            }

            int newLength = listValue.RPush(values);
            _Logging.Debug(_Header + $"executed: RPUSH {key} -> {newLength}");
            return $":{newLength}\r\n";
        }

        /// <summary>
        /// Handles the LPUSH command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleLpushCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 3)
                return "-ERR wrong number of arguments for 'lpush' command\r\n";

            string key = commandArgs[1];
            string[] values = commandArgs.Skip(2).ToArray();
            
            ListValue listValue;
            if (_Storage.TryGetValue(key, out RedisValue existingValue) && !existingValue.IsExpired)
            {
                if (existingValue is ListValue existing)
                    listValue = existing;
                else
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
            }
            else
            {
                listValue = new ListValue();
                _Storage.AddOrUpdate(key, listValue, (k, v) => listValue);
            }

            int newLength = listValue.LPush(values);
            _Logging.Debug(_Header + $"executed: LPUSH {key} -> {newLength}");
            return $":{newLength}\r\n";
        }

        /// <summary>
        /// Handles the RPOP command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleRpopCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'rpop' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue value) && !value.IsExpired)
            {
                if (value is ListValue listValue)
                {
                    string? popped = listValue.RPop();
                    if (popped == null)
                    {
                        _Logging.Debug(_Header + $"executed: RPOP {key} -> (nil)");
                        return "$-1\r\n";
                    }
                    _Logging.Debug(_Header + $"executed: RPOP {key} -> {popped}");
                    return $"${popped.Length}\r\n{popped}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                _Logging.Debug(_Header + $"executed: RPOP {key} -> (nil)");
                return "$-1\r\n";
            }
        }

        /// <summary>
        /// Handles the LPOP command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleLpopCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'lpop' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue value) && !value.IsExpired)
            {
                if (value is ListValue listValue)
                {
                    string? popped = listValue.LPop();
                    if (popped == null)
                    {
                        _Logging.Debug(_Header + $"executed: LPOP {key} -> (nil)");
                        return "$-1\r\n";
                    }
                    _Logging.Debug(_Header + $"executed: LPOP {key} -> {popped}");
                    return $"${popped.Length}\r\n{popped}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                _Logging.Debug(_Header + $"executed: LPOP {key} -> (nil)");
                return "$-1\r\n";
            }
        }

        /// <summary>
        /// Handles the LRANGE command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleLrangeCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 4)
                return "-ERR wrong number of arguments for 'lrange' command\r\n";

            string key = commandArgs[1];
            if (!int.TryParse(commandArgs[2], out int start) || !int.TryParse(commandArgs[3], out int stop))
                return "-ERR value is not an integer or out of range\r\n";
            
            if (_Storage.TryGetValue(key, out RedisValue value) && !value.IsExpired)
            {
                if (value is ListValue listValue)
                {
                    string[] range = listValue.LRange(start, stop);
                    System.Text.StringBuilder response = new System.Text.StringBuilder();
                    response.Append($"*{range.Length}\r\n");
                    foreach (string item in range)
                    {
                        response.Append($"${item.Length}\r\n{item}\r\n");
                    }
                    _Logging.Debug(_Header + $"executed: LRANGE {key} {start} {stop} -> {range.Length} elements");
                    return response.ToString();
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                _Logging.Debug(_Header + $"executed: LRANGE {key} {start} {stop} -> empty list");
                return "*0\r\n";
            }
        }

        /// <summary>
        /// Handles the LLEN command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleLlenCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'llen' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue value) && !value.IsExpired)
            {
                if (value is ListValue listValue)
                {
                    int length = listValue.LLen();
                    _Logging.Debug(_Header + $"executed: LLEN {key} -> {length}");
                    return $":{length}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                _Logging.Debug(_Header + $"executed: LLEN {key} -> 0");
                return ":0\r\n";
            }
        }

        #endregion


        #region Private-Methods

        #endregion

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}
