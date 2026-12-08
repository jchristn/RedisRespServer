namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using RedisResp;
    using Redish.Server.Models;
    using Redish.Server.Storage;
    using Redish.Server.Utilities;
    using SyslogLogging;

    /// <summary>
    /// Handles Redis string commands including MGET, MSET, INCR, INCRBY, INCRBYFLOAT, DECR, STRLEN, and GETRANGE, and owns string reads and writes.
    /// </summary>
    public class StringHandler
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
        /// Initializes a new instance of the <see cref="StringHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The key-value storage.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public StringHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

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
            if (key == null) throw new ArgumentNullException(nameof(key));

            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (redisValue is StringValue stringValue)
                    return stringValue.Data;
            }

            return null;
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
            if (key == null) throw new ArgumentNullException(nameof(key));

            StringValue stringValue = new StringValue(value);
            _Storage.AddOrUpdate(key, stringValue, (k, v) => stringValue);
        }

        /// <summary>
        /// Handles the MGET command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="respVersion">The RESP protocol version negotiated by the client.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleMgetCommand(string[] commandArgs, RespVersionEnum respVersion)
        {
            if (commandArgs.Length < 2)
            {
                return "-ERR wrong number of arguments for 'mget' command\r\n";
            }

            List<string?> values = new List<string?>();
            
            // Get values for all keys
            for (int i = 1; i < commandArgs.Length; i++)
            {
                values.Add(Get(commandArgs[i]));
            }

            // Format response based on RESP version
            StringBuilder response = new StringBuilder();
            if (respVersion == RespVersionEnum.RESP3)
            {
                // RESP3 array format (same as RESP2 but can contain nulls properly)
                response.Append($"*{values.Count}\r\n");
                foreach (string? value in values)
                {
                    if (value == null)
                    {
                        response.Append("_\r\n"); // RESP3 null
                    }
                    else
                    {
                        response.Append($"${value.Length}\r\n{value}\r\n");
                    }
                }
            }
            else
            {
                // RESP2 array format
                response.Append($"*{values.Count}\r\n");
                foreach (string? value in values)
                {
                    if (value == null)
                    {
                        response.Append("$-1\r\n"); // RESP2 null bulk string
                    }
                    else
                    {
                        response.Append($"${value.Length}\r\n{value}\r\n");
                    }
                }
            }

            string keys = string.Join(" ", commandArgs.Skip(1));
            _Logging.Debug(_Header + $"executed: MGET {keys} -> {values.Count} values");
            return response.ToString();
        }

        /// <summary>
        /// Handles the INCRBYFLOAT command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="respVersion">The RESP protocol version negotiated by the client.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleIncrByFloatCommand(string[] commandArgs, RespVersionEnum respVersion)
        {
            if (commandArgs.Length != 3)
            {
                return "-ERR wrong number of arguments for 'incrbyfloat' command\r\n";
            }

            string key = commandArgs[1];
            if (!double.TryParse(commandArgs[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double increment))
            {
                return "-ERR value is not a valid float\r\n";
            }

            // Get current value or default to 0
            string currentValueStr = Get(key);
            double currentValue = 0;
            if (currentValueStr != null && !double.TryParse(currentValueStr, NumberStyles.Float, CultureInfo.InvariantCulture, out currentValue))
            {
                return "-ERR value is not a valid float\r\n";
            }

            // Increment and store
            double newValue = currentValue + increment;
            string newValueStr = newValue.ToString("G17", CultureInfo.InvariantCulture);
            Set(key, newValueStr);

            // Format response based on RESP version
            string response = RespFormatter.FormatDouble(newValue, respVersion);
            _Logging.Debug(_Header + $"executed: INCRBYFLOAT {key} {increment} -> {newValue} (RESP{(int)respVersion})");
            return response;
        }

        /// <summary>
        /// Handles the STRLEN command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleStrlenCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'strlen' command\r\n";
            }

            string key = commandArgs[1];
            string value = Get(key);
            int length = value?.Length ?? 0;

            _Logging.Debug(_Header + $"executed: STRLEN {key} -> {length}");
            return $":{length}\r\n";
        }

        /// <summary>
        /// Handles the GETRANGE command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleGetrangeCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 4)
            {
                return "-ERR wrong number of arguments for 'getrange' command\r\n";
            }

            string key = commandArgs[1];
            if (!int.TryParse(commandArgs[2], out int start) || !int.TryParse(commandArgs[3], out int end))
            {
                return "-ERR value is not an integer or out of range\r\n";
            }

            string value = Get(key) ?? "";
            string result = GetRange(value, start, end);

            _Logging.Debug(_Header + $"executed: GETRANGE {key} {start} {end} -> \"{result}\"");
            return $"${result.Length}\r\n{result}\r\n";
        }

        /// <summary>
        /// Handles the MSET command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleMsetCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 3 || (commandArgs.Length - 1) % 2 != 0)
                return "-ERR wrong number of arguments for 'mset' command\r\n";

            int pairCount = (commandArgs.Length - 1) / 2;
            for (int i = 0; i < pairCount; i++)
            {
                string key = commandArgs[1 + i * 2];
                string value = commandArgs[2 + i * 2];
                Set(key, value);
            }

            _Logging.Debug(_Header + $"executed: MSET -> {pairCount} key-value pairs set");
            return "+OK\r\n";
        }

        /// <summary>
        /// Handles the INCR command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleIncrCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'incr' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue? existingValue))
            {
                if (existingValue is StringValue stringValue)
                {
                    try
                    {
                        long result = stringValue.Increment();
                        _Logging.Debug(_Header + $"executed: INCR {key} -> {result}");
                        return $":{result}\r\n";
                    }
                    catch
                    {
                        return "-ERR value is not an integer or out of range\r\n";
                    }
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                Set(key, "1");
                _Logging.Debug(_Header + $"executed: INCR {key} -> 1 (new key)");
                return ":1\r\n";
            }
        }

        /// <summary>
        /// Handles the INCRBY command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleIncrByCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 3)
                return "-ERR wrong number of arguments for 'incrby' command\r\n";

            string key = commandArgs[1];
            
            if (!long.TryParse(commandArgs[2], out long increment))
                return "-ERR value is not an integer or out of range\r\n";
            
            if (_Storage.TryGetValue(key, out RedisValue? existingValue))
            {
                if (existingValue is StringValue stringValue)
                {
                    try
                    {
                        long result = stringValue.IncrementBy(increment);
                        _Logging.Debug(_Header + $"executed: INCRBY {key} {increment} -> {result}");
                        return $":{result}\r\n";
                    }
                    catch
                    {
                        return "-ERR value is not an integer or out of range\r\n";
                    }
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                Set(key, increment.ToString());
                _Logging.Debug(_Header + $"executed: INCRBY {key} {increment} -> {increment} (new key)");
                return $":{increment}\r\n";
            }
        }

        /// <summary>
        /// Handles the DECR command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleDecrCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'decr' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue? existingValue))
            {
                if (existingValue is StringValue stringValue)
                {
                    try
                    {
                        long result = stringValue.Decrement();
                        _Logging.Debug(_Header + $"executed: DECR {key} -> {result}");
                        return $":{result}\r\n";
                    }
                    catch
                    {
                        return "-ERR value is not an integer or out of range\r\n";
                    }
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                Set(key, "-1");
                _Logging.Debug(_Header + $"executed: DECR {key} -> -1 (new key)");
                return ":-1\r\n";
            }
        }

        #endregion


        #region Private-Methods

        private static string GetRange(string value, int start, int end)
        {
            if (string.IsNullOrEmpty(value))
                return "";

            int len = value.Length;
            
            // Handle negative indices
            if (start < 0) start = len + start;
            if (end < 0) end = len + end;
            
            // Clamp to valid range
            start = Math.Max(0, Math.Min(start, len - 1));
            end = Math.Max(0, Math.Min(end, len - 1));
            
            // If start > end, return empty string
            if (start > end)
                return "";
                
            return value.Substring(start, end - start + 1);
        }

        #endregion

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}
