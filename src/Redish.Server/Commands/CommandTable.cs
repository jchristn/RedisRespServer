namespace Redish.Server.Commands
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The commands Redish implements, with Redis 8.12.1's arity, flags, ACL categories, and key positions.
    /// </summary>
    /// <remarks>
    /// Generated from <c>COMMAND INFO</c> on the pinned Redis (subcommands included); the
    /// <c>RedishCommandTable</c> test suite compares every entry with it. SENTINEL is not a Redis server command and
    /// is described by hand.
    /// </remarks>
    public static class CommandTable
    {

        #region Public-Members

        /// <summary>
        /// Gets Redis's ACL categories, in <c>ACL CAT</c> order.
        /// </summary>
        public static IReadOnlyList<string> AclCategories { get; } = new List<string>
        {
            "keyspace",
            "read",
            "write",
            "set",
            "sortedset",
            "list",
            "hash",
            "string",
            "array",
            "bitmap",
            "hyperloglog",
            "geo",
            "stream",
            "pubsub",
            "admin",
            "fast",
            "slow",
            "blocking",
            "dangerous",
            "connection",
            "transaction",
            "scripting",
            "bloom",
            "cuckoo",
            "cms",
            "topk",
            "tdigest",
            "search",
            "timeseries",
            "json"
        };

        /// <summary>
        /// Gets every entry, commands and subcommands.
        /// </summary>
        public static IReadOnlyList<CommandInfo> All { get; } = new List<CommandInfo>
        {
            new CommandInfo("ping", -1, "fast", 0, 0, 0, "fast|connection"),
            new CommandInfo("echo", 2, "loading|stale|fast", 0, 0, 0, "fast|connection"),
            new CommandInfo("get", 2, "readonly|fast", 1, 1, 1, "read|string|fast"),
            new CommandInfo("set", -3, "write|denyoom", 1, 1, 1, "write|string|slow"),
            new CommandInfo("del", -2, "write", 1, -1, 1, "keyspace|write|slow"),
            new CommandInfo("exists", -2, "readonly|fast", 1, -1, 1, "keyspace|read|fast"),
            new CommandInfo("keys", 2, "readonly", 0, 0, 0, "keyspace|read|slow|dangerous"),
            new CommandInfo("flushdb", -1, "write", 0, 0, 0, "keyspace|write|slow|dangerous"),
            new CommandInfo("flushall", -1, "write", 0, 0, 0, "keyspace|write|slow|dangerous"),
            new CommandInfo("auth", -2, "noscript|loading|stale|fast|no_auth|allow_busy", 0, 0, 0, "fast|connection"),
            new CommandInfo("info", -1, "loading|stale", 0, 0, 0, "slow|dangerous"),
            new CommandInfo("client", -2, "", 0, 0, 0, "slow"),
            new CommandInfo("client|getname", 2, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|trackinginfo", 2, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|unblock", -3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous|connection"),
            new CommandInfo("client|getredir", 2, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|reply", 3, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|no-evict", 3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous|connection"),
            new CommandInfo("client|no-touch", 3, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|kill", -3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous|connection"),
            new CommandInfo("client|help", 2, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|unpause", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous|connection"),
            new CommandInfo("client|pause", -3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous|connection"),
            new CommandInfo("client|caching", 3, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|setinfo", 4, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|info", 2, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|id", 2, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|setname", 3, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("client|list", -2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous|connection"),
            new CommandInfo("client|tracking", -3, "noscript|loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("config", -2, "", 0, 0, 0, "slow"),
            new CommandInfo("config|resetstat", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("config|set", -4, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("config|get", -3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("config|rewrite", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("config|help", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster", -2, "", 0, 0, 0, "slow"),
            new CommandInfo("cluster|slot-stats", -4, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|shards", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|myid", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|count-failure-reports", 3, "admin|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|help", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|meet", -4, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|countkeysinslot", 3, "stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|keyslot", 3, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|delslots", -3, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|getkeysinslot", 4, "stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|slots", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|bumpepoch", 2, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|nodes", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|delslotsrange", -4, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|forget", 3, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|reset", -2, "admin|noscript|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|migration", -4, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|syncslots", -3, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|setslot", -4, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|addslots", -3, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|info", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|set-config-epoch", 3, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|failover", -2, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|addslotsrange", -4, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|replicate", 3, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|slaves", 3, "admin|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|flushslots", 2, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|replicas", 3, "admin|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("cluster|myshardid", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|links", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("cluster|saveconfig", 2, "admin|stale|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("subscribe", -2, "denyoom|pubsub|noscript|loading|stale", 0, 0, 0, "pubsub|slow"),
            new CommandInfo("unsubscribe", -1, "pubsub|noscript|loading|stale", 0, 0, 0, "pubsub|slow"),
            new CommandInfo("publish", 3, "pubsub|loading|stale|fast", 0, 0, 0, "pubsub|fast"),
            new CommandInfo("hello", -1, "noscript|loading|stale|fast|no_auth|allow_busy", 0, 0, 0, "fast|connection"),
            new CommandInfo("command", -1, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("command|count", 2, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("command|getkeys", -3, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("command|getkeysandflags", -3, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("command|info", -2, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("command|docs", -2, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("command|help", 2, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("command|list", -2, "loading|stale", 0, 0, 0, "slow|connection"),
            new CommandInfo("select", 2, "loading|stale|fast", 0, 0, 0, "fast|connection"),
            new CommandInfo("role", 1, "noscript|loading|stale|fast", 0, 0, 0, "admin|fast|dangerous"),
            new CommandInfo("time", 1, "loading|stale|fast", 0, 0, 0, "fast"),
            new CommandInfo("memory", -2, "", 0, 0, 0, "slow"),
            new CommandInfo("memory|doctor", 2, "", 0, 0, 0, "slow"),
            new CommandInfo("memory|malloc-stats", 2, "", 0, 0, 0, "slow"),
            new CommandInfo("memory|stats", 2, "", 0, 0, 0, "slow"),
            new CommandInfo("memory|usage", -3, "readonly", 2, 2, 1, "read|slow"),
            new CommandInfo("memory|help", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("memory|purge", 2, "", 0, 0, 0, "slow"),
            new CommandInfo("acl", -2, "", 0, 0, 0, "slow"),
            new CommandInfo("acl|save", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("acl|deluser", -3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("acl|setuser", -3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("acl|users", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("acl|getuser", 3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("acl|help", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("acl|whoami", 2, "noscript|loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("acl|cat", -2, "noscript|loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("acl|log", -2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("acl|load", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("acl|genpass", -2, "noscript|loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("acl|dryrun", -4, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("acl|list", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("module", -2, "", 0, 0, 0, "slow"),
            new CommandInfo("module|unload", 3, "admin|noscript|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("module|load", -3, "admin|noscript|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("module|help", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("module|loadex", -3, "admin|noscript|no_async_loading", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("module|list", 2, "admin|noscript", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("latency", -2, "", 0, 0, 0, "slow"),
            new CommandInfo("latency|history", 3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("latency|doctor", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("latency|latest", 2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("latency|graph", 3, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("latency|reset", -2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("latency|help", 2, "loading|stale", 0, 0, 0, "slow"),
            new CommandInfo("latency|histogram", -2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous"),
            new CommandInfo("scan", -2, "readonly", 0, 0, 0, "keyspace|read|slow"),
            new CommandInfo("type", 2, "readonly|fast", 1, 1, 1, "keyspace|read|fast"),
            new CommandInfo("ttl", 2, "readonly|fast", 1, 1, 1, "keyspace|read|fast"),
            new CommandInfo("mget", -2, "readonly|fast", 1, -1, 1, "read|string|fast"),
            new CommandInfo("mset", -3, "write|denyoom", 1, -1, 2, "write|string|slow"),
            new CommandInfo("incr", 2, "write|denyoom|fast", 1, 1, 1, "write|string|fast"),
            new CommandInfo("incrby", 3, "write|denyoom|fast", 1, 1, 1, "write|string|fast"),
            new CommandInfo("decr", 2, "write|denyoom|fast", 1, 1, 1, "write|string|fast"),
            new CommandInfo("hmset", -4, "write|denyoom|fast", 1, 1, 1, "write|hash|fast"),
            new CommandInfo("hgetall", 2, "readonly", 1, 1, 1, "read|hash|slow"),
            new CommandInfo("incrbyfloat", 3, "write|denyoom|fast", 1, 1, 1, "write|string|fast"),
            new CommandInfo("strlen", 2, "readonly|fast", 1, 1, 1, "read|string|fast"),
            new CommandInfo("getrange", 4, "readonly", 1, 1, 1, "read|string|slow"),
            new CommandInfo("append", 3, "write|denyoom|fast", 1, 1, 1, "write|string|fast"),
            new CommandInfo("setrange", 4, "write|denyoom", 1, 1, 1, "write|string|slow"),
            new CommandInfo("hset", -4, "write|denyoom|fast", 1, 1, 1, "write|hash|fast"),
            new CommandInfo("hget", 3, "readonly|fast", 1, 1, 1, "read|hash|fast"),
            new CommandInfo("hdel", -3, "write|fast", 1, 1, 1, "write|hash|fast"),
            new CommandInfo("hlen", 2, "readonly|fast", 1, 1, 1, "read|hash|fast"),
            new CommandInfo("dbsize", 1, "readonly|fast", 0, 0, 0, "keyspace|read|fast"),
            new CommandInfo("expire", -3, "write|fast", 1, 1, 1, "keyspace|write|fast"),
            new CommandInfo("persist", 2, "write|fast", 1, 1, 1, "keyspace|write|fast"),
            new CommandInfo("hscan", -3, "readonly", 1, 1, 1, "read|hash|slow"),
            new CommandInfo("hexists", 3, "readonly|fast", 1, 1, 1, "read|hash|fast"),
            new CommandInfo("rpush", -3, "write|denyoom|fast", 1, 1, 1, "write|list|fast"),
            new CommandInfo("lpush", -3, "write|denyoom|fast", 1, 1, 1, "write|list|fast"),
            new CommandInfo("rpop", -2, "write|fast", 1, 1, 1, "write|list|fast"),
            new CommandInfo("lpop", -2, "write|fast", 1, 1, 1, "write|list|fast"),
            new CommandInfo("lrange", 4, "readonly", 1, 1, 1, "read|list|slow"),
            new CommandInfo("llen", 2, "readonly|fast", 1, 1, 1, "read|list|fast"),
            new CommandInfo("sadd", -3, "write|denyoom|fast", 1, 1, 1, "write|set|fast"),
            new CommandInfo("srem", -3, "write|fast", 1, 1, 1, "write|set|fast"),
            new CommandInfo("smembers", 2, "readonly", 1, 1, 1, "read|set|slow"),
            new CommandInfo("sismember", 3, "readonly|fast", 1, 1, 1, "read|set|fast"),
            new CommandInfo("scard", 2, "readonly|fast", 1, 1, 1, "read|set|fast"),
            new CommandInfo("spop", -2, "write|fast", 1, 1, 1, "write|set|fast"),
            new CommandInfo("srandmember", -2, "readonly", 1, 1, 1, "read|set|slow"),
            new CommandInfo("zadd", -4, "write|denyoom|fast", 1, 1, 1, "write|sortedset|fast"),
            new CommandInfo("zrem", -3, "write|fast", 1, 1, 1, "write|sortedset|fast"),
            new CommandInfo("zscore", 3, "readonly|fast", 1, 1, 1, "read|sortedset|fast"),
            new CommandInfo("zcard", 2, "readonly|fast", 1, 1, 1, "read|sortedset|fast"),
            new CommandInfo("zrange", -4, "readonly", 1, 1, 1, "read|sortedset|slow"),
            new CommandInfo("zincrby", 4, "write|denyoom|fast", 1, 1, 1, "write|sortedset|fast"),
            new CommandInfo("json.set", -4, "write|denyoom|module", 1, 1, 1, "write|json"),
            new CommandInfo("json.get", -2, "readonly|module", 1, 1, 1, "read|json"),
            new CommandInfo("json.del", -2, "write|module", 1, 1, 1, "write|json"),
            new CommandInfo("xadd", -5, "write|denyoom|fast", 1, 1, 1, "write|stream|fast"),
            new CommandInfo("xrange", -4, "readonly", 1, 1, 1, "read|stream|slow"),
            new CommandInfo("xlen", 2, "readonly|fast", 1, 1, 1, "read|stream|fast"),
            new CommandInfo("xdel", -3, "write|fast", 1, 1, 1, "write|stream|fast"),
            new CommandInfo("xinfo", -2, "", 0, 0, 0, "slow"),
            new CommandInfo("xinfo|consumers", 4, "readonly", 2, 2, 1, "read|stream|slow"),
            new CommandInfo("xinfo|help", 2, "loading|stale", 0, 0, 0, "stream|slow"),
            new CommandInfo("xinfo|stream", -3, "readonly", 2, 2, 1, "read|stream|slow"),
            new CommandInfo("xinfo|groups", 3, "readonly", 2, 2, 1, "read|stream|slow"),
            new CommandInfo("quit", -1, "noscript|loading|stale|fast|no_auth|allow_busy", 0, 0, 0, "fast|connection"),
            new CommandInfo("reset", 1, "noscript|loading|stale|fast|no_auth|allow_busy", 0, 0, 0, "fast|connection"),
            new CommandInfo("randomkey", 1, "readonly", 0, 0, 0, "keyspace|read|slow"),
            new CommandInfo("sentinel", -2, "admin|noscript|loading|stale", 0, 0, 0, "admin|slow|dangerous")
        };

        #endregion


        #region Private-Members

        private static readonly Dictionary<string, CommandInfo> _ByName = BuildIndex();
        private static readonly HashSet<string> _Containers = BuildContainers();

        #endregion


        #region Public-Methods

        /// <summary>
        /// Finds an entry by its lowercase name (<c>get</c>, <c>client|list</c>).
        /// </summary>
        /// <param name="name">The name, in any case.</param>
        /// <param name="info">The entry when found.</param>
        /// <returns>True when found.</returns>
        public static bool TryGet(string name, out CommandInfo? info)
        {
            return _ByName.TryGetValue(name, out info);
        }

        /// <summary>
        /// Finds the entry a request runs: the subcommand's when the command is a container and its subcommand is
        /// known, otherwise the command's.
        /// </summary>
        /// <param name="args">The request: the command name followed by its arguments.</param>
        /// <returns>The entry, or null for an unknown command.</returns>
        public static CommandInfo? Resolve(IReadOnlyList<string> args)
        {
            if (args == null || args.Count == 0) return null;
            // Case-insensitive lookups allocate nothing; only container commands (CLIENT, CONFIG, ...) build a
            // "command|subcommand" name.
            if (!_ByName.TryGetValue(args[0], out CommandInfo? command)) return null;

            if (args.Count > 1 && _Containers.Contains(command.Name) && _ByName.TryGetValue(command.Name + "|" + args[1], out CommandInfo? subcommand))
            {
                return subcommand;
            }

            return command;
        }

        /// <summary>
        /// Gets whether a name is an ACL category.
        /// </summary>
        /// <param name="category">The category, without <c>@</c>.</param>
        /// <returns>True for a known category or <c>all</c>.</returns>
        public static bool IsCategory(string category)
        {
            if (category == "all") return true;
            foreach (string known in AclCategories)
            {
                if (known == category) return true;
            }

            return false;
        }

        #endregion


        #region Private-Methods

        private static Dictionary<string, CommandInfo> BuildIndex()
        {
            Dictionary<string, CommandInfo> index = new Dictionary<string, CommandInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (CommandInfo info in All) index[info.Name] = info;
            return index;
        }

        private static HashSet<string> BuildContainers()
        {
            HashSet<string> containers = new HashSet<string>(StringComparer.Ordinal);
            foreach (CommandInfo info in All)
            {
                int bar = info.Name.IndexOf('|');
                if (bar > 0) containers.Add(info.Name.Substring(0, bar));
            }

            return containers;
        }

        #endregion

    }
}
