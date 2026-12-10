namespace Test.Shared.Infrastructure
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading.Tasks;
    using Redish.Server;
    using Redish.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// Boots an in-process <see cref="RedishServer"/> on an ephemeral port for end-to-end command tests
    /// and provides helpers to connect clients and exchange RESP commands.
    /// </summary>
    /// <remarks>
    /// A quiet logging module (console disabled, a single unreachable UDP syslog target) is used so
    /// the test output is not polluted by server logs. The server is fully self-contained and requires
    /// no external Redis instance.
    /// </remarks>
    public sealed class ServerFixture : IDisposable
    {

        #region Public-Members

        /// <summary>
        /// Gets the port the server is listening on.
        /// </summary>
        /// <value>The TCP port number.</value>
        public int Port
        {
            get { return _Port; }
        }

        /// <summary>
        /// Gets the underlying server instance.
        /// </summary>
        /// <value>The <see cref="RedishServer"/> under test.</value>
        public RedishServer Server
        {
            get { return _Server; }
        }

        /// <summary>
        /// Gets the settings the server was started with.
        /// </summary>
        public ServerSettings Settings
        {
            get { return _Settings; }
        }

        #endregion


        #region Private-Members

        private readonly int _Port;
        private readonly RedishServer _Server;
        private readonly LoggingModule _Logging;
        private readonly string _OwnedDirectory;
        private readonly ServerSettings _Settings;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ServerFixture"/> class.
        /// </summary>
        /// <param name="port">The port the server was started on.</param>
        /// <param name="server">The server instance.</param>
        /// <param name="logging">The logging module owned by the fixture.</param>
        /// <param name="ownedDirectory">A temporary directory deleted on dispose, or null.</param>
        /// <param name="settings">The server settings.</param>
        private ServerFixture(int port, RedishServer server, LoggingModule logging, string ownedDirectory, ServerSettings settings)
        {
            _Settings = settings;
            _Port = port;
            _Server = server;
            _Logging = logging;
            _OwnedDirectory = ownedDirectory;
        }

        /// <summary>
        /// Starts a new in-process server on a free port.
        /// </summary>
        /// <returns>A started fixture.</returns>
        public static Task<ServerFixture> StartAsync()
        {
            return StartAsync(StorageModeEnum.Ram, null);
        }

        /// <summary>
        /// Starts a new in-process server on a free port with the given storage mode. SQLite storage uses a database
        /// file in a new temporary directory, deleted when the fixture is disposed.
        /// </summary>
        /// <param name="mode">The storage mode.</param>
        /// <param name="configure">Changes the settings before the server starts, or null.</param>
        /// <returns>A started fixture.</returns>
        public static async Task<ServerFixture> StartAsync(StorageModeEnum mode, Action<ServerSettings> configure = null)
        {
            ServerSettings settings = new ServerSettings
            {
                Port = PortAllocator.GetFreePort(),
                EnableConsole = false
            };

            string directory = null;
            settings.Storage.Mode = mode;
            if (mode == StorageModeEnum.Sqlite)
            {
                directory = NewTemporaryDirectory();
                settings.Storage.Sqlite.DatabaseFile = Path.Combine(directory, "redish.db");
            }

            if (configure != null) configure(settings);
            return await StartAsync(settings, directory).ConfigureAwait(false);
        }

        /// <summary>
        /// Starts a new in-process server with complete settings (for example a restart over an existing database file).
        /// </summary>
        /// <param name="settings">The settings; the port is used as given.</param>
        /// <param name="ownedDirectory">A directory to delete when the fixture is disposed, or null.</param>
        /// <returns>A started fixture.</returns>
        public static async Task<ServerFixture> StartAsync(ServerSettings settings, string ownedDirectory)
        {
            LoggingModule logging = BuildQuietLogging();
            RedishServer server = new RedishServer(settings, logging);
            await server.StartAsync().ConfigureAwait(false);
            return new ServerFixture(settings.Port, server, logging, ownedDirectory, settings);
        }

        /// <summary>
        /// Creates a new empty temporary directory.
        /// </summary>
        /// <returns>The directory path.</returns>
        public static string NewTemporaryDirectory()
        {
            string directory = Path.Combine(Path.GetTempPath(), "redish-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }

        /// <summary>
        /// Deletes a temporary directory, ignoring failures.
        /// </summary>
        /// <param name="directory">The directory, or null.</param>
        public static void DeleteDirectory(string directory)
        {
            if (string.IsNullOrEmpty(directory)) return;
            try { Directory.Delete(directory, true); } catch { }
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Connects a new raw client to the server.
        /// </summary>
        /// <returns>A connected client owned by the caller.</returns>
        public async Task<RespRawClient> ConnectAsync()
        {
            RespRawClient client = new RespRawClient();
            await client.ConnectAsync("127.0.0.1", _Port).ConfigureAwait(false);
            return client;
        }

        /// <summary>
        /// Sends a command as a RESP array of bulk strings and returns the raw response.
        /// </summary>
        /// <param name="client">The connected client.</param>
        /// <param name="args">The command and its arguments.</param>
        /// <returns>The raw RESP response.</returns>
        public static async Task<string> SendCommandAsync(RespRawClient client, params string[] args)
        {
            await client.SendAsync(BuildCommand(args)).ConfigureAwait(false);
            return await client.ReadResponseAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        /// <summary>
        /// Builds a RESP array-of-bulk-strings command frame.
        /// </summary>
        /// <param name="args">The command tokens.</param>
        /// <returns>The encoded RESP command.</returns>
        public static string BuildCommand(params string[] args)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('*').Append(args.Length).Append("\r\n");
            foreach (string arg in args)
            {
                int len = Encoding.Latin1.GetByteCount(arg);
                sb.Append('$').Append(len).Append("\r\n").Append(arg).Append("\r\n");
            }
            return sb.ToString();
        }

        /// <summary>
        /// Stops the server and releases all resources.
        /// </summary>
        public void Dispose()
        {
            try { _Server.Dispose(); } catch { }
            try { _Logging?.Dispose(); } catch { }
            DeleteDirectory(_OwnedDirectory);
        }

        #endregion


        #region Private-Methods

        /// <summary>
        /// Builds a logging module that does not write to the console.
        /// </summary>
        /// <returns>A logging module suitable for tests.</returns>
        private static LoggingModule BuildQuietLogging()
        {
            try
            {
                LoggingModule module = new LoggingModule(new List<SyslogLogging.SyslogServer>());
                try { module.Settings.EnableConsole = false; } catch { }
                return module;
            }
            catch
            {
                return new LoggingModule("127.0.0.1", 514, false);
            }
        }

        #endregion

    }
}
