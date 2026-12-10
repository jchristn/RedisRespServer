namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using Redish.Server.Commands;
    using Redish.Server.Security;
    using Redish.Server.Settings;
    using SerializationHelper;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// The users in redish.json: validation errors, password hashes and plain-text passwords, permission rules, key
    /// patterns, and reading the settings from JSON.
    /// </summary>
    public static class RedishAuthSettingsSuite
    {

        #region Private-Members

        private const string SuiteId = "RedishAuthSettings";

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
                Cases.Sync(SuiteId, "default-settings", "The default settings have one default user without a password", () =>
                {
                    AclUserStore store = new AclUserStore(new AuthenticationSettings());
                    Check.NotNull(store.InitialUser, "connections start authenticated");
                    Check.Equal("default", store.InitialUser.Name);
                    Check.Equal("user default on nopass sanitize-payload ~* &* +@all", store.InitialUser.Describe());
                }),

                Invalid("duplicate-user", "defined twice", new UserSettings { Name = "a", NoPass = true }, new UserSettings { Name = "a", NoPass = true }),
                Invalid("no-password", "no password", new UserSettings { Name = "a" }),
                Invalid("space-in-name", "no spaces", new UserSettings { Name = "a b", NoPass = true }),
                Invalid("bad-hash", "not hex", new UserSettings { Name = "a", PasswordHashes = new List<string> { "zz" } }),
                Invalid("short-hash", "SHA-256", new UserSettings { Name = "a", PasswordHashes = new List<string> { "abcd" } }),
                Invalid("bad-rule", "invalid command rule", new UserSettings { Name = "a", NoPass = true, Commands = new List<string> { "get" } }),
                Invalid("unknown-category", "unknown command category", new UserSettings { Name = "a", NoPass = true, Commands = new List<string> { "+@nosuch" } }),
                Invalid("unknown-command", "unknown command", new UserSettings { Name = "a", NoPass = true, Commands = new List<string> { "+nosuch" } }),

                Cases.Sync(SuiteId, "disabled-without-password", "A disabled user needs no password", () =>
                {
                    AclUserStore store = Store(new UserSettings { Name = "off", Enabled = false });
                    Check.Null(store.Authenticate("off", ""), "disabled user never authenticates");
                }),

                Cases.Sync(SuiteId, "plain-and-hashed", "Plain-text passwords and SHA-256 hashes both authenticate", () =>
                {
                    AclUserStore store = Store(
                        new UserSettings { Name = "plain", Passwords = new List<string> { "s3cret" } },
                        new UserSettings { Name = "hashed", PasswordHashes = new List<string> { AclUser.HashPassword("s3cret").ToUpperInvariant() } });
                    Check.NotNull(store.Authenticate("plain", "s3cret"), "plain");
                    Check.NotNull(store.Authenticate("hashed", "s3cret"), "hashed (upper-case hex accepted)");
                    Check.Null(store.Authenticate("plain", "S3cret"), "passwords are case-sensitive");
                    Check.Null(store.Authenticate("Plain", "s3cret"), "user names are case-sensitive");
                    Check.Equal("8d969eef6ecad3c29a3a629280e686cf0c3f5d5a86aff3ca12020c923adc6c92", AclUser.HashPassword("123456"), "SHA-256 hex");
                }),

                Cases.Sync(SuiteId, "several-passwords", "Any of a user's passwords authenticates", () =>
                {
                    AclUserStore store = Store(new UserSettings { Name = "u", Passwords = new List<string> { "old", "new" } });
                    Check.NotNull(store.Authenticate("u", "old"));
                    Check.NotNull(store.Authenticate("u", "new"));
                }),

                Cases.Sync(SuiteId, "no-default-user", "Without a default user, connections start unauthenticated", () =>
                {
                    AclUserStore store = Store(new UserSettings { Name = "app", Passwords = new List<string> { "p" } });
                    Check.Null(store.InitialUser);
                    Check.Null(store.Authenticate("default", "p"));
                }),

                Cases.Sync(SuiteId, "rules", "Command rules apply in order, by category and by command", () =>
                {
                    AclUser user = new AclUser("u", true, true, new List<string>(), new List<string> { "-@all", "+@read", "-hgetall", "+set" }, new List<string> { "*" });
                    Check.True(user.CanRun(Command("get")), "get via @read");
                    Check.False(user.CanRun(Command("hgetall")), "hgetall removed");
                    Check.True(user.CanRun(Command("set")), "set added");
                    Check.False(user.CanRun(Command("del")), "del not allowed");

                    AclUser admin = new AclUser("a", true, true, new List<string>(), new List<string> { "+@all", "-@dangerous", "+client|list" }, new List<string> { "*" });
                    Check.True(admin.CanRun(Command("client|list")), "subcommand added back");
                    Check.False(admin.CanRun(Command("flushall")), "dangerous removed");
                }),

                Cases.Sync(SuiteId, "key-patterns", "Key patterns use Redis glob rules", () =>
                {
                    AclUser user = new AclUser("u", true, true, new List<string>(), new List<string> { "+@all" }, new List<string> { "app:*", "cfg:[ab]?" });
                    Check.True(user.CanAccessKey("app:1"));
                    Check.True(user.CanAccessKey("cfg:a1"));
                    Check.False(user.CanAccessKey("cfg:c1"));
                    Check.False(user.CanAccessKey("other"));
                    Check.True(GlobMatcher.IsMatch("h\\*llo", "h*llo"), "escape");
                    Check.False(GlobMatcher.IsMatch("h\\*llo", "hello"), "escaped star is literal");
                    Check.True(GlobMatcher.IsMatch("[^a]x", "bx"), "negated class");
                }),

                Cases.Sync(SuiteId, "from-json", "Users are read from redish.json", () =>
                {
                    string json = "{ \"Port\": 6379, \"Authentication\": { \"Users\": ["
                        + "{ \"Name\": \"default\", \"Enabled\": false },"
                        + "{ \"Name\": \"app\", \"Passwords\": [ \"p\" ], \"Commands\": [ \"+@all\", \"-@dangerous\" ], \"KeyPatterns\": [ \"app:*\" ] }"
                        + "] }, \"Storage\": { \"Mode\": \"Sqlite\", \"Sqlite\": { \"DatabaseFile\": \"./x.db\", \"Synchronous\": \"Full\" } } }";
                    ServerSettings settings = new Serializer().DeserializeJson<ServerSettings>(json);
                    AclUserStore store = new AclUserStore(settings.Authentication);
                    Check.Null(store.InitialUser, "default disabled");
                    Check.NotNull(store.Authenticate("app", "p"));
                    Check.Equal(StorageModeEnum.Sqlite, settings.Storage.Mode);
                    Check.Equal(SqliteSynchronousEnum.Full, settings.Storage.Sqlite.Synchronous);
                    Check.Equal("./x.db", settings.Storage.Sqlite.DatabaseFile);
                }),

                Cases.Sync(SuiteId, "sqlite-settings-bounds", "SQLite cache settings are validated", () =>
                {
                    SqliteSettings settings = new SqliteSettings();
                    Check.Throws<ArgumentOutOfRangeException>(() => settings.CacheMaxBytes = 1024);
                    Check.Throws<ArgumentOutOfRangeException>(() => settings.CacheShards = 0);
                    Check.Throws<ArgumentOutOfRangeException>(() => settings.CacheShards = 257);
                })
            };

            return new TestSuiteDescriptor(SuiteId, "Redish authentication settings", cases);
        }

        #endregion


        #region Private-Methods

        private static AclUserStore Store(params UserSettings[] users)
        {
            return new AclUserStore(new AuthenticationSettings { Users = new List<UserSettings>(users) });
        }

        private static CommandInfo Command(string name)
        {
            Check.True(CommandTable.TryGet(name, out CommandInfo info), "command " + name);
            return info;
        }

        private static TestCaseDescriptor Invalid(string id, string expectedText, params UserSettings[] users)
        {
            return Cases.Sync(SuiteId, "invalid-" + id, "Invalid settings are refused: " + id, () =>
            {
                ArgumentException ex = Check.Throws<ArgumentException>(() => Store(users));
                Check.StringContains(expectedText, ex.Message);
            });
        }

        #endregion

    }
}
