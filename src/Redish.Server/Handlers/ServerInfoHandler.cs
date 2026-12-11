namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using RedisResp;
    using Redish.Server.Commands;
    using Redish.Server.Settings;
    using Redish.Server.Storage.Sqlite;
    using Redish.Server.Utilities;
    using SyslogLogging;

    /// <summary>
    /// Handles the Redis INFO and DBSIZE commands, which report server, memory, client, and keyspace statistics.
    /// </summary>
    public class ServerInfoHandler
    {
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning disable CS8602 // Dereference of a possibly null reference.

        #region Public-Members

        #endregion


        #region Private-Members

        private static readonly string[] _DefaultSections = { "server", "clients", "memory", "persistence", "stats", "replication", "cpu", "keyspace" };

        private readonly LoggingModule _Logging;
        private readonly ServerSettings _Settings;
        private readonly int _Port;
        private readonly DateTime _StartUtc;
        private readonly Func<int> _KeyCount;
        private readonly Func<int, int> _DatabaseKeyCount;
        private readonly Func<long> _NextClientId;
        private readonly Func<int> _ConnectedClients;
        private readonly Func<long> _CommandsProcessed;
        private readonly Func<SqliteStoreStatistics?> _StorageStatistics;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ServerInfoHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="settings">The server settings.</param>
        /// <param name="port">The TCP port the server listens on.</param>
        /// <param name="startUtc">The UTC time the server started.</param>
        /// <param name="keyCount">Returns the number of keys in the database selected for the current command.</param>
        /// <param name="databaseKeyCount">Returns the number of keys in a database, by index.</param>
        /// <param name="nextClientId">Returns the next client id to be assigned.</param>
        /// <param name="connectedClients">Returns the number of connected clients.</param>
        /// <param name="commandsProcessed">Returns the number of commands processed since start.</param>
        /// <param name="storageStatistics">Returns SQLite statistics, or null in RAM mode.</param>
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public ServerInfoHandler(
            LoggingModule logging,
            ServerSettings settings,
            int port,
            DateTime startUtc,
            Func<int> keyCount,
            Func<int, int> databaseKeyCount,
            Func<long> nextClientId,
            Func<int> connectedClients,
            Func<long> commandsProcessed,
            Func<SqliteStoreStatistics?> storageStatistics)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Port = port;
            _StartUtc = startUtc;
            _KeyCount = keyCount ?? throw new ArgumentNullException(nameof(keyCount));
            _DatabaseKeyCount = databaseKeyCount ?? throw new ArgumentNullException(nameof(databaseKeyCount));
            _NextClientId = nextClientId ?? throw new ArgumentNullException(nameof(nextClientId));
            _ConnectedClients = connectedClients ?? throw new ArgumentNullException(nameof(connectedClients));
            _CommandsProcessed = commandsProcessed ?? throw new ArgumentNullException(nameof(commandsProcessed));
            _StorageStatistics = storageStatistics ?? throw new ArgumentNullException(nameof(storageStatistics));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the INFO command: <c>INFO [section [section ...]]</c>. With no section, or <c>default</c>,
        /// <c>all</c> or <c>everything</c>, every section is returned. Unknown sections are ignored, as in Redis.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleInfoCommand(CommandArguments commandArgs, RespReplyBuffer replies)
        {
            RespReplies.Raw(replies, InfoReply(commandArgs));
        }

        /// <summary>
        /// Handles the DBSIZE command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleDbsizeCommand(CommandArguments commandArgs, RespReplyBuffer replies)
        {
            RespReplies.Raw(replies, DbsizeReply(commandArgs));
        }

        #endregion


        #region Private-Methods

        private string InfoReply(CommandArguments commandArgs)
        {
            List<string> sections = new List<string>();
            for (int i = 1; i < commandArgs.Count; i++)
            {
                string requested = commandArgs[i].ToLowerInvariant();
                if (requested == "default" || requested == "all" || requested == "everything")
                {
                    foreach (string section in _DefaultSections)
                    {
                        if (!sections.Contains(section)) sections.Add(section);
                    }
                }
                else if (!sections.Contains(requested))
                {
                    sections.Add(requested);
                }
            }

            if (sections.Count == 0) sections.AddRange(_DefaultSections);

            StringBuilder info = new StringBuilder();
            foreach (string section in sections)
            {
                int before = info.Length;
                AppendSection(info, section);
                if (info.Length > before) info.Append("\r\n");
            }

            string infoString = info.ToString().TrimEnd('\r', '\n');
            // Replies are sent as Latin-1 (one byte per char), so carry the UTF-8 bytes of the text one per char.
            string infoWire = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(infoString));
            return $"${infoWire.Length}\r\n{infoWire}\r\n";
        }

        private string DbsizeReply(CommandArguments commandArgs)
        {
            int count = _KeyCount();
            return $":{count}\r\n";
        }

        private void AppendSection(StringBuilder info, string section)
        {
            double uptime = (DateTime.UtcNow - _StartUtc).TotalSeconds;

            switch (section)
            {
                case "server":
                    info.Append("# Server\r\n");
                    info.Append($"redis_version:{_Settings.RedisCompatibilityVersion}\r\n");
                    info.Append($"redish_version:{Constants.Version.TrimStart('v')}\r\n");
                    info.Append($"redis_git_sha1:{SystemInfo.GetBuildSha()}\r\n");
                    info.Append("redis_git_dirty:0\r\n");
                    info.Append($"redis_build_id:{SystemInfo.GetBuildDate()}\r\n");
                    info.Append("redis_mode:standalone\r\n");
                    info.Append($"os:{SystemInfo.GetOperatingSystemName()}\r\n");
                    info.Append($"arch_bits:{SystemInfo.GetArchitectureBits()}\r\n");
                    info.Append($"multiplexing_api:{SystemInfo.GetNetworkingApi()}\r\n");
                    info.Append($"process_id:{Environment.ProcessId}\r\n");
                    info.Append($"tcp_port:{_Port}\r\n");
                    info.Append($"uptime_in_seconds:{(int)uptime}\r\n");
                    info.Append($"uptime_in_days:{(int)(uptime / 86400)}\r\n");
                    info.Append("process_supervised:0\r\n");
                    info.Append("executable:/path/to/redish\r\n");
                    info.Append("config_file:\r\n");
                    break;

                case "clients":
                    info.Append("# Clients\r\n");
                    info.Append($"connected_clients:{_ConnectedClients()}\r\n");
                    info.Append("blocked_clients:0\r\n");
                    info.Append("maxclients:10000\r\n");
                    break;

                case "memory":
                    long processMemory = PerformanceMetrics.GetProcessMemoryUsageBytes();
                    long peakMemory = PerformanceMetrics.GetProcessPeakMemoryUsageBytes();
                    long systemMemory = PerformanceMetrics.GetTotalSystemMemoryBytes();
                    info.Append("# Memory\r\n");
                    info.Append($"used_memory:{processMemory}\r\n");
                    info.Append($"used_memory_human:{FormatBytes(processMemory)}\r\n");
                    info.Append($"used_memory_rss:{processMemory}\r\n");
                    info.Append($"used_memory_rss_human:{FormatBytes(processMemory)}\r\n");
                    info.Append($"used_memory_peak:{peakMemory}\r\n");
                    info.Append($"used_memory_peak_human:{FormatBytes(peakMemory)}\r\n");
                    info.Append($"total_system_memory:{systemMemory}\r\n");
                    info.Append($"total_system_memory_human:{FormatBytes(systemMemory)}\r\n");
                    info.Append("used_memory_lua:0\r\n");
                    info.Append("used_memory_scripts:0\r\n");
                    info.Append("number_of_cached_scripts:0\r\n");
                    info.Append("mem_fragmentation_ratio:1.00\r\n");
                    info.Append("mem_allocator:system\r\n");
                    break;

                case "persistence":
                    SqliteStoreStatistics? stats = _StorageStatistics();
                    info.Append("# Persistence\r\n");
                    info.Append("loading:0\r\n");
                    info.Append("rdb_changes_since_last_save:0\r\n");
                    info.Append("aof_enabled:0\r\n");
                    info.Append($"redish_storage_mode:{(stats == null ? "ram" : "sqlite")}\r\n");
                    if (stats != null)
                    {
                        long lookups = stats.CacheHits + stats.CacheMisses;
                        double hitRatio = lookups == 0 ? 0 : (double)stats.CacheHits / lookups;
                        info.Append($"redish_sqlite_path:{stats.DatabasePath}\r\n");
                        info.Append($"redish_sqlite_file_bytes:{stats.FileBytes}\r\n");
                        info.Append($"redish_sqlite_wal_bytes:{stats.WalBytes}\r\n");
                        info.Append($"redish_sqlite_stored_keys:{stats.StoredKeys}\r\n");
                        info.Append($"redish_sqlite_synchronous:{stats.Synchronous}\r\n");
                        info.Append($"redish_sqlite_pending_writes:{stats.PendingWrites}\r\n");
                        info.Append($"redish_cache_max_bytes:{stats.CacheMaxBytes}\r\n");
                        info.Append($"redish_cache_used_bytes:{stats.CacheUsedBytes}\r\n");
                        info.Append($"redish_cache_entries:{stats.CacheEntries}\r\n");
                        info.Append($"redish_cache_shards:{stats.CacheShards}\r\n");
                        info.Append($"redish_cache_hits:{stats.CacheHits}\r\n");
                        info.Append($"redish_cache_misses:{stats.CacheMisses}\r\n");
                        info.Append($"redish_cache_evictions:{stats.CacheEvictions}\r\n");
                        info.Append($"redish_cache_hit_ratio:{hitRatio.ToString("F4", CultureInfo.InvariantCulture)}\r\n");
                    }
                    break;

                case "replication":
                    info.Append("# Replication\r\n");
                    info.Append("role:master\r\n");
                    info.Append("connected_slaves:0\r\n");
                    info.Append("master_repl_offset:0\r\n");
                    info.Append("repl_backlog_active:0\r\n");
                    info.Append($"repl_backlog_size:{_Settings.ReplicationBacklogSize}\r\n");
                    info.Append("repl_backlog_first_byte_offset:0\r\n");
                    info.Append("repl_backlog_histlen:0\r\n");
                    break;

                case "cpu":
                    double cpuUsage = PerformanceMetrics.GetProcessCpuUsagePercent();
                    info.Append("# CPU\r\n");
                    info.Append($"used_cpu_sys:{(cpuUsage / 100.0).ToString("F2", CultureInfo.InvariantCulture)}\r\n");
                    info.Append($"used_cpu_user:{(cpuUsage / 100.0).ToString("F2", CultureInfo.InvariantCulture)}\r\n");
                    info.Append("used_cpu_sys_children:0.00\r\n");
                    info.Append("used_cpu_user_children:0.00\r\n");
                    break;

                case "stats":
                    info.Append("# Stats\r\n");
                    info.Append($"total_connections_received:{_NextClientId() - 1}\r\n");
                    info.Append($"total_commands_processed:{_CommandsProcessed()}\r\n");
                    info.Append("instantaneous_ops_per_sec:0\r\n");
                    info.Append("total_net_input_bytes:0\r\n");
                    info.Append("total_net_output_bytes:0\r\n");
                    info.Append("rejected_connections:0\r\n");
                    info.Append("expired_keys:0\r\n");
                    info.Append("evicted_keys:0\r\n");
                    info.Append("keyspace_hits:0\r\n");
                    info.Append("keyspace_misses:0\r\n");
                    break;

                case "keyspace":
                    info.Append("# Keyspace\r\n");
                    for (int i = 0; i < _Settings.DatabaseCount; i++)
                    {
                        int keys = _DatabaseKeyCount(i);
                        if (keys > 0)
                        {
                            info.Append($"db{i}:keys={keys},expires=0,avg_ttl=0\r\n");
                        }
                    }
                    break;
            }
        }


        /// <summary>
        /// Formats a byte count in Redis human-readable form (for example, 1.50M).
        /// </summary>
        /// <param name="bytes">The byte count.</param>
        /// <returns>The human-readable size.</returns>
        private static string FormatBytes(long bytes)
        {
            string[] suffixes = { "B", "K", "M", "G", "T", "P" };
            int suffixIndex = 0;
            double value = bytes;

            while (value >= 1024 && suffixIndex < suffixes.Length - 1)
            {
                value /= 1024;
                suffixIndex++;
            }

            return $"{value:F2}{suffixes[suffixIndex]}";
        }

        #endregion

#pragma warning restore CS8602 // Dereference of a possibly null reference.
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.
    }
}
