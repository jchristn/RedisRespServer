namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Redish.Server.Settings;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// Redis-compatible authentication: AUTH, HELLO AUTH, RESET, NOAUTH, NOPERM, and ACL, checked byte for byte against
    /// the pinned Redis where it can hold the same users.
    /// </summary>
    /// <remarks>
    /// Vectors that need only named users run against Redish and against the pinned Redis, where the users are created
    /// with <c>ACL SETUSER</c> for the case and deleted after. Vectors that need <c>default</c> to have a password run
    /// against Redish only (changing <c>default</c> on the shared reference would break other suites); their replies
    /// were captured from Redis 8.12.1.
    /// </remarks>
    public static class RedishAuthSuite
    {

        #region Private-Members

        private const string SuiteId = "RedishAuth";
        private const string WrongPass = "-WRONGPASS invalid username-password pair or user is disabled.\r\n";
        private const string NoAuth = "-NOAUTH Authentication required.\r\n";
        private const string HelloNoAuth = "-NOAUTH HELLO must be called with the client already authenticated, otherwise the HELLO <proto> AUTH <user> <pass> option can be used to authenticate the client and select the RESP protocol version at the same time\r\n";
        private const string DefaultPassword = "defpass";
        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(10);

        private static readonly string[][] _ReferenceUsers = new string[][]
        {
            new string[] { "ACL", "SETUSER", "rt-app", "reset", "on", ">apppass", "~app:*", "+@all", "-@dangerous" },
            new string[] { "ACL", "SETUSER", "rt-viewer", "reset", "on", ">viewpass", "~*", "-@all", "+@read", "+@connection", "+info" },
            new string[] { "ACL", "SETUSER", "rt-off", "reset", "off", ">offpass" }
        };

        #endregion


        #region Public-Methods

        /// <summary>
        /// Builds the suite.
        /// </summary>
        /// <returns>The suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Shared("auth-user", "AUTH <user> <password> authenticates, then commands run",
                    Cmd("AUTH", "rt-app", "apppass") + Cmd("GET", "app:x"), "+OK\r\n$-1\r\n"),
                Shared("auth-wrong-password", "A wrong password is WRONGPASS",
                    Cmd("AUTH", "rt-app", "bad"), WrongPass),
                Shared("auth-disabled-user", "A disabled user is WRONGPASS even with its password",
                    Cmd("AUTH", "rt-off", "offpass"), WrongPass),
                Shared("auth-unknown-user", "An unknown user is WRONGPASS",
                    Cmd("AUTH", "nobody", "x"), WrongPass),
                Shared("auth-default-nopass", "AUTH <password> when default has no password is Redis's configuration error",
                    Cmd("AUTH", "anything"), "-ERR AUTH <password> called without any password configured for the default user. Are you sure your configuration is correct?\r\n"),
                Shared("auth-syntax", "AUTH with three arguments is a syntax error",
                    Cmd("AUTH", "a", "b", "c"), "-ERR syntax error\r\n"),
                Shared("auth-arity", "AUTH with no arguments is an arity error",
                    Cmd("AUTH"), "-ERR wrong number of arguments for 'auth' command\r\n"),
                Shared("noperm-key", "A key outside the user's patterns is NOPERM",
                    Cmd("AUTH", "rt-app", "apppass") + Cmd("GET", "other"), "+OK\r\n-NOPERM No permissions to access a key\r\n"),
                Shared("noperm-command", "A command outside the user's rules is NOPERM, naming the command",
                    Cmd("AUTH", "rt-app", "apppass") + Cmd("FLUSHALL"), "+OK\r\n-NOPERM User rt-app has no permissions to run the 'flushall' command\r\n"),
                Shared("noperm-subcommand", "A subcommand outside the rules is NOPERM, named container|subcommand",
                    Cmd("AUTH", "rt-app", "apppass") + Cmd("CLIENT", "LIST"), "+OK\r\n-NOPERM User rt-app has no permissions to run the 'client|list' command\r\n"),
                Shared("noperm-before-arity-when-authenticated", "An authenticated arity error is reported before permissions",
                    Cmd("AUTH", "rt-app", "apppass") + Cmd("GET"), "+OK\r\n-ERR wrong number of arguments for 'get' command\r\n"),
                Shared("arity-before-noperm", "A wrong argument count is reported before NOPERM",
                    Cmd("AUTH", "rt-viewer", "viewpass") + Cmd("SET"), "+OK\r\n-ERR wrong number of arguments for 'set' command\r\n"),
                Shared("unknown-command-restricted-user", "An unknown command is unknown even to a restricted user",
                    Cmd("AUTH", "rt-viewer", "viewpass") + Cmd("NOSUCH", "a"), "+OK\r\n-ERR unknown command 'NOSUCH', with args beginning with: 'a' \r\n"),
                Shared("read-only-user", "A read-only user can read and cannot write",
                    Cmd("AUTH", "rt-viewer", "viewpass") + Cmd("SET", "k", "v") + Cmd("GET", "rt-none"),
                    "+OK\r\n-NOPERM User rt-viewer has no permissions to run the 'set' command\r\n$-1\r\n"),
                Shared("whoami", "ACL WHOAMI names the authenticated user",
                    Cmd("AUTH", "rt-app", "apppass") + Cmd("ACL", "WHOAMI"), "+OK\r\n$6\r\nrt-app\r\n"),
                Shared("reset", "RESET returns the connection to default",
                    Cmd("AUTH", "rt-app", "apppass") + Cmd("RESET") + Cmd("ACL", "WHOAMI"), "+OK\r\n+RESET\r\n$7\r\ndefault\r\n"),
                Shared("hello-auth-wrong", "HELLO 3 AUTH with a wrong password is WRONGPASS",
                    Cmd("HELLO", "3", "AUTH", "rt-app", "bad"), WrongPass),
                Shared("hello-bad-version", "HELLO with a non-numeric version is an error",
                    Cmd("HELLO", "abc"), "-ERR Protocol version is not an integer or out of range\r\n"),
                Shared("hello-noproto", "HELLO 4 is NOPROTO",
                    Cmd("HELLO", "4"), "-NOPROTO unsupported protocol version\r\n"),
                Shared("hello-bad-option", "HELLO AUTH without a password is a syntax error",
                    Cmd("HELLO", "3", "AUTH", "default"), "-ERR Syntax error in HELLO option 'AUTH'\r\n"),
                Shared("hello-bad-name", "HELLO SETNAME rejects names with spaces",
                    Cmd("HELLO", "2", "SETNAME", "my name"), "-ERR Client names cannot contain spaces, newlines or special characters.\r\n"),
                Shared("acl-users", "ACL USERS lists the users sorted",
                    Cmd("ACL", "USERS"), "*4\r\n$7\r\ndefault\r\n$6\r\nrt-app\r\n$6\r\nrt-off\r\n$9\r\nrt-viewer\r\n"),
                Shared("acl-list", "ACL LIST describes the users as Redis does",
                    Cmd("ACL", "LIST"),
                    "*4\r\n$51\r\nuser default on nopass sanitize-payload ~* &* +@all\r\n"
                    + "$136\r\nuser rt-app on sanitize-payload #46400f642c99584e51b14031f875ca9b7b33ccf94ff8d7657197a5bac06f4ffb ~app:* resetchannels +@all -@dangerous\r\n"
                    + "$118\r\nuser rt-off off sanitize-payload #c2fe42bd38bc24dd5db8b4152535ce71501d866cbd61bc8698e1df1faf601599 resetchannels -@all\r\n"
                    + "$149\r\nuser rt-viewer on sanitize-payload #2c35f9dc719677af213d039f9c124cf269fc5a2c3d32f7c07ebf19fef66988c2 ~* resetchannels -@all +@read +@connection +info\r\n"),
                Shared("acl-cat-unknown", "ACL CAT with an unknown category is an error",
                    Cmd("ACL", "CAT", "nosuch"), "-ERR Unknown category 'nosuch'\r\n"),
                Shared("acl-unknown-subcommand", "An unknown ACL subcommand names ACL HELP",
                    Cmd("ACL", "NOSUCH"), "-ERR unknown subcommand 'NOSUCH'. Try ACL HELP.\r\n"),
                Shared("unknown-command", "An unknown command keeps the client's casing and lists its arguments",
                    Cmd("nosuch", "x"), "-ERR unknown command 'nosuch', with args beginning with: 'x' \r\n"),

                Protected("noauth-get", "An unauthenticated GET is NOAUTH", Cmd("GET", "k"), NoAuth, false),
                Protected("noauth-ping", "An unauthenticated PING is NOAUTH", Cmd("PING"), NoAuth, false),
                Protected("noauth-unknown-first", "Unknown commands are reported before NOAUTH",
                    Cmd("NOSUCH"), "-ERR unknown command 'NOSUCH'\r\n", false),
                Protected("noauth-arity-first", "Arity errors are reported before NOAUTH",
                    Cmd("GET"), "-ERR wrong number of arguments for 'get' command\r\n", false),
                Protected("noauth-hello", "HELLO without AUTH is refused while unauthenticated", Cmd("HELLO"), HelloNoAuth, false),
                Protected("noauth-hello-3", "HELLO 3 without AUTH is refused while unauthenticated", Cmd("HELLO", "3"), HelloNoAuth, false),
                Protected("noauth-quit", "QUIT works unauthenticated and closes", Cmd("QUIT"), "+OK\r\n", true),
                Protected("auth-default-password", "AUTH <password> authenticates as default",
                    Cmd("AUTH", DefaultPassword) + Cmd("GET", "k"), "+OK\r\n$-1\r\n", false),
                Protected("auth-default-named", "AUTH default <password> authenticates as default",
                    Cmd("AUTH", "default", DefaultPassword) + Cmd("ACL", "WHOAMI"), "+OK\r\n$7\r\ndefault\r\n", false),
                Protected("auth-pipelined", "A pipelined AUTH applies to the commands after it in the same write",
                    Cmd("AUTH", DefaultPassword) + Cmd("SET", "k", "v") + Cmd("GET", "k"), "+OK\r\n+OK\r\n$1\r\nv\r\n", false),
                Protected("reset-unauthenticates", "RESET leaves the connection unauthenticated when default needs a password",
                    Cmd("AUTH", DefaultPassword) + Cmd("RESET") + Cmd("GET", "k"), "+OK\r\n+RESET\r\n" + NoAuth, false),
                Protected("unauthenticated-multibulk", "Unauthenticated arrays of more than 10 elements close the connection",
                    "*11\r\n", "-ERR Protocol error: unauthenticated multibulk length\r\n", true),
                Protected("unauthenticated-bulk", "Unauthenticated bulk strings over 16384 bytes close the connection",
                    "*2\r\n$3\r\nGET\r\n$16385\r\n", "-ERR Protocol error: unauthenticated bulk length\r\n", true),
                Protected("authenticated-limits-lifted", "After AUTH, arrays of more than 10 elements are accepted",
                    Cmd("AUTH", DefaultPassword) + Cmd("RPUSH", "l", "1", "2", "3", "4", "5", "6", "7", "8", "9"), "+OK\r\n:9\r\n", false),

                Cases.Async(SuiteId, "hello-auth-success", "HELLO 3 AUTH authenticates and switches to RESP3", async ct =>
                {
                    using (ServerFixture server = await StartProtectedAsync())
                    using (RespRawClient client = await server.ConnectAsync())
                    {
                        string hello = await ServerFixture.SendCommandAsync(client, "HELLO", "3", "AUTH", "default", DefaultPassword);
                        Check.True(hello.StartsWith("%7\r\n$6\r\nserver\r\n$5\r\nredis\r\n"), "RESP3 map: " + hello);
                        Check.Equal("$7\r\ndefault\r\n", await ServerFixture.SendCommandAsync(client, "ACL", "WHOAMI"));
                    }
                }),

                Cases.Async(SuiteId, "client-list-user", "CLIENT LIST shows the connection's user", async ct =>
                {
                    using (ServerFixture server = await StartProtectedAsync())
                    using (RespRawClient client = await server.ConnectAsync())
                    {
                        await ServerFixture.SendCommandAsync(client, "AUTH", "rt-app", "apppass");
                        string info = await ServerFixture.SendCommandAsync(client, "CLIENT", "INFO");
                        Check.StringContains("user=rt-app", info);
                    }
                }),

                Cases.Async(SuiteId, "acl-setuser-refused", "ACL SETUSER is refused: users come from the settings file", async ct =>
                {
                    using (ServerFixture server = await StartProtectedAsync())
                    using (RespRawClient client = await server.ConnectAsync())
                    {
                        await ServerFixture.SendCommandAsync(client, "AUTH", DefaultPassword);
                        string reply = await ServerFixture.SendCommandAsync(client, "ACL", "SETUSER", "x", "on");
                        Check.True(reply.StartsWith("-ERR ACL SETUSER is not supported"), reply);
                    }
                }),

                Cases.Async(SuiteId, "acl-cat", "ACL CAT lists categories, and the commands of one", async ct =>
                {
                    using (ServerFixture server = await ServerFixture.StartAsync())
                    using (RespRawClient client = await server.ConnectAsync())
                    {
                        string categories = await ServerFixture.SendCommandAsync(client, "ACL", "CAT");
                        Check.StringContains("$9\r\ndangerous\r\n", categories);
                        string strings = await ServerFixture.SendCommandAsync(client, "ACL", "CAT", "string");
                        Check.StringContains("$3\r\nget\r\n", strings);
                        Check.False(strings.Contains("$5\r\nhkeys\r\n"), "hash command listed as string");
                    }
                })
            };

            return new TestSuiteDescriptor(SuiteId, "Redish authentication and ACL", cases);
        }

        /// <summary>
        /// The users the shared vectors expect, as redish.json would declare them.
        /// </summary>
        /// <param name="defaultPassword">The password of <c>default</c>, or null for <c>NoPass</c>.</param>
        /// <returns>The authentication settings.</returns>
        public static AuthenticationSettings TestUsers(string defaultPassword)
        {
            UserSettings defaultUser = new UserSettings { Name = "default" };
            if (defaultPassword == null) defaultUser.NoPass = true;
            else defaultUser.Passwords = new List<string> { defaultPassword };

            return new AuthenticationSettings
            {
                Users = new List<UserSettings>
                {
                    defaultUser,
                    new UserSettings
                    {
                        Name = "rt-app",
                        Passwords = new List<string> { "apppass" },
                        Commands = new List<string> { "+@all", "-@dangerous" },
                        KeyPatterns = new List<string> { "app:*" }
                    },
                    new UserSettings
                    {
                        Name = "rt-viewer",
                        Passwords = new List<string> { "viewpass" },
                        Commands = new List<string> { "-@all", "+@read", "+@connection", "+info" },
                        KeyPatterns = new List<string> { "*" }
                    },
                    new UserSettings
                    {
                        Name = "rt-off",
                        Enabled = false,
                        PasswordHashes = new List<string> { "c2fe42bd38bc24dd5db8b4152535ce71501d866cbd61bc8698e1df1faf601599" },
                        Commands = new List<string>(),
                        KeyPatterns = new List<string>()
                    }
                }
            };
        }

        #endregion


        #region Private-Methods

        private static string Cmd(params string[] args)
        {
            return ServerFixture.BuildCommand(args);
        }

        private static Task<ServerFixture> StartProtectedAsync()
        {
            return ServerFixture.StartAsync(StorageModeEnum.Ram, s => s.Authentication = TestUsers(DefaultPassword));
        }

        // A vector run against Redish (default without a password) and against the pinned Redis with the same users.
        private static TestCaseDescriptor Shared(string id, string name, string payload, string expected)
        {
            return Cases.Async(SuiteId, id, name, async ct =>
            {
                WireStep step = WireStep.OpenNoProbe(payload, expected);
                if (RedisReference.IsAvailable())
                {
                    try
                    {
                        await ReferenceAsync(_ReferenceUsers, ct).ConfigureAwait(false);
                        await WireRunner.RunStepAsync(RedisReference.Endpoint, step, "Redis", ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await ReferenceAsync(new string[][] { new string[] { "ACL", "DELUSER", "rt-app", "rt-viewer", "rt-off" } }, CancellationToken.None).ConfigureAwait(false);
                    }
                }

                using (ServerFixture server = await ServerFixture.StartAsync(StorageModeEnum.Ram, s => s.Authentication = TestUsers(null)))
                {
                    await WireRunner.RunStepAsync("127.0.0.1:" + server.Port, step, "Redish", ct).ConfigureAwait(false);
                }
            });
        }

        // A vector run against Redish with default protected by a password (replies captured from Redis 8.12.1).
        private static TestCaseDescriptor Protected(string id, string name, string payload, string expected, bool closes)
        {
            return Cases.Async(SuiteId, id, name, async ct =>
            {
                WireStep step = closes ? WireStep.Closed(payload, expected) : WireStep.OpenNoProbe(payload, expected);
                using (ServerFixture server = await StartProtectedAsync())
                {
                    await WireRunner.RunStepAsync("127.0.0.1:" + server.Port, step, "Redish", ct).ConfigureAwait(false);
                }
            });
        }

        private static async Task ReferenceAsync(string[][] commands, CancellationToken ct)
        {
            string[] parts = RedisReference.Endpoint.Split(':');
            using (RespRawClient client = new RespRawClient())
            {
                await client.ConnectAsync(parts[0], int.Parse(parts[1]), ct).ConfigureAwait(false);
                StringBuilder payload = new StringBuilder();
                foreach (string[] command in commands) payload.Append(ServerFixture.BuildCommand(command));
                await client.SendAsync(payload.ToString(), ct).ConfigureAwait(false);
                await client.ReadResponseAsync(_Timeout).ConfigureAwait(false);
            }
        }

        #endregion

    }
}
