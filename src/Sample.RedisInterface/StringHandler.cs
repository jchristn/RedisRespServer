namespace Sample.RedisInterface
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using RedisResp;

    /// <summary>
    /// Handles Redis string commands including MGET, MSET, INCR, INCRBY, INCRBYFLOAT, DECR, APPEND, STRLEN, and GETRANGE, and owns string reads and writes.
    /// </summary>
    public class StringHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly ConcurrentDictionary<string, RedisValue> _Storage;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="StringHandler"/> class.
        /// </summary>
        /// <param name="storage">The key-value storage.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public StringHandler(ConcurrentDictionary<string, RedisValue> storage)
        {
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

            if (_Storage.TryGetValue(key, out RedisValue? redisValue) && !redisValue.IsExpired)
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
            Console.WriteLine($"Executed: MGET {keys} -> {values.Count} values");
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
            string? currentValueStr = Get(key);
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
            Console.WriteLine($"Executed: INCRBYFLOAT {key} {increment} -> {newValue} (RESP{(int)respVersion})");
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
            string? value = Get(key);
            int length = value?.Length ?? 0;

            Console.WriteLine($"Executed: STRLEN {key} -> {length}");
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

            Console.WriteLine($"Executed: GETRANGE {key} {start} {end} -> \"{result}\"");
            return $"${result.Length}\r\n{result}\r\n";
        }

        /// <summary>
        /// Handles the INCR command to increment a string value.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleIncrCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'incr' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue? existingValue) && !existingValue.IsExpired)
            {
                if (existingValue is StringValue stringValue)
                {
                    try
                    {
                        long result = stringValue.Increment();
                        Console.WriteLine($"Executed: INCR {key} -> {result}");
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
                // Key doesn't exist, create with value 1
                StringValue newStringValue = new StringValue("1");
                _Storage.AddOrUpdate(key, newStringValue, (k, v) => newStringValue);
                Console.WriteLine($"Executed: INCR {key} -> 1 (new key)");
                return ":1\r\n";
            }
        }

        /// <summary>
        /// Handles the DECR command to decrement a string value.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleDecrCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'decr' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue? existingValue) && !existingValue.IsExpired)
            {
                if (existingValue is StringValue stringValue)
                {
                    try
                    {
                        long result = stringValue.Decrement();
                        Console.WriteLine($"Executed: DECR {key} -> {result}");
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
                // Key doesn't exist, create with value -1
                StringValue newStringValue = new StringValue("-1");
                _Storage.AddOrUpdate(key, newStringValue, (k, v) => newStringValue);
                Console.WriteLine($"Executed: DECR {key} -> -1 (new key)");
                return ":-1\r\n";
            }
        }

        /// <summary>
        /// Handles the APPEND command to append to a string value.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleAppendCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 3)
                return "-ERR wrong number of arguments for 'append' command\r\n";

            string key = commandArgs[1];
            string text = commandArgs[2];
            
            if (_Storage.TryGetValue(key, out RedisValue? existingValue) && !existingValue.IsExpired)
            {
                if (existingValue is StringValue stringValue)
                {
                    int newLength = stringValue.Append(text);
                    Console.WriteLine($"Executed: APPEND {key} -> {newLength}");
                    return $":{newLength}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                // Key doesn't exist, create with the appended text
                StringValue newStringValue = new StringValue(text);
                _Storage.AddOrUpdate(key, newStringValue, (k, v) => newStringValue);
                Console.WriteLine($"Executed: APPEND {key} -> {text.Length} (new key)");
                return $":{text.Length}\r\n";
            }
        }

        /// <summary>
        /// Handles the MGET command to get multiple values.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleMgetCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 2)
                return "-ERR wrong number of arguments for 'mget' command\r\n";

            StringBuilder response = new System.Text.StringBuilder();
            response.Append($"*{commandArgs.Length - 1}\r\n");
            
            for (int i = 1; i < commandArgs.Length; i++)
            {
                string key = commandArgs[i];
                if (_Storage.TryGetValue(key, out RedisValue? value) && !value.IsExpired)
                {
                    if (value is StringValue stringValue)
                    {
                        response.Append($"${stringValue.Data.Length}\r\n{stringValue.Data}\r\n");
                    }
                    else
                    {
                        response.Append("$-1\r\n"); // Null for wrong type
                    }
                }
                else
                {
                    response.Append("$-1\r\n"); // Null for non-existent key
                }
            }

            Console.WriteLine($"Executed: MGET -> {commandArgs.Length - 1} keys requested");
            return response.ToString();
        }

        /// <summary>
        /// Handles the MSET command to set multiple values.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleMsetCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 3 || (commandArgs.Length - 1) % 2 != 0)
                return "-ERR wrong number of arguments for 'mset' command\r\n";

            int pairCount = (commandArgs.Length - 1) / 2;
            for (int i = 0; i < pairCount; i++)
            {
                string key = commandArgs[1 + i * 2];
                string value = commandArgs[2 + i * 2];
                StringValue stringValue = new StringValue(value);
                _Storage.AddOrUpdate(key, stringValue, (k, v) => stringValue);
            }

            Console.WriteLine($"Executed: MSET -> {pairCount} key-value pairs set");
            return "+OK\r\n";
        }

        /// <summary>
        /// Handles the INCRBY command to increment a string value by a given amount.
        /// </summary>
        public string HandleIncrByCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 3)
                return "-ERR wrong number of arguments for 'incrby' command\r\n";

            string key = commandArgs[1];
            
            if (!long.TryParse(commandArgs[2], out long increment))
                return "-ERR value is not an integer or out of range\r\n";
            
            if (_Storage.TryGetValue(key, out RedisValue? existingValue) && !existingValue.IsExpired)
            {
                if (existingValue is StringValue stringValue)
                {
                    try
                    {
                        long result = stringValue.IncrementBy(increment);
                        Console.WriteLine($"Executed: INCRBY {key} {increment} -> {result}");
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
                StringValue stringValue = new StringValue(increment.ToString());
                _Storage.AddOrUpdate(key, stringValue, (k, v) => stringValue);
                Console.WriteLine($"Executed: INCRBY {key} {increment} -> {increment} (new key)");
                return $":{increment}\r\n";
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

    }
}
