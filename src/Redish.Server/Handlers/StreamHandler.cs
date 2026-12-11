namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using RedisResp;
    using Redish.Server.Commands;
    using Redish.Server.Models;
    using Redish.Server.Storage;
    using Redish.Server.Utilities;
    using SyslogLogging;

    /// <summary>
    /// Handles Redis stream commands (XADD, XRANGE, XLEN, XDEL, XINFO). Field values are byte arrays taken from the
    /// request; field names and ids are Latin-1 strings.
    /// </summary>
    public class StreamHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly StorageBase _Storage;
        private readonly LoggingModule _Logging;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="StreamHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The storage the commands act on.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public StreamHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// XADD key id field value [field value ...]: the entry's id.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleXaddCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 4 || (args.Count - 3) % 2 != 0)
            {
                RespReplies.WrongArguments(replies, "xadd");
                return;
            }

            string key = args.String(1);
            StreamValue streamValue;
            if (_Storage.TryGetValue(key, out RedisValue existingValue) && !existingValue.IsExpired)
            {
                if (!(existingValue is StreamValue existing))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                streamValue = existing;
            }
            else
            {
                streamValue = new StreamValue();
                StreamValue created = streamValue;
                _Storage.AddOrUpdate(key, created, (k, v) => created);
            }

            int pairs = (args.Count - 3) / 2;
            List<string> names = new List<string>(pairs);
            List<byte[]> values = new List<byte[]>(pairs);
            for (int i = 3; i < args.Count; i += 2)
            {
                names.Add(args.String(i));
                values.Add(args.Bytes(i + 1));
            }

            try
            {
                RespReplies.Bulk(replies, streamValue.XAdd(args.String(2), names, values));
            }
            catch (Exception ex)
            {
                RespReplies.Error(replies, "ERR " + ex.Message);
            }
        }

        /// <summary>
        /// XRANGE key start end [COUNT count]: the entries, each an id and its field and value pairs.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleXrangeCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 4)
            {
                RespReplies.WrongArguments(replies, "xrange");
                return;
            }

            int count = -1;
            if (args.Count > 5 && args.Is(4, "COUNT") && !args.TryGetInt32(5, out count)) count = -1;

            if (_Storage.TryGetValue(args.String(1), out RedisValue value) && !value.IsExpired)
            {
                if (!(value is StreamValue streamValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                StreamEntry[] entries = streamValue.XRange(args.String(2), args.String(3), count);
                replies.AppendArrayHeader(entries.Length);
                foreach (StreamEntry entry in entries)
                {
                    replies.AppendArrayHeader(2);
                    RespReplies.Bulk(replies, entry.Id);
                    replies.AppendArrayHeader(entry.Fields.Count * 2);
                    foreach (KeyValuePair<string, byte[]> field in entry.Fields)
                    {
                        RespReplies.Bulk(replies, field.Key);
                        replies.AppendBulk(field.Value);
                    }
                }

                return;
            }

            replies.AppendArrayHeader(0);
        }

        /// <summary>
        /// XLEN key: the number of entries.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleXlenCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "xlen");
                return;
            }

            if (_Storage.TryGetValue(args.String(1), out RedisValue value) && !value.IsExpired)
            {
                if (!(value is StreamValue streamValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                replies.AppendInteger(streamValue.XLen());
                return;
            }

            replies.AppendInteger(0);
        }

        /// <summary>
        /// XDEL key id [id ...]: the number removed.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleXdelCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 3)
            {
                RespReplies.WrongArguments(replies, "xdel");
                return;
            }

            if (_Storage.TryGetValue(args.String(1), out RedisValue value) && !value.IsExpired)
            {
                if (!(value is StreamValue streamValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                string[] ids = new string[args.Count - 2];
                for (int i = 2; i < args.Count; i++) ids[i - 2] = args.String(i);
                replies.AppendInteger(streamValue.XDel(ids));
                return;
            }

            replies.AppendInteger(0);
        }

        /// <summary>
        /// XINFO STREAM|GROUPS|CONSUMERS key ...: stream facts (groups and consumers are not implemented and are empty).
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleXinfoCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 2)
            {
                RespReplies.WrongArguments(replies, "xinfo");
                return;
            }

            string subcommand = args.String(1).ToUpper();
            switch (subcommand)
            {
                case "STREAM":
                    if (args.Count < 3) RespReplies.WrongArguments(replies, "xinfo stream");
                    else HandleXinfoStreamCommand(args, replies);
                    return;

                case "GROUPS":
                    if (args.Count < 3) RespReplies.WrongArguments(replies, "xinfo groups");
                    else replies.AppendArrayHeader(0);
                    return;

                case "CONSUMERS":
                    if (args.Count < 4) RespReplies.WrongArguments(replies, "xinfo consumers");
                    else replies.AppendArrayHeader(0);
                    return;

                default:
                    RespReplies.Error(replies, "ERR unknown subcommand or wrong number of arguments for '" + subcommand + "'.");
                    return;
            }
        }

        #endregion


        #region Private-Methods

        private void HandleXinfoStreamCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (!_Storage.TryGetValue(args.String(2), out RedisValue value) || value.IsExpired)
            {
                RespReplies.Error(replies, "ERR no such key");
                return;
            }

            if (!(value is StreamValue streamValue))
            {
                RespReplies.Error(replies, RespReplies.WrongType);
                return;
            }

            StringBuilder response = new StringBuilder();
            response.Append("*14\r\n");
            response.Append("$6\r\nlength\r\n");
            response.Append(':').Append(streamValue.XLen()).Append("\r\n");
            response.Append("$16\r\nradix-tree-keys\r\n");
            response.Append(":1\r\n");
            response.Append("$17\r\nradix-tree-nodes\r\n");
            response.Append(":2\r\n");
            response.Append("$6\r\ngroups\r\n");
            response.Append(":0\r\n");
            response.Append("$17\r\nlast-generated-id\r\n");
            response.Append('$').Append(streamValue.LastId.ToString().Length + 2).Append("\r\n").Append(streamValue.LastId).Append("-0\r\n");
            response.Append("$13\r\nentries-added\r\n");
            response.Append(':').Append(streamValue.XLen()).Append("\r\n");
            response.Append("$23\r\nrecorded-first-entry-id\r\n");
            RespReplies.Raw(replies, response.ToString());

            if (streamValue.Entries.Count > 0) RespReplies.Bulk(replies, streamValue.Entries[0].Id);
            else replies.AppendNullBulk();
        }

        #endregion

    }
}
