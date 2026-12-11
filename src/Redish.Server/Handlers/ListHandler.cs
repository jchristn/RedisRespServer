namespace Redish.Server.Handlers
{
    using System;
    using RedisResp;
    using Redish.Server.Commands;
    using Redish.Server.Models;
    using Redish.Server.Storage;
    using Redish.Server.Utilities;
    using SyslogLogging;

    /// <summary>
    /// Handles Redis list commands (RPUSH, LPUSH, RPOP, LPOP, LRANGE, LLEN). Elements are byte arrays taken from the
    /// request and written back to replies as stored.
    /// </summary>
    public class ListHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly LoggingModule _Logging;
        private readonly StorageBase _Storage;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ListHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The storage the commands act on.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public ListHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// RPUSH key element [element ...]: the new length.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleRpushCommand(CommandArguments args, RespReplyBuffer replies)
        {
            Push(args, replies, "rpush", false);
        }

        /// <summary>
        /// LPUSH key element [element ...]: the new length.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleLpushCommand(CommandArguments args, RespReplyBuffer replies)
        {
            Push(args, replies, "lpush", true);
        }

        /// <summary>
        /// RPOP key: the tail element, or a null bulk string.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleRpopCommand(CommandArguments args, RespReplyBuffer replies)
        {
            Pop(args, replies, "rpop", false);
        }

        /// <summary>
        /// LPOP key: the head element, or a null bulk string.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleLpopCommand(CommandArguments args, RespReplyBuffer replies)
        {
            Pop(args, replies, "lpop", true);
        }

        /// <summary>
        /// LRANGE key start stop: the elements in the range.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleLrangeCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 4)
            {
                RespReplies.WrongArguments(replies, "lrange");
                return;
            }

            if (!args.TryGetIndex(2, out int start) || !args.TryGetIndex(3, out int stop))
            {
                RespReplies.Error(replies, RespReplies.NotInteger);
                return;
            }

            if (_Storage.TryGetValue(args.String(1), out RedisValue value) && !value.IsExpired)
            {
                if (!(value is ListValue listValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                byte[][] range = listValue.LRange(start, stop);
                replies.AppendArrayHeader(range.Length);
                foreach (byte[] item in range) replies.AppendBulk(item);
                return;
            }

            replies.AppendArrayHeader(0);
        }

        /// <summary>
        /// LLEN key: the length.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleLlenCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "llen");
                return;
            }

            if (_Storage.TryGetValue(args.String(1), out RedisValue value) && !value.IsExpired)
            {
                if (!(value is ListValue listValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                replies.AppendInteger(listValue.LLen());
                return;
            }

            replies.AppendInteger(0);
        }

        #endregion


        #region Private-Methods

        private void Push(CommandArguments args, RespReplyBuffer replies, string name, bool head)
        {
            if (args.Count < 3)
            {
                RespReplies.WrongArguments(replies, name);
                return;
            }

            string key = args.String(1);
            ListValue listValue;
            if (_Storage.TryGetValue(key, out RedisValue existingValue) && !existingValue.IsExpired)
            {
                if (!(existingValue is ListValue existing))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                listValue = existing;
            }
            else
            {
                listValue = new ListValue();
                ListValue created = listValue;
                _Storage.AddOrUpdate(key, created, (k, v) => created);
            }

            byte[][] values = new byte[args.Count - 2][];
            for (int i = 2; i < args.Count; i++) values[i - 2] = args.Bytes(i);
            replies.AppendInteger(head ? listValue.LPush(values) : listValue.RPush(values));
        }

        private void Pop(CommandArguments args, RespReplyBuffer replies, string name, bool head)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, name);
                return;
            }

            if (_Storage.TryGetValue(args.String(1), out RedisValue value) && !value.IsExpired)
            {
                if (!(value is ListValue listValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                byte[]? popped = head ? listValue.LPop() : listValue.RPop();
                if (popped != null)
                {
                    replies.AppendBulk(popped);
                    return;
                }
            }

            replies.AppendNullBulk();
        }

        #endregion

    }
}
