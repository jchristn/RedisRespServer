namespace Redish.Server.Commands
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What Redis says about one command or subcommand: arity, flags, ACL categories, and where its keys are.
    /// </summary>
    /// <remarks>
    /// Entries are copied from Redis 8.12.1's <c>COMMAND INFO</c>; a test compares them with the pinned Redis.
    /// Subcommands are named <c>container|subcommand</c> (for example <c>client|list</c>), as in Redis ACL rules.
    /// </remarks>
    public sealed class CommandInfo
    {

        #region Public-Members

        /// <summary>
        /// Gets the lowercase name, <c>container|subcommand</c> for a subcommand.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the arity: the exact argument count including the command name when positive, or the minimum when
        /// negative. A subcommand's arity counts the container word.
        /// </summary>
        public int Arity { get; }

        /// <summary>
        /// Gets the Redis command flags (for example <c>write</c>, <c>readonly</c>, <c>no_auth</c>).
        /// </summary>
        public IReadOnlyCollection<string> Flags { get; }

        /// <summary>
        /// Gets the ACL categories, without the leading <c>@</c>.
        /// </summary>
        public IReadOnlyCollection<string> Categories { get; }

        /// <summary>
        /// Gets the index of the first key argument, or 0 when the command takes no keys.
        /// </summary>
        public int FirstKey { get; }

        /// <summary>
        /// Gets the index of the last key argument; negative values count from the end (-1 is the last argument).
        /// </summary>
        public int LastKey { get; }

        /// <summary>
        /// Gets the step between key arguments.
        /// </summary>
        public int KeyStep { get; }

        /// <summary>
        /// Gets the container's name for a subcommand, or null.
        /// </summary>
        public string? Container { get; }

        /// <summary>
        /// Gets whether the command can change the keyspace.
        /// </summary>
        public bool IsWrite { get; }

        /// <summary>
        /// Gets whether the command can run before the connection has authenticated.
        /// </summary>
        public bool IsNoAuth { get; }

        /// <summary>
        /// Gets whether the command acts on a whole database rather than named keys (FLUSHDB, FLUSHALL).
        /// </summary>
        public bool IsKeyspaceWide { get; }

        #endregion


        #region Private-Members

        private readonly HashSet<string> _Categories;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="CommandInfo"/> class.
        /// </summary>
        /// <param name="name">Lowercase name, <c>container|subcommand</c> for a subcommand.</param>
        /// <param name="arity">Redis arity.</param>
        /// <param name="flags">Flags separated by <c>|</c>.</param>
        /// <param name="firstKey">First key index, or 0.</param>
        /// <param name="lastKey">Last key index (negative counts from the end).</param>
        /// <param name="keyStep">Key step.</param>
        /// <param name="categories">ACL categories without <c>@</c>, separated by <c>|</c>.</param>
        public CommandInfo(string name, int arity, string flags, int firstKey, int lastKey, int keyStep, string categories)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Arity = arity;
            Flags = Split(flags);
            _Categories = new HashSet<string>(Split(categories), StringComparer.Ordinal);
            Categories = _Categories;
            FirstKey = firstKey;
            LastKey = lastKey;
            KeyStep = keyStep;

            int bar = name.IndexOf('|');
            Container = bar > 0 ? name.Substring(0, bar) : null;

            List<string> flagList = (List<string>)Flags;
            IsWrite = flagList.Contains("write");
            IsNoAuth = flagList.Contains("no_auth");
            IsKeyspaceWide = name == "flushdb" || name == "flushall";
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets whether the command belongs to an ACL category.
        /// </summary>
        /// <param name="category">The category, without <c>@</c>.</param>
        /// <returns>True when the command is in the category.</returns>
        public bool HasCategory(string category)
        {
            return category == "all" || _Categories.Contains(category);
        }

        /// <summary>
        /// Gets whether an argument count (including the command name) satisfies the arity.
        /// </summary>
        /// <param name="argumentCount">The number of arguments including the command name.</param>
        /// <returns>True when the count is allowed.</returns>
        public bool AcceptsArgumentCount(int argumentCount)
        {
            return Arity >= 0 ? argumentCount == Arity : argumentCount >= -Arity;
        }

        /// <summary>
        /// Gets the indexes of the key arguments in a request.
        /// </summary>
        /// <param name="argumentCount">The number of arguments including the command name.</param>
        /// <returns>The key indexes, in order; empty when the command takes no keys.</returns>
        public List<int> GetKeyIndexes(int argumentCount)
        {
            List<int> indexes = new List<int>();
            if (FirstKey <= 0 || FirstKey >= argumentCount) return indexes;

            int last = LastKey < 0 ? argumentCount + LastKey : LastKey;
            if (last >= argumentCount) last = argumentCount - 1;
            int step = KeyStep < 1 ? 1 : KeyStep;
            for (int i = FirstKey; i <= last; i += step) indexes.Add(i);
            return indexes;
        }

        /// <summary>
        /// Adds the key arguments of a request to a list, without building an index list.
        /// </summary>
        /// <param name="args">The request: the command name followed by its arguments.</param>
        /// <param name="keys">The list to add the keys to.</param>
        public void AddKeys(IReadOnlyList<string> args, List<string> keys)
        {
            int argumentCount = args.Count;
            if (FirstKey <= 0 || FirstKey >= argumentCount) return;

            int last = LastKey < 0 ? argumentCount + LastKey : LastKey;
            if (last >= argumentCount) last = argumentCount - 1;
            int step = KeyStep < 1 ? 1 : KeyStep;
            for (int i = FirstKey; i <= last; i += step) keys.Add(args[i]);
        }

        #endregion


        #region Private-Methods

        private static List<string> Split(string value)
        {
            List<string> parts = new List<string>();
            if (string.IsNullOrEmpty(value)) return parts;
            foreach (string part in value.Split('|'))
            {
                if (part.Length > 0) parts.Add(part);
            }

            return parts;
        }

        #endregion

    }
}
