namespace Redish.Server.Handlers
{
    using System;
    using System.Globalization;
    using RedisResp;
    using Redish.Server.Commands;
    using Redish.Server.Models;
    using Redish.Server.Storage;
    using Redish.Server.Utilities;
    using SyslogLogging;

    /// <summary>
    /// Handles Redis string commands (GET, SET, MGET, MSET, APPEND, SETRANGE, GETRANGE, STRLEN, and the counters).
    /// </summary>
    /// <remarks>
    /// Values are byte arrays end to end: SET stores the array taken from the request (the library's own array for a
    /// value of 16 KiB or more, so nothing is copied), and GET appends the stored array to the reply, which holds it
    /// by reference from 64 KiB. Stored arrays are therefore never changed: APPEND, SETRANGE, and the counters store a
    /// new array.
    /// </remarks>
    public class StringHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private const long MaxStringLength = 512L * 1024 * 1024;

        private readonly LoggingModule _Logging;
        private readonly StorageBase _Storage;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="StringHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="storage">The storage the commands act on.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public StringHandler(LoggingModule logging, StorageBase storage)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets a string value's bytes.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The stored array (do not change it), or null when the key is missing, expired, or not a string.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        public byte[]? Get(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (_Storage.TryGetValue(key, out RedisValue redisValue) && !redisValue.IsExpired && redisValue is StringValue stringValue)
            {
                return stringValue.Data;
            }

