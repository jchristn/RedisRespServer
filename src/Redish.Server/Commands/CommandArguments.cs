namespace Redish.Server.Commands
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Text;
    using RedisResp;
    using Redish.Server.Utilities;

    /// <summary>
    /// The arguments of one request, read from the library's <see cref="RespRequest"/> view without copies: spans for
    /// parsing, Latin-1 strings for names, keys, and options, and owned byte arrays for values to store.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Valid only while the request is (until the batch's <c>RequestsParsed</c>): anything kept must come from
    /// <see cref="Bytes"/> or <see cref="String"/>.
    /// </para>
    /// <para>
    /// Keys stay strings, decoded as Latin-1 (one character per byte, so every byte sequence round-trips exactly): they
    /// are small, and are used as dictionary keys, for glob matching, ACL key patterns, lock striping, and the SQLite
    /// key column. Values never go through a string: handlers store <see cref="Bytes"/>, which takes the library's array
    /// when the argument has one (16 KiB and up) and otherwise makes one exact copy.
    /// </para>
    /// <para>
    /// The indexer returns <see cref="String"/>, so the command table can read the command name and key positions.
    /// </para>
    /// </remarks>
    public sealed class CommandArguments : IReadOnlyList<string>
    {

        #region Public-Members

        /// <summary>
        /// Gets the number of arguments, the command name included.
        /// </summary>
        public int Count
        {
            get { return _Count; }
        }

        /// <summary>
        /// Gets an argument as a Latin-1 string, as <see cref="String"/> does.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The argument's characters, one per byte.</returns>
        public string this[int index]
        {
            get { return String(index); }
        }

        #endregion


        #region Private-Members

        private readonly RespRequest _Request;
        private readonly int _Count;
        private readonly string?[] _Strings;
        private byte[]?[]? _Taken;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="CommandArguments"/> class over a request.
        /// </summary>
        /// <param name="request">The request view.</param>
        /// <exception cref="ArgumentNullException">Thrown when request is null.</exception>
        public CommandArguments(RespRequest request)
        {
            _Request = request ?? throw new ArgumentNullException(nameof(request));
            _Count = request.Count;
            _Strings = new string?[_Count];
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets an argument's bytes. Valid only while the request is.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public ReadOnlySpan<byte> Span(int index)
        {
            return _Request[index];
        }

        /// <summary>
        /// Gets an argument's length in bytes.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The length.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public int Length(int index)
        {
            return _Request[index].Length;
        }

        /// <summary>
        /// Gets an argument as a string of one character per byte (Latin-1), decoded once and cached. Use it for command
        /// names, keys, field names, and options; never for values to store.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The string.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public string String(int index)
        {
            if ((uint)index >= (uint)_Count) throw new ArgumentOutOfRangeException(nameof(index));
            string? cached = _Strings[index];
            if (cached != null) return cached;

            // Latin-1: one char per byte, so any byte sequence round-trips exactly (see the class remarks).
            cached = Encoding.Latin1.GetString(_Request[index]);
            _Strings[index] = cached;
            return cached;
        }

        /// <summary>
        /// Gets an argument as an array the caller owns, for storing. The library's array is taken when the argument
        /// has its own (16 KiB and up); otherwise the bytes are copied once. A second call for the same index returns
        /// the same array. Stored arrays must never change: replace them instead.
        /// </summary>
        /// <param name="index">The argument index, 0 for the command.</param>
        /// <returns>The bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public byte[] Bytes(int index)
        {
            if ((uint)index >= (uint)_Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (_Taken == null) _Taken = new byte[]?[_Count];
            byte[]? taken = _Taken[index];
            if (taken != null) return taken;

            taken = _Request.TakeArgument(index);
            _Taken[index] = taken;
            return taken;
        }

        /// <summary>
        /// Gets whether an argument equals a keyword, ignoring ASCII case, without decoding it.
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <param name="keyword">The keyword, ASCII.</param>
        /// <returns>True when they match.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public bool Is(int index, string keyword)
        {
            ReadOnlySpan<byte> bytes = _Request[index];
            if (bytes.Length != keyword.Length) return false;
            for (int i = 0; i < bytes.Length; i++)
            {
                int a = bytes[i];
                int b = keyword[i];
                if (a >= 'a' && a <= 'z') a -= 32;
                if (b >= 'a' && b <= 'z') b -= 32;
                if (a != b) return false;
            }

            return true;
        }

        /// <summary>
        /// Parses an argument as a 64-bit integer with Redis's rules (see <see cref="RedisNumber.TryParseInt64"/>).
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <param name="value">The value when parsed.</param>
        /// <returns>True when the argument is an integer in range.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public bool TryGetInt64(int index, out long value)
        {
            return RedisNumber.TryParseInt64(_Request[index], out value);
        }

        /// <summary>
        /// Parses an argument as a 32-bit integer with Redis's rules; a value outside the 32-bit range fails.
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <param name="value">The value when parsed.</param>
        /// <returns>True when the argument is an integer in range.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public bool TryGetInt32(int index, out int value)
        {
            value = 0;
            if (!RedisNumber.TryParseInt64(_Request[index], out long parsed) || parsed < int.MinValue || parsed > int.MaxValue) return false;
            value = (int)parsed;
            return true;
        }

        /// <summary>
        /// Parses an argument as a 64-bit integer and clamps it to the 32-bit range, as an index into a list or string
        /// (Redis takes a 64-bit index, so a larger one is past the end rather than an error).
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <param name="value">The clamped value when parsed.</param>
        /// <returns>True when the argument is an integer in range.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public bool TryGetIndex(int index, out int value)
        {
            value = 0;
            if (!RedisNumber.TryParseInt64(_Request[index], out long parsed)) return false;
            value = (int)Math.Clamp(parsed, int.MinValue, int.MaxValue);
            return true;
        }

        /// <summary>
        /// Parses an argument as a double with Redis's rules (see <see cref="RedisNumber.TryParseDouble"/>).
        /// </summary>
        /// <param name="index">The argument index.</param>
        /// <param name="value">The value when parsed.</param>
        /// <returns>True when the argument is a number.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the index is out of range.</exception>
        public bool TryGetDouble(int index, out double value)
        {
            return RedisNumber.TryParseDouble(_Request[index], out value);
        }

        /// <summary>
        /// Enumerates the arguments as Latin-1 strings.
        /// </summary>
        /// <returns>The enumerator.</returns>
        public IEnumerator<string> GetEnumerator()
        {
            for (int i = 0; i < _Count; i++) yield return String(i);
        }

        /// <summary>
        /// Enumerates the arguments as Latin-1 strings.
        /// </summary>
        /// <returns>The enumerator.</returns>
        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
