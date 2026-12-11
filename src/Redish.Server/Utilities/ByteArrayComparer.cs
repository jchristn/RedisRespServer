namespace Redish.Server.Utilities
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Compares byte arrays by content: equality and hashing for dictionary and set keys, and Redis's ordering
    /// (unsigned lexicographic, as <c>memcmp</c> then length, so a prefix sorts first) for members with equal scores.
    /// </summary>
    public sealed class ByteArrayComparer : IEqualityComparer<byte[]>, IComparer<byte[]>
    {

        #region Public-Members

        /// <summary>
        /// Gets the shared instance.
        /// </summary>
        public static ByteArrayComparer Instance { get; } = new ByteArrayComparer();

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ByteArrayComparer"/> class. Use <see cref="Instance"/>.
        /// </summary>
        private ByteArrayComparer()
        {
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets whether two arrays hold the same bytes.
        /// </summary>
        /// <param name="x">The first array, or null.</param>
        /// <param name="y">The second array, or null.</param>
        /// <returns>True when both are null or hold the same bytes.</returns>
        public bool Equals(byte[]? x, byte[]? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x == null || y == null) return false;
            return x.AsSpan().SequenceEqual(y);
        }

        /// <summary>
        /// Gets a hash of the array's bytes.
        /// </summary>
        /// <param name="obj">The array.</param>
        /// <returns>The hash code.</returns>
        /// <exception cref="ArgumentNullException">Thrown when obj is null.</exception>
        public int GetHashCode(byte[] obj)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            HashCode hash = new HashCode();
            hash.AddBytes(obj);
            return hash.ToHashCode();
        }

        /// <summary>
        /// Orders two arrays as Redis orders members: byte by byte as unsigned values, and a prefix before the longer
        /// array.
        /// </summary>
        /// <param name="x">The first array, or null (sorts first).</param>
        /// <param name="y">The second array, or null (sorts first).</param>
        /// <returns>Negative, zero, or positive, as x sorts before, with, or after y.</returns>
        public int Compare(byte[]? x, byte[]? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return -1;
            if (y == null) return 1;
            return x.AsSpan().SequenceCompareTo(y);
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
