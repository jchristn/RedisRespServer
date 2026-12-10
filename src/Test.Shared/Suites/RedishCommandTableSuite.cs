namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using Redish.Server.Commands;
    using Test.Shared.Infrastructure;
    using Touchstone.Core;

    /// <summary>
    /// The command table that drives arity checks, permissions, and key locks matches the pinned Redis's
    /// <c>COMMAND INFO</c>: arity, flags, key positions, and ACL categories, for commands and subcommands.
    /// </summary>
    public static class RedishCommandTableSuite
    {

        #region Private-Members

        private const string SuiteId = "RedishCommandTable";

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
                Cases.Async(SuiteId, "matches-redis", "Every entry matches the pinned Redis's COMMAND INFO", async ct =>
                {
                    if (!RedisReference.IsAvailable()) return;

                    Dictionary<string, List<object>> reference = await LoadReferenceAsync();
                    int compared = 0;
                    foreach (CommandInfo info in CommandTable.All)
                    {
                        if (!reference.TryGetValue(info.Name, out List<object> entry)) continue;
                        compared++;
                        Check.Equal((long)info.Arity, (long)entry[1], info.Name + " arity");
                        Check.Equal(Join(Strings(entry[2])), Join(info.Flags), info.Name + " flags");
                        Check.Equal((long)info.FirstKey, (long)entry[3], info.Name + " first key");
                        Check.Equal((long)info.LastKey, (long)entry[4], info.Name + " last key");
                        Check.Equal((long)info.KeyStep, (long)entry[5], info.Name + " key step");
                        Check.Equal(Join(Strings(entry[6]).Select(c => c.TrimStart('@'))), Join(info.Categories), info.Name + " categories");
                    }

                    Check.True(compared >= CommandTable.All.Count - 2, "compared " + compared + " of " + CommandTable.All.Count);
                }),

                Cases.Async(SuiteId, "categories-match-redis", "The ACL categories match ACL CAT on the pinned Redis", async ct =>
                {
                    if (!RedisReference.IsAvailable()) return;

                    using (RespRawClient client = await ConnectReferenceAsync())
                    {
                        List<object> categories = (List<object>)await Pipeline.SendOneAsync(client, "ACL", "CAT");
                        Check.Equal(Join(Strings(categories)), Join(CommandTable.AclCategories));
                    }
                }),

                Cases.Sync(SuiteId, "resolve", "Requests resolve to the subcommand entry when there is one", () =>
                {
                    Check.Equal("client|list", CommandTable.Resolve(new[] { "CLIENT", "LIST" }).Name);
                    Check.Equal("client", CommandTable.Resolve(new[] { "client", "nosuch" }).Name);
                    Check.Equal("get", CommandTable.Resolve(new[] { "GeT", "k" }).Name);
                    Check.Null(CommandTable.Resolve(new[] { "nosuch" }));
                }),

                Cases.Sync(SuiteId, "key-indexes", "Key positions cover fixed, variadic, and stepped commands", () =>
                {
                    Check.SequenceEqual(new[] { 1 }, Command("get").GetKeyIndexes(2));
                    Check.SequenceEqual(new[] { 1, 2, 3 }, Command("del").GetKeyIndexes(4));
                    Check.SequenceEqual(new[] { 1, 3 }, Command("mset").GetKeyIndexes(5));
                    Check.SequenceEqual(new[] { 1, 2 }, Command("mget").GetKeyIndexes(3));
                    Check.Equal(0, Command("ping").GetKeyIndexes(1).Count);
                    Check.True(Command("flushall").IsKeyspaceWide, "flushall");
                    Check.True(Command("auth").IsNoAuth, "auth is no_auth");
                    Check.True(Command("set").IsWrite, "set writes");
                    Check.False(Command("get").IsWrite, "get reads");
                })
            };

            return new TestSuiteDescriptor(SuiteId, "Redish command table", cases);
        }

        #endregion


        #region Private-Methods

        private static CommandInfo Command(string name)
        {
            Check.True(CommandTable.TryGet(name, out CommandInfo info), "command " + name);
            return info;
        }

        private static async Task<RespRawClient> ConnectReferenceAsync()
        {
            string[] parts = RedisReference.Endpoint.Split(':');
            RespRawClient client = new RespRawClient();
            await client.ConnectAsync(parts[0], int.Parse(parts[1]));
            return client;
        }

        // COMMAND INFO for every top-level name in the table, with subcommands keyed as container|sub.
        private static async Task<Dictionary<string, List<object>>> LoadReferenceAsync()
        {
            List<string> names = CommandTable.All.Where(c => c.Container == null).Select(c => c.Name).ToList();
            List<string> args = new List<string> { "COMMAND", "INFO" };
            args.AddRange(names);

            Dictionary<string, List<object>> entries = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            using (RespRawClient client = await ConnectReferenceAsync())
            {
                List<object> reply = (List<object>)await Pipeline.SendOneAsync(client, args.ToArray());
                foreach (object item in reply)
                {
                    if (!(item is List<object> entry)) continue;
                    entries[(string)entry[0]] = entry;
                    if (entry.Count > 9 && entry[9] is List<object> subcommands)
                    {
                        foreach (object sub in subcommands)
                        {
                            List<object> subEntry = (List<object>)sub;
                            entries[(string)subEntry[0]] = subEntry;
                        }
                    }
                }
            }

            return entries;
        }

        private static List<string> Strings(object value)
        {
            List<string> result = new List<string>();
            foreach (object item in (List<object>)value) result.Add((string)item);
            return result;
        }

        private static string Join(IEnumerable<string> values)
        {
            return string.Join(",", values.OrderBy(v => v, StringComparer.Ordinal));
        }

        #endregion

    }
}
