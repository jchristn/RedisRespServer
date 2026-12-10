namespace Redish.Server.Storage
{
    using System;
    using System.Threading;

    /// <summary>
    /// A database selected on the current thread by <see cref="KeyspaceRouter.Select"/>; disposing restores the
    /// previous selection.
    /// </summary>
    public sealed class DatabaseSelection : IDisposable
    {

        #region Private-Members

        private readonly ThreadLocal<int> _Current;
        private readonly int _Previous;
        private bool _Disposed;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="DatabaseSelection"/> class.
        /// </summary>
        /// <param name="current">The router's per-thread selection.</param>
        /// <param name="previous">The selection to restore.</param>
        internal DatabaseSelection(ThreadLocal<int> current, int previous)
        {
            _Current = current;
            _Previous = previous;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Restores the previous selection.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Current.Value = _Previous;
        }

        #endregion

    }
}
