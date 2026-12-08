namespace Sample.RedisServer
{
    using System;
    using System.Collections.Concurrent;
    using System.Text;
    using RedisResp;

    /// <summary>
    /// Handles Redis hash commands including HSET, HGET, HDEL, HLEN, HMSET, and HGETALL.
    /// </summary>
    public class HashHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly ConcurrentDictionary<string, RedisValue> _Storage;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="HashHandler"/> class.
        /// </summary>
        /// <param name="storage">The key-value storage.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public HashHandler(ConcurrentDictionary<string, RedisValue> storage)
        {
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the HGETALL command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleHgetallCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'hgetall' command\r\n";
            }

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue? redisValue) && !redisValue.IsExpired)
            {
                if (redisValue is HashValue hashValue)
                {
                    string[] allFields = hashValue.GetAll();
                    StringBuilder response = new StringBuilder();
                    
                    // RESP2 Array format (flat array of field-value pairs)
                    response.Append($"*{allFields.Length}\r\n");
                    foreach (string item in allFields)
                    {
                        response.Append($"${item.Length}\r\n{item}\r\n");
                    }

                    Console.WriteLine($"Executed: HGETALL {key} -> {allFields.Length / 2} fields");
                    return response.ToString();
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }

            // Empty array for non-existent key
            Console.WriteLine($"Executed: HGETALL {key} -> 0 fields (key not found)");
            return "*0\r\n";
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
            if (_Storage.TryGetValue(key, out RedisValue? existingValue) && !existingValue.IsExpired)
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

            Console.WriteLine($"Executed: HSET {key} -> {fieldsAdded} fields added");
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

            if (_Storage.TryGetValue(key, out RedisValue? redisValue) && !redisValue.IsExpired)
            {
                if (redisValue is HashValue hashValue)
                {
                    string? fieldValue = hashValue.GetField(field);
                    if (fieldValue != null)
                    {
                        Console.WriteLine($"Executed: HGET {key} {field} -> {fieldValue}");
                        return $"${fieldValue.Length}\r\n{fieldValue}\r\n";
                    }
                    else
                    {
                        Console.WriteLine($"Executed: HGET {key} {field} -> (null)");
                        return "$-1\r\n";
                    }
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }

            Console.WriteLine($"Executed: HGET {key} {field} -> (null) - key not found");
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

            if (_Storage.TryGetValue(key, out RedisValue? redisValue) && !redisValue.IsExpired)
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

            Console.WriteLine($"Executed: HDEL {key} -> {fieldsRemoved} fields removed");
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

            if (_Storage.TryGetValue(key, out RedisValue? redisValue) && !redisValue.IsExpired)
            {
                if (redisValue is HashValue hashValue)
                {
                    int count = hashValue.FieldCount;
                    Console.WriteLine($"Executed: HLEN {key} -> {count}");
                    return $":{count}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }

            Console.WriteLine($"Executed: HLEN {key} -> 0 (key not found)");
            return ":0\r\n";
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
            if (_Storage.TryGetValue(key, out RedisValue? existingValue) && !existingValue.IsExpired)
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

            Console.WriteLine($"Executed: HMSET {key} -> {pairCount} field-value pairs set");
            return "+OK\r\n";
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
