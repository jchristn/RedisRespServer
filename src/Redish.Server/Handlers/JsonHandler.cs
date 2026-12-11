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
    /// Handles the JSON commands (JSON.SET, JSON.GET, JSON.DEL). Documents are stored as the bytes they were set with.
    /// </summary>
    public class JsonHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly StorageBase _Storage;
        private readonly LoggingModule _Logging;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="JsonHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The storage the commands act on.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public JsonHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// JSON.SET key path value [NX|XX]: OK, or a null bulk string when the condition is not met.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleJsonSetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 4)
            {
                RespReplies.WrongArguments(replies, "json.set");
                return;
            }

            string key = args.String(1);
            JsonValue jsonValue;
            if (_Storage.TryGetValue(key, out RedisValue existingValue) && !existingValue.IsExpired)
            {
                if (!(existingValue is JsonValue existing))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                jsonValue = existing;
            }
            else
            {
                jsonValue = new JsonValue();
                JsonValue created = jsonValue;
                _Storage.AddOrUpdate(key, created, (k, v) => created);
            }

            string? condition = args.Count > 4 ? args.String(4) : null;
            if (jsonValue.JsonSet(args.String(2), args.Bytes(3), condition)) RespReplies.Status(replies, "OK");
            else replies.AppendNullBulk();
        }

        /// <summary>
        /// JSON.GET key [path]: the document, or a null bulk string.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleJsonGetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 2)
            {
                RespReplies.WrongArguments(replies, "json.get");
                return;
            }

            string path = args.Count > 2 ? args.String(2) : ".";
            if (_Storage.TryGetValue(args.String(1), out RedisValue value) && !value.IsExpired)
            {
                if (!(value is JsonValue jsonValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                byte[]? result = jsonValue.JsonGet(path);
                if (result != null)
                {
                    replies.AppendBulk(result);
                    return;
                }
            }

            replies.AppendNullBulk();
        }

        /// <summary>
        /// JSON.DEL key [path]: the number of paths deleted.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleJsonDelCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 2)
            {
                RespReplies.WrongArguments(replies, "json.del");
                return;
            }

            string path = args.Count > 2 ? args.String(2) : ".";
            if (_Storage.TryGetValue(args.String(1), out RedisValue value) && !value.IsExpired)
            {
                if (!(value is JsonValue jsonValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                replies.AppendInteger(jsonValue.JsonDel(path));
                return;
            }

            replies.AppendInteger(0);
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
