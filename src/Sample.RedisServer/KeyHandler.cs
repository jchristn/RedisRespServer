namespace Sample.RedisServer
{
    using System;
    using System.Collections.Concurrent;
    using RedisResp;

    /// <summary>
    /// Handles Redis keyspace commands including TYPE, TTL, EXPIRE, and PERSIST.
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

        #endregion


        #region Private-Methods

        #endregion

    }
}
