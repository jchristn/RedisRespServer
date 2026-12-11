namespace Redish.Server.Models
{
    using System;
    using System.Collections.Generic;
    using RedisResp;

    /// <summary>
    /// Represents a Redis list: an ordered sequence of byte arrays.
    /// </summary>
    /// <remarks>
    /// Elements are immutable once stored: a pending reply may hold one by reference.
    /// </remarks>
    public class ListValue : RedisValue
    {

        #region Public-Members

        /// <summary>
        /// Gets the type of this Redis value.
        /// </summary>
        /// <value>Always <see cref="RedisValueType.List"/>.</value>
        public override RedisValueType Type => RedisValueType.List;

        /// <summary>
        /// Gets the elements, head first.
        /// </summary>
        public List<byte[]> Elements { get; private set; }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new empty list.
        /// </summary>
        public ListValue()
        {
            Elements = new List<byte[]>();
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets the number of elements.
        /// </summary>
        /// <returns>The length.</returns>
        public int LLen()
        {
            return Elements.Count;
        }

        /// <summary>
        /// Appends values to the tail, in order.
        /// </summary>
        /// <param name="values">The values, kept without copies.</param>
        /// <returns>The new length.</returns>
        /// <exception cref="ArgumentNullException">Thrown when values is null.</exception>
        public int RPush(params byte[][] values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            Elements.AddRange(values);
            return Elements.Count;
        }

        /// <summary>
        /// Inserts values at the head one at a time, as Redis does, so the last value ends up first.
        /// </summary>
        /// <param name="values">The values, kept without copies.</param>
        /// <returns>The new length.</returns>
        /// <exception cref="ArgumentNullException">Thrown when values is null.</exception>
        public int LPush(params byte[][] values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            byte[][] reversed = new byte[values.Length][];
            for (int i = 0; i < values.Length; i++) reversed[i] = values[values.Length - 1 - i];
            Elements.InsertRange(0, reversed);
            return Elements.Count;
        }

        /// <summary>
        /// Removes and returns the tail element.
        /// </summary>
        /// <returns>The element, or null when the list is empty.</returns>
        public byte[]? RPop()
        {
            if (Elements.Count == 0) return null;
            byte[] value = Elements[Elements.Count - 1];
            Elements.RemoveAt(Elements.Count - 1);
            return value;
        }

        /// <summary>
        /// Removes and returns the head element.
        /// </summary>
        /// <returns>The element, or null when the list is empty.</returns>
        public byte[]? LPop()
        {
            if (Elements.Count == 0) return null;
            byte[] value = Elements[0];
            Elements.RemoveAt(0);
            return value;
        }

        /// <summary>
        /// Gets the elements from start to stop, inclusive; negative indexes count from the tail, and out-of-range
        /// indexes are clamped.
        /// </summary>
        /// <param name="start">The first index.</param>
        /// <param name="stop">The last index.</param>
        /// <returns>The elements (the stored arrays).</returns>
        public byte[][] LRange(int start, int stop)
        {
            int count = Elements.Count;
            if (count == 0) return Array.Empty<byte[]>();

            if (start < 0) start = count + start;
            if (stop < 0) stop = count + stop;
            start = Math.Max(0, Math.Min(start, count - 1));
            stop = Math.Max(0, Math.Min(stop, count - 1));
            if (start > stop) return Array.Empty<byte[]>();

            byte[][] result = new byte[stop - start + 1][];
            for (int i = start; i <= stop; i++) result[i - start] = Elements[i];
            return result;
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
