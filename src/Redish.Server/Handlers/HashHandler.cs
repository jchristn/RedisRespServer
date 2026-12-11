namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Generic;
    using RedisResp;
    using Redish.Server.Commands;
    using Redish.Server.Models;
    using Redish.Server.Storage;
    using Redish.Server.Utilities;
    using SyslogLogging;

    /// <summary>
    /// Handles Redis hash commands (HSET, HMSET, HGET, HGETALL, HDEL, HLEN, HEXISTS, HSCAN).
    /// </summary>
    /// <remarks>
    /// Field names are Latin-1 strings (one character per byte); values are byte arrays taken from the request and
    /// written back to replies as stored.
    /// </remarks>
    public class HashHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly LoggingModule _Logging;
        private readonly StorageBase _Storage;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="HashHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The storage the commands act on.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public HashHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// HGETALL key: a map of fields to values (an array of pairs in RESP2).
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleHgetallCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "hgetall");
                return;
            }

            if (_Storage.TryGetValue(args.String(1), out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (!(redisValue is HashValue hashValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                List<KeyValuePair<string, byte[]>> fields = hashValue.GetAll();
                replies.AppendMapHeader(fields.Count);
                foreach (KeyValuePair<string, byte[]> field in fields)
                {
                    RespReplies.Bulk(replies, field.Key);
                    replies.AppendBulk(field.Value);
                }

                return;
            }

            replies.AppendMapHeader(0);
        }

        /// <summary>
        /// HSET key field value [field value ...]: the number of new fields.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleHsetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 4 || args.Count % 2 != 0)
            {
                RespReplies.WrongArguments(replies, "hset");
                return;
            }

            string key = args.String(1);
            HashValue hashValue;
            if (_Storage.TryGetValue(key, out RedisValue existingValue) && !existingValue.IsExpired)
            {
                if (!(existingValue is HashValue existing))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                hashValue = existing;
            }
            else
            {
                hashValue = new HashValue();
                HashValue created = hashValue;
                _Storage.AddOrUpdate(key, created, (k, v) => created);
            }

            int fieldsAdded = 0;
            for (int i = 2; i < args.Count; i += 2)
            {
                if (hashValue.SetField(args.String(i), args.Bytes(i + 1))) fieldsAdded++;
            }

            replies.AppendInteger(fieldsAdded);
        }

        /// <summary>
        /// HGET key field: the value, or a null bulk string.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleHgetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 3)
            {
                RespReplies.WrongArguments(replies, "hget");
                return;
            }

            if (_Storage.TryGetValue(args.String(1), out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (!(redisValue is HashValue hashValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                byte[]? fieldValue = hashValue.GetField(args.String(2));
                if (fieldValue != null)
                {
                    replies.AppendBulk(fieldValue);
                    return;
                }
            }

            replies.AppendNullBulk();
        }

        /// <summary>
        /// HDEL key field [field ...]: the number removed; an emptied hash is deleted.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleHdelCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 3)
            {
                RespReplies.WrongArguments(replies, "hdel");
                return;
            }

            string key = args.String(1);
            int fieldsRemoved = 0;
            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (!(redisValue is HashValue hashValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                for (int i = 2; i < args.Count; i++)
                {
                    if (hashValue.RemoveField(args.String(i))) fieldsRemoved++;
                }

                if (hashValue.FieldCount == 0) _Storage.TryRemove(key, out _);
            }

            replies.AppendInteger(fieldsRemoved);
        }

        /// <summary>
        /// HLEN key: the number of fields.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleHlenCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "hlen");
                return;
            }

            if (_Storage.TryGetValue(args.String(1), out RedisValue redisValue) && !redisValue.IsExpired)
            {
                if (!(redisValue is HashValue hashValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                replies.AppendInteger(hashValue.FieldCount);
                return;
            }

            replies.AppendInteger(0);
        }

        /// <summary>
        /// HSCAN key cursor [MATCH pattern] [COUNT count]: one page holding the matching fields (the cursor is always 0).
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleHscanCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 3)
            {
                RespReplies.WrongArguments(replies, "hscan");
                return;
            }

            if (!args.TryGetInt32(2, out int cursor))
            {
                RespReplies.Error(replies, "ERR invalid cursor");
                return;
            }

            string pattern = "*";
            int count = 10;
            for (int i = 3; i + 1 < args.Count; i += 2)
            {
                if (args.Is(i, "MATCH")) pattern = args.String(i + 1);
                else if (args.Is(i, "COUNT") && args.TryGetInt32(i + 1, out int c)) count = c;
            }

            if (!_Storage.TryGetValue(args.String(1), out RedisValue value) || value.IsExpired)
            {
                RespReplies.ScanHeader(replies, 0, 0);
                return;
            }

            if (!(value is HashValue hashValue))
            {
                RespReplies.Error(replies, RespReplies.WrongType);
                return;
            }

            List<KeyValuePair<string, byte[]>> matching = new List<KeyValuePair<string, byte[]>>();
            foreach (KeyValuePair<string, byte[]> field in hashValue.Fields)
            {
                if (matching.Count >= count) break;
                if (IsPatternMatch(field.Key, pattern)) matching.Add(field);
            }

            RespReplies.ScanHeader(replies, 0, matching.Count * 2);
            foreach (KeyValuePair<string, byte[]> field in matching)
            {
                RespReplies.Bulk(replies, field.Key);
                replies.AppendBulk(field.Value);
            }
        }

        /// <summary>
        /// HEXISTS key field: 1 or 0.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleHexistsCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 3)
            {
                RespReplies.WrongArguments(replies, "hexists");
                return;
            }

            if (!_Storage.TryGetValue(args.String(1), out RedisValue value) || value.IsExpired)
            {
                replies.AppendInteger(0);
                return;
            }

            if (!(value is HashValue hashValue))
            {
                RespReplies.Error(replies, RespReplies.WrongType);
                return;
            }

            replies.AppendInteger(hashValue.Fields.ContainsKey(args.String(2)) ? 1 : 0);
        }

        /// <summary>
        /// HMSET key field value [field value ...]: OK.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleHmsetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 4 || (args.Count - 2) % 2 != 0)
            {
                RespReplies.WrongArguments(replies, "hmset");
                return;
            }

            string key = args.String(1);
            HashValue hashValue;
            if (_Storage.TryGetValue(key, out RedisValue? existingValue))
            {
                if (!(existingValue is HashValue existing))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                hashValue = existing;
            }
            else
            {
                hashValue = new HashValue();
                HashValue created = hashValue;
                _Storage.AddOrUpdate(key, created, (k, v) => created);
            }

            for (int i = 2; i < args.Count; i += 2) hashValue.SetField(args.String(i), args.Bytes(i + 1));
            RespReplies.Status(replies, "OK");
        }

        #endregion


        #region Private-Methods

        private static bool IsPatternMatch(string text, string pattern)
        {
            if (pattern == "*") return true;
            if (pattern == text) return true;

            // Simple wildcard matching: one '*' between a prefix and a suffix.
            if (pattern.Contains('*'))
            {
                string[] parts = pattern.Split('*');
                if (parts.Length == 2)
                {
                    string prefix = parts[0];
                    string suffix = parts[1];
                    return text.StartsWith(prefix, StringComparison.Ordinal) && text.EndsWith(suffix, StringComparison.Ordinal)
                        && text.Length >= prefix.Length + suffix.Length;
                }
            }

            return false;
        }

        #endregion

    }
}
