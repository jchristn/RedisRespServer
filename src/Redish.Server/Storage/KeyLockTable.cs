namespace Redish.Server.Storage
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// Striped locks that make each command atomic with respect to the keys it names, as Redis's single thread does.
    /// </summary>
    /// <remarks>
    /// A key maps to one of <see cref="StripeCount"/> stripes by a hash of its database and name. A command takes the
    /// stripes of all its keys in ascending order, so two commands can never deadlock. Locks are reentrant (Monitor),
    /// and are held only while a command runs, never across network writes.
    /// </remarks>
    public sealed class KeyLockTable
    {

        #region Public-Members

        /// <summary>
        /// The number of stripes.
        /// </summary>
        public const int StripeCount = 4096;

        #endregion


        #region Private-Members

        private readonly object[] _Stripes;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="KeyLockTable"/> class.
        /// </summary>
        public KeyLockTable()
        {
            _Stripes = new object[StripeCount];
            for (int i = 0; i < StripeCount; i++) _Stripes[i] = new object();
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets the stripe a key maps to.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <param name="key">The key.</param>
        /// <returns>The stripe index.</returns>
        public int StripeOf(int database, string key)
        {
            ulong hash = KeyHash.Compute(key) ^ ((ulong)database * 0x9E3779B97F4A7C15UL);
            return (int)(hash & (StripeCount - 1));
        }

        /// <summary>
        /// Takes the locks for a set of keys in one database.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <param name="keys">The keys.</param>
        /// <returns>A scope that releases the locks when disposed.</returns>
        public KeyLockScope Acquire(int database, IEnumerable<string> keys)
        {
            if (keys is IReadOnlyList<string> list)
            {
                if (list.Count == 1) return AcquireOne(database, list[0]);

                // Stripes are taken in ascending order, each once, so two commands never wait on each other in a cycle.
                int[] sorted = new int[list.Count];
                for (int i = 0; i < sorted.Length; i++) sorted[i] = StripeOf(database, list[i]);
                Array.Sort(sorted);
                return Enter(Distinct(sorted));
            }

            SortedSet<int> stripes = new SortedSet<int>();
            foreach (string key in keys) stripes.Add(StripeOf(database, key));
            return Enter(stripes);
        }

        /// <summary>
        /// Takes the lock for one key.
        /// </summary>
        /// <param name="database">The database index.</param>
        /// <param name="key">The key.</param>
        /// <returns>A scope that releases the lock when disposed.</returns>
        public KeyLockScope AcquireOne(int database, string key)
        {
            object gate = _Stripes[StripeOf(database, key)];
            Monitor.Enter(gate);
            return new KeyLockScope(gate);
        }

        /// <summary>
        /// Takes every lock, for commands that act on whole databases (FLUSHDB, FLUSHALL).
        /// </summary>
        /// <returns>A scope that releases the locks when disposed.</returns>
        public KeyLockScope AcquireAll()
        {
            List<int> all = new List<int>(StripeCount);
            for (int i = 0; i < StripeCount; i++) all.Add(i);
            return Enter(all);
        }

        #endregion


        #region Private-Methods

        private static IEnumerable<int> Distinct(int[] sorted)
        {
            int previous = -1;
            foreach (int stripe in sorted)
            {
                if (stripe == previous) continue;
                previous = stripe;
                yield return stripe;
            }
        }

        private KeyLockScope Enter(IEnumerable<int> stripes)
        {
            List<object> taken = new List<object>();
            try
            {
                foreach (int stripe in stripes)
                {
                    object gate = _Stripes[stripe];
                    Monitor.Enter(gate);
                    taken.Add(gate);
                }
            }
            catch
            {
                for (int i = taken.Count - 1; i >= 0; i--) Monitor.Exit(taken[i]);
                throw;
            }

            return new KeyLockScope(taken);
        }

        #endregion

    }
}
