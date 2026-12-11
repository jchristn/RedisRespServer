namespace Redish.Server.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using RedisResp;
    using Redish.Server.Commands;
    using Redish.Server.Security;
    using Redish.Server.Utilities;
    using SyslogLogging;

    /// <summary>
    /// Handles the ACL command from the users configured in redish.json: WHOAMI, USERS, LIST, CAT. Users cannot be
    /// changed at runtime; the settings file is the source of truth.
    /// </summary>
    public class AclHandler
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private readonly LoggingModule _Logging;
        private readonly AclUserStore _Users;
        private readonly string _Header = "[AclHandler] ";

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="AclHandler"/> class.
        /// </summary>
        /// <param name="logging">The logging module.</param>
        /// <param name="users">The configured users.</param>
        public AclHandler(LoggingModule logging, AclUserStore users)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Users = users ?? throw new ArgumentNullException(nameof(users));
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Handles the ACL command.
        /// </summary>
        /// <param name="commandArgs">The command name followed by its arguments.</param>
        /// <param name="currentUser">The connection's user, or null when unauthenticated.</param>
        /// <param name="replies">The reply buffer.</param>
        public void HandleAclCommand(CommandArguments commandArgs, AclUser? currentUser, RespReplyBuffer replies)
        {
            RespReplies.Raw(replies, AclReply(commandArgs, currentUser));
        }

        #endregion


        #region Private-Methods

        private string AclReply(CommandArguments commandArgs, AclUser? currentUser)
        {
            if (commandArgs.Count < 2) return "-ERR wrong number of arguments for 'acl' command\r\n";

            string subCommand = commandArgs[1].ToUpperInvariant();
            switch (subCommand)
            {
                case "WHOAMI":
                    return Bulk(currentUser?.Name ?? "default");

                case "USERS":
                    List<string> names = new List<string>();
                    foreach (AclUser user in _Users.Users) names.Add(user.Name);
                    return Array(names);

                case "LIST":
                    List<string> descriptions = new List<string>();
                    foreach (AclUser user in _Users.Users) descriptions.Add(user.Describe());
                    return Array(descriptions);

                case "CAT":
                    if (commandArgs.Count == 2) return Array(new List<string>(CommandTable.AclCategories));
                    string category = commandArgs[2].ToLowerInvariant();
                    if (category == "all" || !CommandTable.IsCategory(category)) return "-ERR Unknown category '" + commandArgs[2] + "'\r\n";
                    List<string> commands = new List<string>();
                    foreach (CommandInfo info in CommandTable.All)
                    {
                        if (info.Categories.Contains(category)) commands.Add(info.Name);
                    }
                    return Array(commands);

                case "SETUSER":
                case "DELUSER":
                case "SAVE":
                case "LOAD":
                    _Logging.Debug(_Header + "refused ACL " + subCommand + ": users are configured in redish.json");
                    return "-ERR ACL " + subCommand + " is not supported: users are configured in redish.json\r\n";

                default:
                    return "-ERR unknown subcommand '" + commandArgs[1] + "'. Try ACL HELP.\r\n";
            }
        }

        private static string Bulk(string value)
        {
            return "$" + value.Length + "\r\n" + value + "\r\n";
        }

        private static string Array(List<string> values)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('*').Append(values.Count).Append("\r\n");
            foreach (string value in values) sb.Append(Bulk(value));
            return sb.ToString();
        }

        #endregion

    }
}
