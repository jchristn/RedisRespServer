namespace Sample.RedisInterface
{
    using System;
    using System.Collections.Concurrent;
    using System.Linq;
    using System.Text;
    using RedisResp;

    /// <summary>
    /// Handles Redis list commands including RPUSH, LPUSH, RPOP, LPOP, LRANGE, and LLEN.
    /// </summary>
    public class ListHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly ConcurrentDictionary<string, RedisValue> _Storage;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ListHandler"/> class.
        /// </summary>
        /// <param name="storage">The key-value storage.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public ListHandler(ConcurrentDictionary<string, RedisValue> storage)
        {
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        // List commands
        /// <summary>
        /// Handles the RPUSH command to push elements to the right of a list.
        /// </summary>
        public string HandleRpushCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 3)
                return "-ERR wrong number of arguments for 'rpush' command\r\n";

            string key = commandArgs[1];
            string[] values = commandArgs.Skip(2).ToArray();
            
            ListValue listValue;
            if (_Storage.TryGetValue(key, out RedisValue? existingValue) && !existingValue.IsExpired)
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
            Console.WriteLine($"Executed: RPUSH {key} -> {newLength}");
            return $":{newLength}\r\n";
        }

        /// <summary>
        /// Handles the LPUSH command to push elements to the left of a list.
        /// </summary>
        public string HandleLpushCommand(string[] commandArgs)
        {
            if (commandArgs.Length < 3)
                return "-ERR wrong number of arguments for 'lpush' command\r\n";

            string key = commandArgs[1];
            string[] values = commandArgs.Skip(2).ToArray();
            
            ListValue listValue;
            if (_Storage.TryGetValue(key, out RedisValue? existingValue) && !existingValue.IsExpired)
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
            Console.WriteLine($"Executed: LPUSH {key} -> {newLength}");
            return $":{newLength}\r\n";
        }

        /// <summary>
        /// Handles the RPOP command to pop an element from the right of a list.
        /// </summary>
        public string HandleRpopCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'rpop' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue? value) && !value.IsExpired)
            {
                if (value is ListValue listValue)
                {
                    string? popped = listValue.RPop();
                    if (popped == null)
                    {
                        Console.WriteLine($"Executed: RPOP {key} -> (nil)");
                        return "$-1\r\n";
                    }
                    Console.WriteLine($"Executed: RPOP {key} -> {popped}");
                    return $"${popped.Length}\r\n{popped}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                Console.WriteLine($"Executed: RPOP {key} -> (nil)");
                return "$-1\r\n";
            }
        }

        /// <summary>
        /// Handles the LPOP command to pop an element from the left of a list.
        /// </summary>
        public string HandleLpopCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'lpop' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue? value) && !value.IsExpired)
            {
                if (value is ListValue listValue)
                {
                    string? popped = listValue.LPop();
                    if (popped == null)
                    {
                        Console.WriteLine($"Executed: LPOP {key} -> (nil)");
                        return "$-1\r\n";
                    }
                    Console.WriteLine($"Executed: LPOP {key} -> {popped}");
                    return $"${popped.Length}\r\n{popped}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                Console.WriteLine($"Executed: LPOP {key} -> (nil)");
                return "$-1\r\n";
            }
        }

        /// <summary>
        /// Handles the LRANGE command to get a range of elements from a list.
        /// </summary>
        public string HandleLrangeCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 4)
                return "-ERR wrong number of arguments for 'lrange' command\r\n";

            string key = commandArgs[1];
            if (!int.TryParse(commandArgs[2], out int start) || !int.TryParse(commandArgs[3], out int stop))
                return "-ERR value is not an integer or out of range\r\n";
            
            if (_Storage.TryGetValue(key, out RedisValue? value) && !value.IsExpired)
            {
                if (value is ListValue listValue)
                {
                    string[] range = listValue.LRange(start, stop);
                    StringBuilder response = new System.Text.StringBuilder();
                    response.Append($"*{range.Length}\r\n");
                    foreach (string item in range)
                    {
                        response.Append($"${item.Length}\r\n{item}\r\n");
                    }
                    Console.WriteLine($"Executed: LRANGE {key} {start} {stop} -> {range.Length} elements");
                    return response.ToString();
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                Console.WriteLine($"Executed: LRANGE {key} {start} {stop} -> empty list");
                return "*0\r\n";
            }
        }

        /// <summary>
        /// Handles the LLEN command to get the length of a list.
        /// </summary>
        public string HandleLlenCommand(string[] commandArgs)
        {
            if (commandArgs.Length != 2)
                return "-ERR wrong number of arguments for 'llen' command\r\n";

            string key = commandArgs[1];
            
            if (_Storage.TryGetValue(key, out RedisValue? value) && !value.IsExpired)
            {
                if (value is ListValue listValue)
                {
                    int length = listValue.LLen();
                    Console.WriteLine($"Executed: LLEN {key} -> {length}");
                    return $":{length}\r\n";
                }
                else
                {
                    return "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
                }
            }
            else
            {
                Console.WriteLine($"Executed: LLEN {key} -> 0");
                return ":0\r\n";
            }
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
