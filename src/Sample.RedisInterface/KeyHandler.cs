namespace Sample.RedisInterface
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using RedisResp;

    /// <summary>
    /// Handles Redis keyspace commands including TYPE, TTL, EXPIRE, PERSIST, KEYS, EXISTS, DEL, and SCAN.
    /// </summary>
    public class KeyHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly ConcurrentDictionary<string, RedisValue> _Storage;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="KeyHandler"/> class.
        /// </summary>
        /// <param name="storage">The key-value storage.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public KeyHandler(ConcurrentDictionary<string, RedisValue> storage)
        {
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the TYPE command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleTypeCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'type' command\r\n";
            }

            string key = commandArgs[1];
            
            // Check if key exists and get its type
            if (_Storage.TryGetValue(key, out RedisValue? redisValue) && !redisValue.IsExpired)
            {
                string typeName = redisValue.Type switch
                {
                    RedisValueType.String => "string",
                    RedisValueType.Hash => "hash",
                    RedisValueType.List => "list",
                    RedisValueType.Set => "set",
                    RedisValueType.SortedSet => "zset",
                    RedisValueType.Json => "ReJSON-RL",
                    RedisValueType.Stream => "stream",
                    _ => "string"
                };
                
                Console.WriteLine($"Executed: TYPE {key} -> {typeName}");
                return $"+{typeName}\r\n";
            }

            Console.WriteLine($"Executed: TYPE {key} -> none");
            return "+none\r\n";
        }

        /// <summary>
        /// Handles the TTL command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleTtlCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'ttl' command\r\n";
            }

            string key = commandArgs[1];
            
            // Check if key exists and get its TTL
            if (_Storage.TryGetValue(key, out RedisValue? redisValue))
            {
                if (redisValue.IsExpired)
                {
                    Console.WriteLine($"Executed: TTL {key} -> -2 (key does not exist)");
                    return ":-2\r\n";
                }
                
                int ttl = redisValue.GetTtl();
                Console.WriteLine($"Executed: TTL {key} -> {ttl} seconds");
                return $":{ttl}\r\n";
            }
            
            Console.WriteLine($"Executed: TTL {key} -> -2 (key does not exist)");
            return ":-2\r\n";
        }

        /// <summary>
        /// Handles the EXPIRE command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleExpireCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 3)
            {
                return "-ERR wrong number of arguments for 'expire' command\r\n";
            }

            string key = commandArgs[1];
            if (!int.TryParse(commandArgs[2], out int seconds))
            {
                return "-ERR value is not an integer or out of range\r\n";
            }

            if (seconds <= 0)
            {
                return "-ERR invalid expire time in 'expire' command\r\n";
            }

            if (_Storage.TryGetValue(key, out RedisValue? redisValue) && !redisValue.IsExpired)
            {
                redisValue.SetExpiration(seconds);
                Console.WriteLine($"Executed: EXPIRE {key} {seconds} -> 1 (expiration set)");
                return ":1\r\n";
            }

            Console.WriteLine($"Executed: EXPIRE {key} {seconds} -> 0 (key does not exist)");
            return ":0\r\n";
        }

        /// <summary>
        /// Handles the PERSIST command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandlePersistCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
            {
                return "-ERR wrong number of arguments for 'persist' command\r\n";
            }

            string key = commandArgs[1];

            if (_Storage.TryGetValue(key, out RedisValue? redisValue) && !redisValue.IsExpired)
            {
                if (redisValue.ExpiresAt.HasValue)
                {
                    redisValue.RemoveExpiration();
                    Console.WriteLine($"Executed: PERSIST {key} -> 1 (expiration removed)");
                    return ":1\r\n";
                }
                else
                {
                    Console.WriteLine($"Executed: PERSIST {key} -> 0 (no expiration to remove)");
                    return ":0\r\n";
                }
            }

            Console.WriteLine($"Executed: PERSIST {key} -> 0 (key does not exist)");
            return ":0\r\n";
        }

        /// <summary>
        /// Handles the KEYS command to list keys matching a pattern.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleKeysCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'keys' command\r\n";

            string pattern = commandArgs[1];
            List<string> matchingKeys = new List<string>();

            foreach (KeyValuePair<string, RedisValue> kvp in _Storage)
            {
                if (!kvp.Value.IsExpired && PatternMatcher.IsMatch(kvp.Key, pattern))
                {
                    matchingKeys.Add(kvp.Key);
                }
            }

            StringBuilder response = new System.Text.StringBuilder();
            response.Append($"*{matchingKeys.Count}\r\n");
            foreach (string key in matchingKeys)
            {
                response.Append($"${key.Length}\r\n{key}\r\n");
            }

            Console.WriteLine($"Executed: KEYS {pattern} -> {matchingKeys.Count} keys");
            return response.ToString();
        }

        /// <summary>
        /// Handles the EXISTS command to check if keys exist.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleExistsCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 2)
                return "-ERR wrong number of arguments for 'exists' command\r\n";

            int count = 0;
            for (int i = 1; i < commandArgs.Length; i++)
            {
                string key = commandArgs[i];
                if (_Storage.TryGetValue(key, out RedisValue? value) && !value.IsExpired)
                {
                    count++;
                }
            }

            Console.WriteLine($"Executed: EXISTS -> {count} existing keys");
            return $":{count}\r\n";
        }

        /// <summary>
        /// Handles the DEL command to delete keys.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleDelCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 2)
                return "-ERR wrong number of arguments for 'del' command\r\n";

            int count = 0;
            for (int i = 1; i < commandArgs.Length; i++)
            {
                string key = commandArgs[i];
                if (_Storage.TryRemove(key, out _))
                {
                    count++;
                }
            }

            Console.WriteLine($"Executed: DEL -> {count} keys deleted");
            return $":{count}\r\n";
        }

        /// <summary>
        /// Handles the SCAN command to scan keys.
        /// </summary>
        /// <param name="commandArgs">The command arguments.</param>
        /// <returns>The RESP response.</returns>
        public string HandleScanCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 2)
                return "-ERR wrong number of arguments for 'scan' command\r\n";

            if (!int.TryParse(commandArgs[1], out int cursor))
                return "-ERR invalid cursor\r\n";

            // Parse optional parameters
            string pattern = "*";
            int count = 10;
            
            for (int i = 2; i < commandArgs.Length; i += 2)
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

            List<string> matchingKeys = new List<string>();
            foreach (KeyValuePair<string, RedisValue> kvp in _Storage)
            {
                if (!kvp.Value.IsExpired && PatternMatcher.IsMatch(kvp.Key, pattern))
                {
                    matchingKeys.Add(kvp.Key);
                }
            }

            List<string> resultKeys = matchingKeys.Take(count).ToList();
            
            StringBuilder response = new System.Text.StringBuilder();
            response.Append("*2\r\n");
            response.Append("$1\r\n0\r\n"); // Next cursor (0 = scan complete)
            
            response.Append($"*{resultKeys.Count}\r\n");
            foreach (string key in resultKeys)
            {
                response.Append($"${key.Length}\r\n{key}\r\n");
            }

            Console.WriteLine($"Executed: SCAN {cursor} -> {resultKeys.Count} keys");
            return response.ToString();
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
