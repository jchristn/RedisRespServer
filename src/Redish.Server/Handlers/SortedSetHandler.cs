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
    /// Handles Redis sorted-set commands (ZADD, ZREM, ZSCORE, ZCARD, ZRANGE, ZINCRBY). Members are byte arrays compared
    /// by content; scores are parsed from the request bytes with Redis's rules.
    /// </summary>
    public class SortedSetHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly StorageBase _Storage;
        private readonly LoggingModule _Logging;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="SortedSetHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The storage the commands act on.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public SortedSetHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// ZADD key score member [score member ...]: the number of new members. Every score is checked before any
        /// member is added, as Redis does.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleZaddCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 4 || (args.Count - 2) % 2 != 0)
            {
                RespReplies.WrongArguments(replies, "zadd");
                return;
            }

            double[] scores = new double[(args.Count - 2) / 2];
            for (int i = 0; i < scores.Length; i++)
            {
                if (!args.TryGetDouble(2 + i * 2, out scores[i]))
                {
                    RespReplies.Error(replies, RespReplies.NotFloat);
                    return;
                }
            }

            SortedSetValue? sortedSetValue = GetOrCreate(args.String(1), replies);
            if (sortedSetValue == null) return;

            int added = 0;
            for (int i = 0; i < scores.Length; i++)
            {
                if (sortedSetValue.ZAdd(scores[i], args.Bytes(3 + i * 2))) added++;
            }

            replies.AppendInteger(added);
        }

        /// <summary>
        /// ZREM key member [member ...]: the number removed.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleZremCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 3)
            {
                RespReplies.WrongArguments(replies, "zrem");
                return;
            }

            SortedSetValue? sortedSetValue = Find(args.String(1), replies, out bool failed);
            if (failed) return;
            if (sortedSetValue == null)
            {
                replies.AppendInteger(0);
                return;
            }

            byte[][] members = new byte[args.Count - 2][];
            for (int i = 2; i < args.Count; i++) members[i - 2] = args.Bytes(i);
            replies.AppendInteger(sortedSetValue.ZRem(members));
        }

        /// <summary>
        /// ZSCORE key member: the score as a bulk string, or a null bulk string.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleZscoreCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 3)
            {
                RespReplies.WrongArguments(replies, "zscore");
                return;
            }

            SortedSetValue? sortedSetValue = Find(args.String(1), replies, out bool failed);
            if (failed) return;
            double? score = sortedSetValue?.ZScore(args.Bytes(2));
            if (score.HasValue) RespReplies.BulkScore(replies, score.Value);
            else replies.AppendNullBulk();
        }

        /// <summary>
        /// ZCARD key: the number of members.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleZcardCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "zcard");
                return;
            }

            SortedSetValue? sortedSetValue = Find(args.String(1), replies, out bool failed);
            if (failed) return;
            replies.AppendInteger(sortedSetValue?.ZCard() ?? 0);
        }

        /// <summary>
        /// ZRANGE key start stop [WITHSCORES]: the members by rank, each followed by its score when asked.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleZrangeCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 4)
            {
                RespReplies.WrongArguments(replies, "zrange");
                return;
            }

            if (!args.TryGetIndex(2, out int start) || !args.TryGetIndex(3, out int stop))
            {
                RespReplies.Error(replies, RespReplies.NotInteger);
                return;
            }

            bool withScores = args.Count > 4 && args.Is(4, "WITHSCORES");
            SortedSetValue? sortedSetValue = Find(args.String(1), replies, out bool failed);
            if (failed) return;
            if (sortedSetValue == null)
            {
                replies.AppendArrayHeader(0);
                return;
            }

            List<KeyValuePair<byte[], double>> range = sortedSetValue.ZRange(start, stop);
            replies.AppendArrayHeader(withScores ? range.Count * 2 : range.Count);
            foreach (KeyValuePair<byte[], double> entry in range)
            {
                replies.AppendBulk(entry.Key);
                if (withScores) RespReplies.BulkScore(replies, entry.Value);
            }
        }

        /// <summary>
        /// ZINCRBY key increment member: the new score as a bulk string.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleZincrbyCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 4)
            {
                RespReplies.WrongArguments(replies, "zincrby");
                return;
            }

            if (!args.TryGetDouble(2, out double increment))
            {
                RespReplies.Error(replies, RespReplies.NotFloat);
                return;
            }

            SortedSetValue? sortedSetValue = GetOrCreate(args.String(1), replies);
            if (sortedSetValue == null) return;

            byte[] member = args.Bytes(3);
            double current = sortedSetValue.ZScore(member) ?? 0;
            if (double.IsNaN(current + increment))
            {
                RespReplies.Error(replies, "ERR resulting score is not a number (NaN)");
                return;
            }

            RespReplies.BulkScore(replies, sortedSetValue.ZIncrBy(increment, member));
        }

        #endregion


        #region Private-Methods

        private SortedSetValue? Find(string key, RespReplyBuffer replies, out bool failed)
        {
            failed = false;
            if (!_Storage.TryGetValue(key, out RedisValue value) || value.IsExpired) return null;
            if (value is SortedSetValue sortedSetValue) return sortedSetValue;

            RespReplies.Error(replies, RespReplies.WrongType);
            failed = true;
            return null;
        }

        private SortedSetValue? GetOrCreate(string key, RespReplyBuffer replies)
        {
            SortedSetValue? existing = Find(key, replies, out bool failed);
            if (failed) return null;
            if (existing != null) return existing;

            SortedSetValue created = new SortedSetValue();
            _Storage.AddOrUpdate(key, created, (k, v) => created);
            return created;
        }

        #endregion

    }
}
