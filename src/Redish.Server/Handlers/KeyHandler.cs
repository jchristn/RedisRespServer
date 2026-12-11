namespace Redish.Server.Handlers
{
    using System;
    using RedisResp;
    using Redish.Server.Commands;
    using Redish.Server.Storage;
    using Redish.Server.Utilities;
    using SyslogLogging;

    /// <summary>
    /// Handles Redis keyspace commands including TYPE, TTL, EXPIRE, and PERSIST.
    /// </summary>
    public class KeyHandler
    {
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning disable CS8602 // Dereference of a possibly null reference.

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly LoggingModule _Logging;
        private readonly StorageBase _Storage;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="KeyHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The key-value storage.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public KeyHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the TYPE command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleTypeCommand(CommandArguments commandArgs, RespReplyBuffer replies)
        {
            RespReplies.Raw(replies, TypeReply(commandArgs));
        }

        /// <summary>
        /// Handles the TTL command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleTtlCommand(CommandArguments commandArgs, RespReplyBuffer replies)
        {
            RespReplies.Raw(replies, TtlReply(commandArgs));
        }

        /// <summary>
        /// Handles the EXPIRE command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleExpireCommand(CommandArguments commandArgs, RespReplyBuffer replies)
        {
            RespReplies.Raw(replies, ExpireReply(commandArgs));
        }

        /// <summary>
        /// Handles the PERSIST command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandlePersistCommand(CommandArguments commandArgs, RespReplyBuffer replies)
        {
            RespReplies.Raw(replies, PersistReply(commandArgs));
        }

        #endregion


        #region Private-Methods

        private string TypeReply(CommandArguments commandArgs)
        {
            if (commandArgs.Count != 2)
            {
                return "-ERR wrong number of arguments for 'type' command\r\n";
            }

            string key = commandArgs[1];
            
            // Check if key exists and get its type
            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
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
                
                return $"+{typeName}\r\n";
            }

            return "+none\r\n";
        }

        private string TtlReply(CommandArguments commandArgs)
        {
            if (commandArgs.Count != 2)
            {
                return "-ERR wrong number of arguments for 'ttl' command\r\n";
            }

            string key = commandArgs[1];
            
            // Check if key exists and get its TTL
            if (_Storage.TryGetValue(key, out RedisValue redisValue))
            {
                if (redisValue.IsExpired)
                {
                    return ":-2\r\n";
                }
                
                int ttl = redisValue.GetTtl();
                return $":{ttl}\r\n";
            }
            
            return ":-2\r\n";
        }

        private string ExpireReply(CommandArguments commandArgs)
        {
            if (commandArgs.Count != 3)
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

            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
            {
                redisValue.SetExpiration(seconds);
                return ":1\r\n";
            }

            return ":0\r\n";
        }

        private string PersistReply(CommandArguments commandArgs)
        {
            if (commandArgs.Count != 2)
            {
                return "-ERR wrong number of arguments for 'persist' command\r\n";
            }

            string key = commandArgs[1];

            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (redisValue.ExpiresAt.HasValue)
                {
                    redisValue.RemoveExpiration();
                    return ":1\r\n";
                }
                else
                {
                    return ":0\r\n";
                }
            }

            return ":0\r\n";
        }

        #endregion

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}
