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
    /// Handles Redis set commands (SADD, SREM, SMEMBERS, SISMEMBER, SCARD, SPOP, SRANDMEMBER). Members are byte arrays
    /// compared by content.
    /// </summary>
    public class SetHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly StorageBase _Storage;
        private readonly LoggingModule _Logging;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="SetHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The storage the commands act on.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public SetHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// SADD key member [member ...]: the number added.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleSaddCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 3)
            {
                RespReplies.WrongArguments(replies, "sadd");
                return;
            }

            string key = args.String(1);
            SetValue setValue;
            if (_Storage.TryGetValue(key, out RedisValue existingValue) && !existingValue.IsExpired)
            {
                if (!(existingValue is SetValue existing))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                setValue = existing;
            }
            else
            {
                setValue = new SetValue();
                SetValue created = setValue;
                _Storage.AddOrUpdate(key, created, (k, v) => created);
            }

            replies.AppendInteger(setValue.SAdd(Values(args, 2)));
        }

        /// <summary>
        /// SREM key member [member ...]: the number removed.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleSremCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 3)
            {
                RespReplies.WrongArguments(replies, "srem");
                return;
            }

            SetValue? setValue = Find(args, replies, out bool failed);
            if (failed) return;
            replies.AppendInteger(setValue == null ? 0 : setValue.SRem(Values(args, 2)));
        }

        /// <summary>
        /// SMEMBERS key: every member.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleSmembersCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "smembers");
                return;
            }

            SetValue? setValue = Find(args, replies, out bool failed);
            if (failed) return;
            if (setValue == null)
            {
                replies.AppendArrayHeader(0);
                return;
            }

            byte[][] members = setValue.SMembers();
            replies.AppendArrayHeader(members.Length);
            foreach (byte[] member in members) replies.AppendBulk(member);
        }

        /// <summary>
        /// SISMEMBER key member: 1 or 0.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleSismemberCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 3)
            {
                RespReplies.WrongArguments(replies, "sismember");
                return;
            }

            SetValue? setValue = Find(args, replies, out bool failed);
            if (failed) return;
            replies.AppendInteger(setValue != null && setValue.SIsMember(args.Bytes(2)) ? 1 : 0);
        }

        /// <summary>
        /// SCARD key: the number of members.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleScardCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "scard");
                return;
            }

            SetValue? setValue = Find(args, replies, out bool failed);
            if (failed) return;
            replies.AppendInteger(setValue?.SCard() ?? 0);
        }

        /// <summary>
        /// SPOP key: a removed member, or a null bulk string.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleSpopCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "spop");
                return;
            }

            SetValue? setValue = Find(args, replies, out bool failed);
            if (failed) return;
            byte[]? popped = setValue?.SPop();
            if (popped != null) replies.AppendBulk(popped);
            else replies.AppendNullBulk();
        }

        /// <summary>
        /// SRANDMEMBER key [count]: one random member (or null), or with a count an array of up to count members.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleSrandmemberCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 2 || args.Count > 3)
            {
                RespReplies.WrongArguments(replies, "srandmember");
                return;
            }

            int count = 1;
            if (args.Count == 3 && !args.TryGetInt32(2, out count))
            {
                RespReplies.Error(replies, RespReplies.NotInteger);
                return;
            }

            SetValue? setValue = Find(args, replies, out bool failed);
            if (failed) return;

            byte[][] members = setValue == null ? Array.Empty<byte[]>() : setValue.SRandMember(count);
            if (args.Count == 2)
            {
                if (members.Length == 0) replies.AppendNullBulk();
                else replies.AppendBulk(members[0]);
                return;
            }

            replies.AppendArrayHeader(members.Length);
            foreach (byte[] member in members) replies.AppendBulk(member);
        }

        #endregion


        #region Private-Methods

        private SetValue? Find(CommandArguments args, RespReplyBuffer replies, out bool failed)
        {
            failed = false;
            if (!_Storage.TryGetValue(args.String(1), out RedisValue value) || value.IsExpired) return null;
            if (value is SetValue setValue) return setValue;

            RespReplies.Error(replies, RespReplies.WrongType);
            failed = true;
            return null;
        }

        private static byte[][] Values(CommandArguments args, int first)
        {
            byte[][] values = new byte[args.Count - first][];
            for (int i = first; i < args.Count; i++) values[i - first] = args.Bytes(i);
            return values;
        }

        #endregion

    }
}
