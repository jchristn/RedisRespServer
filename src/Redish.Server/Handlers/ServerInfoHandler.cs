namespace Redish.Server.Handlers
{
    using System;
    using System.Text;
    using Redish.Server.Settings;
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

        private readonly LoggingModule _Logging;
        private readonly ServerSettings _Settings;
        private readonly int _Port;
        private readonly DateTime _StartUtc;
        private readonly Func<int> _KeyCount;
        private readonly Func<int, int> _DatabaseKeyCount;
        private readonly Func<long> _NextClientId;
        private readonly string _Header = "[RedishServer] "; // matches the server so log output is unchanged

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
        /// <exception cref="ArgumentNullException">Thrown when any argument is null.</exception>
        public ServerInfoHandler(LoggingModule logging, ServerSettings settings, int port, DateTime startUtc, Func<int> keyCount, Func<int, int> databaseKeyCount, Func<long> nextClientId)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Port = port;
            _StartUtc = startUtc;
            _KeyCount = keyCount ?? throw new ArgumentNullException(nameof(keyCount));
            _DatabaseKeyCount = databaseKeyCount ?? throw new ArgumentNullException(nameof(databaseKeyCount));
            _NextClientId = nextClientId ?? throw new ArgumentNullException(nameof(nextClientId));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the INFO command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleInfoCommand(string[] commandArgs)
        {
            string section = commandArgs.Length > 1 ? commandArgs[1].ToLowerInvariant() : "default";
            
            double uptime = (DateTime.UtcNow - _StartUtc).TotalSeconds;
            StringBuilder info = new StringBuilder();
            
            // Get runtime metrics
            long processMemory = PerformanceMetrics.GetProcessMemoryUsageBytes();
            long peakMemory = PerformanceMetrics.GetProcessPeakMemoryUsageBytes();
            double cpuUsage = PerformanceMetrics.GetProcessCpuUsagePercent();
            ManagedMemoryStats managedMemoryStats = PerformanceMetrics.GetManagedMemoryStats();
            
            switch (section)
            {
                case "server":
                    info.Append("# Server\r\n");
                    info.Append($"redis_version:{_Settings.RedisCompatibilityVersion}\r\n");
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
                    info.Append($"process_supervised:0\r\n");
                    info.Append($"executable:/path/to/redish\r\n");
                    info.Append($"config_file:\r\n");
                    break;
                    
                case "memory":
                    info.Append("# Memory\r\n");
                    info.Append($"used_memory:{processMemory}\r\n");
                    info.Append($"used_memory_human:{FormatBytes(processMemory)}\r\n");
                    info.Append($"used_memory_rss:{processMemory}\r\n");
                    info.Append($"used_memory_rss_human:{FormatBytes(processMemory)}\r\n");
                    info.Append($"used_memory_peak:{peakMemory}\r\n");
                    info.Append($"used_memory_peak_human:{FormatBytes(peakMemory)}\r\n");
                    info.Append($"total_system_memory:{PerformanceMetrics.GetTotalSystemMemoryBytes()}\r\n");
                    info.Append($"total_system_memory_human:{FormatBytes(PerformanceMetrics.GetTotalSystemMemoryBytes())}\r\n");
                    info.Append($"used_memory_lua:0\r\n");
                    info.Append($"used_memory_scripts:0\r\n");
                    info.Append($"number_of_cached_scripts:0\r\n");
                    info.Append($"mem_fragmentation_ratio:1.00\r\n");
                    info.Append($"mem_allocator:system\r\n");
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
                    info.Append("# CPU\r\n");
                    info.Append($"used_cpu_sys:{cpuUsage / 100.0:F2}\r\n");
                    info.Append($"used_cpu_user:{cpuUsage / 100.0:F2}\r\n");
                    info.Append($"used_cpu_sys_children:0.00\r\n");
                    info.Append($"used_cpu_user_children:0.00\r\n");
                    break;
                    
                case "stats":
                    info.Append("# Stats\r\n");
                    info.Append($"total_connections_received:{_NextClientId() - 1}\r\n");
                    info.Append($"total_commands_processed:0\r\n");
                    info.Append($"instantaneous_ops_per_sec:0\r\n");
                    info.Append($"total_net_input_bytes:0\r\n");
                    info.Append($"total_net_output_bytes:0\r\n");
                    info.Append($"rejected_connections:0\r\n");
                    info.Append($"expired_keys:0\r\n");
                    info.Append($"evicted_keys:0\r\n");
                    info.Append($"keyspace_hits:0\r\n");
                    info.Append($"keyspace_misses:0\r\n");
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
                    
                default:
                    info.Append("# Server\r\n");
                    info.Append($"redis_version:{_Settings.RedisCompatibilityVersion}\r\n");
                    info.Append($"redis_git_sha1:{SystemInfo.GetBuildSha()}\r\n");
                    info.Append("redis_git_dirty:0\r\n");
                    info.Append($"redis_build_id:{SystemInfo.GetBuildDate()}\r\n");
                    info.Append("redis_mode:standalone\r\n");
                    info.Append($"os:{SystemInfo.GetOperatingSystemName()}\r\n");
                    info.Append($"arch_bits:{SystemInfo.GetArchitectureBits()}\r\n");
                    info.Append($"process_id:{Environment.ProcessId}\r\n");
                    info.Append($"tcp_port:{_Port}\r\n");
                    info.Append($"uptime_in_seconds:{(int)uptime}\r\n");
                    info.Append("\r\n");
                    info.Append("# Memory\r\n");
                    info.Append($"used_memory:{processMemory}\r\n");
                    info.Append($"used_memory_peak:{peakMemory}\r\n");
                    info.Append("\r\n");
                    info.Append("# Replication\r\n");
                    info.Append("role:master\r\n");
                    info.Append("connected_slaves:0\r\n");
                    info.Append("master_repl_offset:0\r\n");
                    info.Append($"repl_backlog_size:{_Settings.ReplicationBacklogSize}\r\n");
                    break;
            }
            
            string infoString = info.ToString().TrimEnd('\r', '\n');
            // Replies are sent as Latin-1 (one byte per char), so carry the UTF-8 bytes of the text one per char.
            string infoWire = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(infoString));
            _Logging.Debug(_Header + $"executed: INFO {section} -> {infoWire.Length} bytes");
            return $"${infoWire.Length}\r\n{infoWire}\r\n";
        }

        /// <summary>
        /// Handles the DBSIZE command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <returns>The RESP-encoded reply.</returns>
        public string HandleDbsizeCommand(string[] commandArgs)
        {
            int count = _KeyCount();
            _Logging.Debug(_Header + $"executed: DBSIZE -> {count}");
            return $":{count}\r\n";
        }

        #endregion


        #region Private-Methods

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
