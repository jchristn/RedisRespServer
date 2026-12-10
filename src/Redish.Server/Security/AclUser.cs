namespace Redish.Server.Security
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using Redish.Server.Commands;

    /// <summary>
    /// A configured user with its resolved permissions.
    /// </summary>
    public sealed class AclUser
    {

        #region Public-Members

        /// <summary>
        /// Gets the user name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets whether the user can authenticate.
        /// </summary>
        public bool Enabled { get; }

        /// <summary>
        /// Gets whether any password authenticates the user.
        /// </summary>
        public bool NoPass { get; }

        /// <summary>
        /// Gets the command rules as configured.
        /// </summary>
        public IReadOnlyList<string> CommandRules { get; }

        /// <summary>
        /// Gets the key patterns as configured.
        /// </summary>
        public IReadOnlyList<string> KeyPatterns { get; }

        /// <summary>
        /// Gets the SHA-256 password hashes as lowercase hex.
        /// </summary>
        public IReadOnlyList<string> PasswordHashes { get; }

        #endregion


        #region Private-Members

        private readonly HashSet<string> _AllowedCommands;
        private readonly bool _AllowsUnlisted;
        private readonly bool _AllKeys;
        private readonly List<byte[]> _HashBytes;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="AclUser"/> class.
        /// </summary>
        /// <param name="name">User name.</param>
        /// <param name="enabled">Whether the user can authenticate.</param>
        /// <param name="noPass">Whether any password authenticates the user.</param>
        /// <param name="passwordHashes">SHA-256 password hashes as hex.</param>
        /// <param name="commandRules">Command rules in Redis ACL syntax, applied in order.</param>
        /// <param name="keyPatterns">Key patterns in Redis glob syntax.</param>
        /// <exception cref="ArgumentException">Thrown for an invalid rule, category, command, or hash.</exception>
        public AclUser(string name, bool enabled, bool noPass, IEnumerable<string> passwordHashes, IEnumerable<string> commandRules, IEnumerable<string> keyPatterns)
        {
            if (string.IsNullOrEmpty(name) || name.IndexOf(' ') >= 0) throw new ArgumentException("User names must be non-empty and contain no spaces.");
            Name = name;
            Enabled = enabled;
            NoPass = noPass;

            List<string> hashes = new List<string>();
            _HashBytes = new List<byte[]>();
            foreach (string hash in passwordHashes ?? new List<string>())
            {
                byte[] bytes;
                try
                {
                    bytes = Convert.FromHexString(hash ?? "");
                }
                catch (FormatException)
                {
                    throw new ArgumentException("User '" + name + "': password hash '" + hash + "' is not hex.");
                }

                if (bytes.Length != 32) throw new ArgumentException("User '" + name + "': password hashes must be SHA-256 (64 hex characters).");
                hashes.Add(Convert.ToHexString(bytes).ToLowerInvariant());
                _HashBytes.Add(bytes);
            }

            PasswordHashes = hashes;

            List<string> rules = new List<string>(commandRules ?? new List<string>());
            CommandRules = rules;
            _AllowedCommands = new HashSet<string>(StringComparer.Ordinal);
            _AllowsUnlisted = false;
            foreach (string rawRule in rules)
            {
                string rule = (rawRule ?? "").Trim().ToLowerInvariant();
                if (rule == "allcommands") rule = "+@all";
                if (rule == "nocommands") rule = "-@all";
                if (rule.Length < 2 || (rule[0] != '+' && rule[0] != '-'))
                    throw new ArgumentException("User '" + name + "': invalid command rule '" + rawRule + "'.");

                bool allow = rule[0] == '+';
                string target = rule.Substring(1);
                if (target.StartsWith("@"))
                {
                    string category = target.Substring(1);
                    if (!CommandTable.IsCategory(category))
                        throw new ArgumentException("User '" + name + "': unknown command category '" + category + "'.");
                    if (category == "all") _AllowsUnlisted = allow;
                    foreach (CommandInfo info in CommandTable.All)
                    {
                        if (info.HasCategory(category)) Apply(info.Name, allow);
                    }
                }
                else
                {
                    if (!CommandTable.TryGet(target, out CommandInfo? info) || info == null)
                        throw new ArgumentException("User '" + name + "': unknown command '" + target + "'.");
                    Apply(info.Name, allow);
                    if (info.Container == null)
                    {
                        // A container rule covers all of its subcommands.
                        foreach (CommandInfo sub in CommandTable.All)
                        {
                            if (sub.Container == info.Name) Apply(sub.Name, allow);
                        }
                    }
                }
            }

            List<string> patterns = new List<string>(keyPatterns ?? new List<string>());
            KeyPatterns = patterns;
            _AllKeys = patterns.Contains("*");
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Gets whether a password authenticates the user. Compares hashes in constant time.
        /// </summary>
        /// <param name="password">The password offered.</param>
        /// <returns>True when the user is enabled and the password matches (or the user has nopass).</returns>
        public bool CheckPassword(string password)
        {
            if (!Enabled) return false;
            if (NoPass) return true;

            // Arguments are Latin-1 decoded, so this recovers the password's bytes exactly.
            byte[] offered = SHA256.HashData(Encoding.Latin1.GetBytes(password ?? ""));
            bool match = false;
            foreach (byte[] hash in _HashBytes)
            {
                if (CryptographicOperations.FixedTimeEquals(offered, hash)) match = true;
            }

            return match;
        }

        /// <summary>
        /// Gets whether the user may run a command.
        /// </summary>
        /// <param name="info">The command or subcommand entry.</param>
        /// <returns>True when allowed.</returns>
        public bool CanRun(CommandInfo info)
        {
            return _AllowedCommands.Contains(info.Name);
        }

        /// <summary>
        /// Gets whether the user may run a command that is not in the command table.
        /// </summary>
        /// <returns>True when the user's last <c>@all</c> rule allowed everything.</returns>
        public bool CanRunUnlisted()
        {
            return _AllowsUnlisted;
        }

        /// <summary>
        /// Gets whether the user may access a key.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>True when a key pattern matches.</returns>
        public bool CanAccessKey(string key)
        {
            if (_AllKeys) return true;
            foreach (string pattern in KeyPatterns)
            {
                if (GlobMatcher.IsMatch(pattern, key)) return true;
            }

            return false;
        }

        /// <summary>
        /// Describes the user as <c>ACL LIST</c> does.
        /// </summary>
        /// <returns>The description.</returns>
        public string Describe()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("user ").Append(Name).Append(Enabled ? " on" : " off");
            if (NoPass) sb.Append(" nopass");
            sb.Append(" sanitize-payload");
            foreach (string hash in PasswordHashes) sb.Append(" #").Append(hash);
            foreach (string pattern in KeyPatterns) sb.Append(" ~").Append(pattern);
            sb.Append(Name == "default" ? " &*" : " resetchannels");

            // Redis describes permissions starting from +@all or -@all; rules that do not start with one get -@all.
            bool startsWithAll = CommandRules.Count > 0 && IsAllRule(CommandRules[0]);
            if (!startsWithAll) sb.Append(" -@all");
            foreach (string rule in CommandRules)
            {
                string normalized = rule.Trim().ToLowerInvariant();
                if (normalized == "allcommands") normalized = "+@all";
                if (normalized == "nocommands") normalized = "-@all";
                sb.Append(' ').Append(normalized);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Computes the SHA-256 hash of a password as lowercase hex, as stored in <see cref="PasswordHashes"/>.
        /// </summary>
        /// <param name="password">The password.</param>
        /// <returns>The hash as lowercase hex.</returns>
        public static string HashPassword(string password)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password ?? ""))).ToLowerInvariant();
        }

        #endregion


        #region Private-Methods

        private void Apply(string command, bool allow)
        {
            if (allow) _AllowedCommands.Add(command);
            else _AllowedCommands.Remove(command);
        }

        private static bool IsAllRule(string rule)
        {
            string r = rule.Trim().ToLowerInvariant();
            return r == "+@all" || r == "-@all" || r == "allcommands" || r == "nocommands";
        }

        #endregion

    }
}
