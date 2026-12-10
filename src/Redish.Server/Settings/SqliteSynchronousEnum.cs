namespace Redish.Server.Settings
{
    /// <summary>
    /// How durably SQLite storage writes each commit.
    /// </summary>
    public enum SqliteSynchronousEnum
    {
        /// <summary>
        /// WAL with <c>synchronous=NORMAL</c>: an acknowledged write survives a crash of the Redish process; the last
        /// commits before a power loss or operating system crash may be lost.
        /// </summary>
        Normal,

        /// <summary>
        /// WAL with <c>synchronous=FULL</c>: an acknowledged write also survives power loss. Slower.
        /// </summary>
        Full,
    }
}
