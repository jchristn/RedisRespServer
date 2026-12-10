namespace Redish.Server.Settings
{
    using System.Collections.Generic;

    /// <summary>
    /// Users, passwords, and permissions, with Redis ACL semantics.
    /// </summary>
    /// <remarks>
    /// A connection starts authenticated as <c>default</c> when that user exists, is enabled, and has
    /// <see cref="UserSettings.NoPass"/>; that is the default configuration, so authentication is off unless the
    /// settings say otherwise. Otherwise a connection must <c>AUTH</c> (or <c>HELLO ... AUTH</c>) first.
    /// </remarks>
    public class AuthenticationSettings
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the users. Never null; assigning null restores the default (a <c>default</c> user with
        /// <c>nopass</c> and every permission).
        /// </summary>
        public List<UserSettings> Users
        {
            get => _Users;
            set => _Users = value ?? CreateDefaultUsers();
        }

        #endregion


        #region Private-Members

        private List<UserSettings> _Users = CreateDefaultUsers();

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="AuthenticationSettings"/> class.
        /// </summary>
        public AuthenticationSettings()
        {
        }

        #endregion


        #region Private-Methods

        private static List<UserSettings> CreateDefaultUsers()
        {
            return new List<UserSettings>
            {
                new UserSettings { Name = "default", Enabled = true, NoPass = true }
            };
        }

        #endregion

    }
}
