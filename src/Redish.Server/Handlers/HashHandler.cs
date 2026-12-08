namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using RedisResp;
    using Redish.Server.Models;
    using Redish.Server.Storage;
    using SyslogLogging;

    /// <summary>
    /// Handles Redis hash commands including HSET, HGET, HDEL, HLEN, HSCAN, HEXISTS, HMSET, and HGETALL.
    /// </summary>
    public class HashHandler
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
        /// Initializes a new instance of the <see cref="HashHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The key-value storage.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public HashHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the HGETALL command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="respVersion">The RESP protocol version negotiated by the client.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHgetallCommand(string[] commandArgs, RespVersionEnum respVersion)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'hgetall' command\r\n";
            }

            string key = commandArgs[1];
            StringBuilder response = new StringBuilder();
            
            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (redisValue is HashValue hashValue)
                {
                    string[] allFields = hashValue.GetAll();
                    
                    if (respVersion == RespVersionEnum.RESP3)
                    {
                        // RESP3 Map format (% prefix)
                        response.Append($"%{allFields.Length / 2}\r\n");
                        for (int i = 0; i < allFields.Length; i += 2)
                        {
                            response.Append($"${allFields[i].Length}\r\n{allFields[i]}\r\n");
                            response.Append($"${allFields[i + 1].Length}\r\n{allFields[i + 1]}\r\n");
                        }
                    }
                    else
                    {
                        // RESP2 Array format (flat array of field-value pairs)
                        response.Append($"*{allFields.Length}\r\n");
                        foreach (string item in allFields)
                        {
                            response.Append($"${item.Length}\r\n{item}\r\n");
                        }
                    }

                    _Logging.Debug(_Header + $"executed: HGETALL {key} -> {allFields.Length / 2} fields (RESP{(int)respVersion})");
                    return response.ToString();
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }

            // Empty array/map for non-existent key
            if (respVersion == RespVersionEnum.RESP3)
            {
                _Logging.Debug(_Header + $"executed: HGETALL {key} -> 0 fields (key not found, RESP3)");
                return "%0\r\n";
            }
            else
            {
                _Logging.Debug(_Header + $"executed: HGETALL {key} -> 0 fields (key not found, RESP2)");
                return "*0\r\n";
            }
        }

        /// <summary>
        /// Handles the HSET command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHsetCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 4 || commandArgs.Length % 2 != 0)
            {
                return "-ERR wrong number of arguments for 'hset' command\r\n";
            }

            string key = commandArgs[1];
            int fieldsAdded = 0;

            // Get or create hash
            HashValue hashValue;
            if (_Storage.TryGetValue(key, out RedisValue existingValue) && !existingValue.IsExpired)
            {
                if (existingValue is HashValue existing)
                {
                    hashValue = existing;
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                hashValue = new HashValue();
                _Storage.AddOrUpdate(key, hashValue, (k, v) => hashValue);
            }

            // Set field-value pairs
            for (int i = 2; i < commandArgs.Length; i += 2)
            {
                string field = commandArgs[i];
                string value = commandArgs[i + 1];
                
                bool wasNewField = !hashValue.Fields.ContainsKey(field);
                hashValue.SetField(field, value);
                if (wasNewField) fieldsAdded++;
            }

            _Logging.Debug(_Header + $"executed: HSET {key} -> {fieldsAdded} fields added");
            return $":{fieldsAdded}\r\n";
        }

        /// <summary>
        /// Handles the HGET command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHgetCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 3)
            {
                return "-ERR wrong number of arguments for 'hget' command\r\n";
            }

            string key = commandArgs[1];
            string field = commandArgs[2];

            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (redisValue is HashValue hashValue)
                {
                    string fieldValue = hashValue.GetField(field);
                    if (fieldValue != null)
                    {
                        _Logging.Debug(_Header + $"executed: HGET {key} {field} -> {fieldValue}");
                        return $"${fieldValue.Length}\r\n{fieldValue}\r\n";
                    }
                    else
                    {
                        _Logging.Debug(_Header + $"executed: HGET {key} {field} -> (null)");
                        return "$-1\r\n";
                    }
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }

            _Logging.Debug(_Header + $"executed: HGET {key} {field} -> (null) - key not found");
            return "$-1\r\n";
        }

        /// <summary>
        /// Handles the HDEL command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHdelCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 3)
            {
                return "-ERR wrong number of arguments for 'hdel' command\r\n";
            }

            string key = commandArgs[1];
            int fieldsRemoved = 0;

            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (redisValue is HashValue hashValue)
                {
                    // Remove each specified field
                    for (int i = 2; i < commandArgs.Length; i++)
                    {
                        string field = commandArgs[i];
                        if (hashValue.RemoveField(field))
                        {
                            fieldsRemoved++;
                        }
                    }

                    // If hash becomes empty, remove the key
                    if (hashValue.FieldCount == 0)
                    {
                        _Storage.TryRemove(key, out _);
                    }
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }

            _Logging.Debug(_Header + $"executed: HDEL {key} -> {fieldsRemoved} fields removed");
            return $":{fieldsRemoved}\r\n";
        }

        /// <summary>
        /// Handles the HLEN command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHlenCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'hlen' command\r\n";
            }

            string key = commandArgs[1];

            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (redisValue is HashValue hashValue)
                {
                    int count = hashValue.FieldCount;
                    _Logging.Debug(_Header + $"executed: HLEN {key} -> {count}");
                    return $":{count}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }

            _Logging.Debug(_Header + $"executed: HLEN {key} -> 0 (key not found)");
            return ":0\r\n";
        }

        /// <summary>
        /// Handles the HSCAN command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHscanCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 3)
                return "-ERR wrong number of arguments for 'hscan' command\r\n";

            string key = commandArgs[1];
            if (!int.TryParse(commandArgs[2], out int cursor))
                return "-ERR invalid cursor\r\n";

            // Parse optional MATCH and COUNT parameters
            string pattern = "*";
            int count = 10;
            
            for (int i = 3; i < commandArgs.Length; i += 2)
            {
                if (i + 1 >= commandArgs.Length) break;
                
                string param = commandArgs[i].ToUpper();
                if (param == "MATCH")
                {
                    pattern = commandArgs[i + 1];
                }
                else if (param == "COUNT")
                {
                    if (int.TryParse(commandArgs[i + 1], out int c))
                        count = c;
                }
            }

            if (!_Storage.TryGetValue(key, out RedisValue value) || value.IsExpired)
            {
                _Logging.Debug(_Header + $"executed: HSCAN {key} {cursor} -> empty hash (key does not exist)");
                return "*2\r\n$1\r\n0\r\n*0\r\n";
            }

            if (!(value is HashValue hashValue))
            {
                return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
            }

            List<KeyValuePair<string, string>> fields = hashValue.Fields.ToList();
            List<KeyValuePair<string, string>> matchingFields = new List<KeyValuePair<string, string>>();

            // Simple pattern matching (supports * wildcard)
            foreach (KeyValuePair<string, string> field in fields)
            {
                if (IsPatternMatch(field.Key, pattern))
                {
                    matchingFields.Add(field);
                }
            }

            // For simplicity, return all matching fields (cursor always 0)
            List<KeyValuePair<string, string>> resultFields = matchingFields.Take(count).ToList();
            
            // Build RESP response: *2\r\n$cursor\r\n*array_of_fields\r\n
            StringBuilder response = new StringBuilder();
            response.Append("*2\r\n");
            response.Append("$1\r\n0\r\n"); // Next cursor (0 = scan complete)
            
            response.Append($"*{resultFields.Count * 2}\r\n");
            foreach (KeyValuePair<string, string> field in resultFields)
            {
                response.Append($"${field.Key.Length}\r\n{field.Key}\r\n");
                response.Append($"${field.Value.Length}\r\n{field.Value}\r\n");
            }

            _Logging.Debug(_Header + $"executed: HSCAN {key} {cursor} -> {resultFields.Count} field pairs");
            return response.ToString();
        }

        /// <summary>
        /// Handles the HEXISTS command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHexistsCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 3)
                return "-ERR wrong number of arguments for 'hexists' command\r\n";

            string key = commandArgs[1];
            string field = commandArgs[2];

            if (!_Storage.TryGetValue(key, out RedisValue value) || value.IsExpired)
            {
                _Logging.Debug(_Header + $"executed: HEXISTS {key} {field} -> 0 (key does not exist)");
                return ":0\r\n";
            }

            if (!(value is HashValue hashValue))
            {
                return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
            }

            bool exists = hashValue.Fields.ContainsKey(field);
            _Logging.Debug(_Header + $"executed: HEXISTS {key} {field} -> {(exists ? 1 : 0)}");
            return $":{(exists ? 1 : 0)}\r\n";
        }

        /// <summary>
        /// Handles the HMSET command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHmsetCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 4 || (commandArgs.Length - 2) % 2 != 0)
                return "-ERR wrong number of arguments for 'hmset' command\r\n";

            string key = commandArgs[1];
            
            // Get or create hash
            HashValue hashValue;
            if (_Storage.TryGetValue(key, out RedisValue? existingValue))
            {
                if (existingValue is HashValue existing)
                {
                    hashValue = existing;
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                hashValue = new HashValue();
                _Storage.AddOrUpdate(key, hashValue, (k, v) => hashValue);
            }

            // Set field-value pairs
            int pairCount = (commandArgs.Length - 2) / 2;
            for (int i = 0; i < pairCount; i++)
            {
                string field = commandArgs[2 + i * 2];
                string value = commandArgs[3 + i * 2];
                hashValue.SetField(field, value);
            }

            _Logging.Debug(_Header + $"executed: HMSET {key} -> {pairCount} field-value pairs set");
            return "+OK\r\n";
        }

        #endregion


        #region Private-Methods

        private bool IsPatternMatch(string text, string pattern)
        {
            if (pattern == "*") return true;
            if (pattern == text) return true;
            
            // Simple wildcard matching
            if (pattern.Contains("*"))
            {
                string[] parts = pattern.Split('*');
                if (parts.Length == 2)
                {
                    string prefix = parts[0];
                    string suffix = parts[1];
                    return text.StartsWith(prefix) && text.EndsWith(suffix) && text.Length >= prefix.Length + suffix.Length;
                }
            }
            
            return false;
        }

        #endregion

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}
