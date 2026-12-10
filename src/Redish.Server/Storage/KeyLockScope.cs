namespace Redish.Server.Storage
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// Locks taken from a <see cref="KeyLockTable"/>; disposing releases them, on the thread that took them.
    /// </summary>
    public sealed class KeyLockScope : IDisposable
    {

        #region Private-Members

        private List<object>? _Taken;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="KeyLockScope"/> class.
        /// </summary>
        /// <param name="taken">The lock objects held, in the order they were taken.</param>
        internal KeyLockScope(List<object> taken)
        {
            _Taken = taken;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Releases the locks in reverse order.
        /// </summary>
        public void Dispose()
        {
            List<object>? taken = _Taken;
            _Taken = null;
            if (taken == null) return;
            for (int i = taken.Count - 1; i >= 0; i--) Monitor.Exit(taken[i]);
        }

        #endregion

    }
}