            return null;
        }

        /// <summary>
        /// Sets a string value, replacing any value of any type. The array is kept without a copy and must not change
        /// afterwards.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="value">The bytes.</param>
        /// <exception cref="ArgumentNullException">Thrown when key or value is null.</exception>
        public void Set(string key, byte[] value)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (value == null) throw new ArgumentNullException(nameof(value));
            StringValue stringValue = new StringValue(value);
            _Storage.AddOrUpdate(key, stringValue, (k, v) => stringValue);
        }

        /// <summary>
        /// GET key: the stored bytes, or null.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleGetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 2)
            {
                RespReplies.WrongArguments(replies, "get");
                return;
            }

            byte[]? value = Get(args.String(1));
            if (value != null) replies.AppendBulk(value);
            else replies.AppendNull();
        }

        /// <summary>
        /// SET key value: stores the value's array as taken from the request.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleSetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 3)
            {
                RespReplies.WrongArguments(replies, "set");
                return;
            }

            Set(args.String(1), args.Bytes(2));
            RespReplies.Status(replies, "OK");
        }

        /// <summary>
        /// MGET key [key ...]: an array of the values, null for a missing key.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleMgetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 2)
            {
                RespReplies.WrongArguments(replies, "mget");
                return;
            }

            replies.AppendArrayHeader(args.Count - 1);
            for (int i = 1; i < args.Count; i++)
            {
                byte[]? value = Get(args.String(i));
                if (value != null) replies.AppendBulk(value);
                else replies.AppendNull();
            }
        }

        /// <summary>
        /// MSET key value [key value ...].
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleMsetCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count < 3 || (args.Count - 1) % 2 != 0)
            {
                RespReplies.WrongArguments(replies, "mset");
                return;
            }

            for (int i = 1; i < args.Count; i += 2) Set(args.String(i), args.Bytes(i + 1));
            RespReplies.Status(replies, "OK");
        }

        /// <summary>
        /// INCRBYFLOAT key increment: the new value, formatted G17, stored as its text.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleIncrByFloatCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 3)
            {
                RespReplies.WrongArguments(replies, "incrbyfloat");
                return;
            }

            string key = args.String(1);
            if (!args.TryGetDouble(2, out double increment))
            {
                RespReplies.Error(replies, RespReplies.NotFloat);
                return;
            }

            byte[]? current = Get(key);
            double currentValue = 0;
            if (current != null && !RedisNumber.TryParseDouble(current, out currentValue))
            {
                RespReplies.Error(replies, RespReplies.NotFloat);
                return;
            }

            double newValue = currentValue + increment;
            if (double.IsNaN(newValue) || double.IsInfinity(newValue))
            {
                RespReplies.Error(replies, "ERR increment would produce NaN or Infinity");
                return;
            }

            string text = newValue.ToString("G17", CultureInfo.InvariantCulture);
            Set(key, System.Text.Encoding.ASCII.GetBytes(text));
            RespReplies.G17Double(replies, text);
        }

        /// <summary>
        /// STRLEN key: the value's length in bytes, 0 when missing.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleStrlenCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "strlen");
                return;
            }

            byte[]? value = Get(args.String(1));
            replies.AppendInteger(value?.Length ?? 0);
        }

        /// <summary>
        /// GETRANGE key start end: the bytes from start to end, inclusive; negative offsets count from the end.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleGetrangeCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 4)
            {
                RespReplies.WrongArguments(replies, "getrange");
                return;
            }

            if (!args.TryGetIndex(2, out int start) || !args.TryGetIndex(3, out int end))
            {
                RespReplies.Error(replies, RespReplies.NotInteger);
                return;
            }

            byte[] value = Get(args.String(1)) ?? Array.Empty<byte>();
            replies.AppendBulk(GetRange(value, start, end));
        }

        /// <summary>
        /// APPEND key value: appends to the value (creating it), storing a new array; replies with the new length.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleAppendCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 3)
            {
                RespReplies.WrongArguments(replies, "append");
                return;
            }

            string key = args.String(1);
            if (_Storage.TryGetValue(key, out RedisValue existing) && !existing.IsExpired)
            {
                if (!(existing is StringValue stringValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                if ((long)stringValue.Data.Length + args.Length(2) > MaxStringLength)
                {
                    RespReplies.Error(replies, "ERR string exceeds maximum allowed size (proto-max-bulk-len)");
                    return;
                }

                // Never in place: a pending reply may still hold the old array.
                replies.AppendInteger(stringValue.Append(args.Span(2)));
                return;
            }

            byte[] value = args.Bytes(2);
            Set(key, value);
            replies.AppendInteger(value.Length);
        }

        /// <summary>
        /// SETRANGE key offset value: overwrites bytes at an offset (padding with zero bytes), storing a new array;
        /// replies with the new length.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleSetrangeCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 4)
            {
                RespReplies.WrongArguments(replies, "setrange");
                return;
            }

            if (!args.TryGetInt64(2, out long offset))
            {
                RespReplies.Error(replies, RespReplies.NotInteger);
                return;
            }

            if (offset < 0)
            {
                RespReplies.Error(replies, "ERR offset is out of range");
                return;
            }

            string key = args.String(1);
            int length = args.Length(3);
            StringValue? stringValue = null;
            if (_Storage.TryGetValue(key, out RedisValue existing) && !existing.IsExpired)
            {
                stringValue = existing as StringValue;
                if (stringValue == null)
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }
            }

            if (length == 0)
            {
                replies.AppendInteger(stringValue?.Data.Length ?? 0);
                return;
            }

            if (offset + length > MaxStringLength)
            {
                RespReplies.Error(replies, "ERR string exceeds maximum allowed size (proto-max-bulk-len)");
                return;
            }

            if (stringValue == null)
            {
                stringValue = new StringValue();
                StringValue created = stringValue;
                _Storage.AddOrUpdate(key, created, (k, v) => created);
            }

            // Never in place: a pending reply may still hold the old array.
            replies.AppendInteger(stringValue.SetRange((int)offset, args.Span(3)));
        }

        /// <summary>
        /// INCR key.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleIncrCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "incr");
                return;
            }

            AddToCounter(args.String(1), 1, replies);
        }

        /// <summary>
        /// INCRBY key increment.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleIncrByCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 3)
            {
                RespReplies.WrongArguments(replies, "incrby");
                return;
            }

            if (!args.TryGetInt64(2, out long increment))
            {
                RespReplies.Error(replies, RespReplies.NotInteger);
                return;
            }

            AddToCounter(args.String(1), increment, replies);
        }

        /// <summary>
        /// DECR key.
        /// </summary>
        /// <param name="args">The request.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleDecrCommand(CommandArguments args, RespReplyBuffer replies)
        {
            if (args.Count != 2)
            {
                RespReplies.WrongArguments(replies, "decr");
                return;
            }

            AddToCounter(args.String(1), -1, replies);
        }

        #endregion


        #region Private-Methods

        private void AddToCounter(string key, long increment, RespReplyBuffer replies)
        {
            if (_Storage.TryGetValue(key, out RedisValue? existingValue))
            {
                if (!(existingValue is StringValue stringValue))
                {
                    RespReplies.Error(replies, RespReplies.WrongType);
                    return;
                }

                try
                {
                    // IncrementBy stores a new array: a pending reply may still hold the old one.
                    replies.AppendInteger(stringValue.IncrementBy(increment));
                }
                catch (OverflowException)
                {
                    RespReplies.Error(replies, "ERR increment or decrement would overflow");
                }
                catch (InvalidOperationException)
                {
                    RespReplies.Error(replies, RespReplies.NotInteger);
                }

                return;
            }

            Set(key, RedisNumber.ToBytes(increment));
            replies.AppendInteger(increment);
        }

        private static ReadOnlySpan<byte> GetRange(byte[] value, int start, int end)
        {
            int len = value.Length;
            if (len == 0) return ReadOnlySpan<byte>.Empty;

            if (start < 0) start = len + start;
            if (end < 0) end = len + end;
            start = Math.Max(0, Math.Min(start, len - 1));
            end = Math.Max(0, Math.Min(end, len - 1));
            if (start > end) return ReadOnlySpan<byte>.Empty;
            return new ReadOnlySpan<byte>(value, start, end - start + 1);
        }

        #endregion

    }
}
