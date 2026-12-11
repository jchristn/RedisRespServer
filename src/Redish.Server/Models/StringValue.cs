namespace Redish.Server.Models
{
    using System;
    using System.Text;
    using RedisResp;
    using Redish.Server.Utilities;

    /// <summary>
    /// Represents a Redis string value: a byte array, binary safe.
    /// </summary>
    /// <remarks>
    /// The array is immutable once stored: a reply may hold it by reference until the batch's replies are flushed
    /// (<c>RespReplyBuffer.AppendBulk</c> does so for 64 KiB and up), so every change (<see cref="Append"/>,
    /// <see cref="SetRange"/>, the counters) replaces <see cref="Data"/> with a new array and never writes into the
    /// old one.
    /// </remarks>
    public class StringValue : RedisValue
    {

        #region Public-Members

        /// <summary>
        /// Gets the type of this Redis value.
        /// </summary>
        /// <value>Always <see cref="RedisValueType.String"/>.</value>
        public override RedisValueType Type => RedisValueType.String;

        /// <summary>
        /// Gets or sets the bytes. Never null (empty when not set). Treat the array as immutable: assign a new one to
        /// change the value.
        /// </summary>
        public byte[] Data
        {
            get { return _Data; }
            set { _Data = value ?? Array.Empty<byte>(); }
        }

        #endregion


        #region Private-Members

        private byte[] _Data = Array.Empty<byte>();

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new empty string value.
        /// </summary>
        public StringValue()
        {
        }

        /// <summary>
        /// Initializes a new string value holding an array, which it keeps (no copy).
        /// </summary>
        /// <param name="data">The bytes; null is stored as empty.</param>
        public StringValue(byte[]? data)
        {
            Data = data ?? Array.Empty<byte>();
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Increments the value, which must be a 64-bit integer, by one.
        /// </summary>
        /// <returns>The new value.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the value is not an integer.</exception>
        /// <exception cref="OverflowException">Thrown when the result would overflow.</exception>
        public long Increment()
        {
            return IncrementBy(1);
        }

        /// <summary>
        /// Decrements the value, which must be a 64-bit integer, by one.
        /// </summary>
        /// <returns>The new value.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the value is not an integer.</exception>
        /// <exception cref="OverflowException">Thrown when the result would overflow.</exception>
        public long Decrement()
        {
            return IncrementBy(-1);
        }

        /// <summary>
        /// Adds to the value, which must be a 64-bit integer by Redis's rules, and stores the result in a new array.
        /// </summary>
        /// <param name="increment">The amount to add.</param>
        /// <returns>The new value.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the value is not an integer.</exception>
        /// <exception cref="OverflowException">Thrown when the result would overflow.</exception>
        public long IncrementBy(long increment)
        {
            if (!RedisNumber.TryParseInt64(_Data, out long current)) throw new InvalidOperationException("value is not an integer or out of range");
            if ((increment < 0 && current < 0 && increment < long.MinValue - current)
                || (increment > 0 && current > 0 && increment > long.MaxValue - current))
            {
                throw new OverflowException("increment or decrement would overflow");
            }

            long result = current + increment;
            _Data = RedisNumber.ToBytes(result);
            return result;
        }

        /// <summary>
        /// Appends bytes, storing the result in a new array.
        /// </summary>
        /// <param name="bytes">The bytes to append; null appends nothing.</param>
        /// <returns>The new length.</returns>
        public int Append(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length == 0) return _Data.Length;
            byte[] combined = GC.AllocateUninitializedArray<byte>(_Data.Length + bytes.Length);
            _Data.AsSpan().CopyTo(combined);
            bytes.CopyTo(combined.AsSpan(_Data.Length));
            _Data = combined;
            return combined.Length;
        }

        /// <summary>
        /// Overwrites bytes at an offset, padding with zero bytes when the offset is past the end, and stores the
        /// result in a new array, as Redis's SETRANGE does.
        /// </summary>
        /// <param name="offset">The offset, zero or more.</param>
        /// <param name="bytes">The bytes to write.</param>
        /// <returns>The new length.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when offset is negative.</exception>
        public int SetRange(int offset, ReadOnlySpan<byte> bytes)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (bytes.Length == 0) return _Data.Length;

            int length = Math.Max(_Data.Length, offset + bytes.Length);
            byte[] updated = new byte[length];
            _Data.AsSpan().CopyTo(updated);
            bytes.CopyTo(updated.AsSpan(offset));
            _Data = updated;
            return length;
        }

        /// <summary>
        /// Returns the bytes decoded as UTF-8, for display.
        /// </summary>
        /// <returns>The text.</returns>
        public override string ToString()
        {
            return Encoding.UTF8.GetString(_Data);
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
