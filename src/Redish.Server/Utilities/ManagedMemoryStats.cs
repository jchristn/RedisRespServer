namespace Redish.Server.Utilities
{
    /// <summary>
    /// Snapshot of managed memory statistics reported by the garbage collector.
    /// </summary>
    public class ManagedMemoryStats
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the number of bytes currently thought to be allocated on the managed heap.
        /// </summary>
        public long TotalMemory { get; set; }

        /// <summary>
        /// Gets or sets the number of generation 0 collections that have occurred.
        /// </summary>
        public int Gen0Collections { get; set; }

        /// <summary>
        /// Gets or sets the number of generation 1 collections that have occurred.
        /// </summary>
        public int Gen1Collections { get; set; }

        /// <summary>
        /// Gets or sets the number of generation 2 collections that have occurred.
        /// </summary>
        public int Gen2Collections { get; set; }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        #endregion


        #region Private-Methods

        #endregion

    }
}
