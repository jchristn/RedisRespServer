namespace Redish.Server.Settings
{
    using System.Collections.Generic;

    /// <summary>
    /// One user in <see cref="AuthenticationSettings"/>, with Redis ACL semantics.
    /// </summary>
    public class UserSettings
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the user name. The user named <c>default</c> is the one <c>AUTH &lt;password&gt;</c> uses and,
        /// with <see cref="NoPass"/>, the one connections start as.
        /// </summary>
        public string Name { get; set; } = "default";

        /// <summary>
        /// Gets or sets whether the user can authenticate. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Gets or sets whether any password (or none) authenticates the user, as Redis's <c>nopass</c>. Default false.
        /// </summary>
        public bool NoPass { get; set; } = false;

        /// <summary>
        /// Gets or sets plain-text passwords. Convenient for development; prefer <see cref="PasswordHashes"/>.
        /// </summary>
        public List<string> Passwords { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets SHA-256 hashes of passwords, as lowercase or uppercase hex (Redis's <c>#&lt;hash&gt;</c>).
        /// </summary>
        public List<string> PasswordHashes { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets command rules applied in order, in Redis ACL syntax: <c>+@all</c>, <c>-@all</c>,
        /// <c>+@category</c>, <c>-@category</c>, <c>+command</c>, <c>-command</c>, <c>+command|subcommand</c>,
        /// <c>allcommands</c>, <c>nocommands</c>. Default <c>+@all</c>.
        /// </summary>
        public List<string> Commands { get; set; } = new List<string> { "+@all" };

        /// <summary>
        /// Gets or sets the key patterns (Redis glob syntax) the user may access. Default <c>*</c> (all keys).
        /// </summary>
        public List<string> KeyPatterns { get; set; } = new List<string> { "*" };

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="UserSettings"/> class.
        /// </summary>
        public UserSettings()
        {
        }

        #endregion

    }
}
