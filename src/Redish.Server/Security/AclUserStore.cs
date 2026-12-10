namespace Redish.Server.Security
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Redish.Server.Settings;

    /// <summary>
    /// The users configured in <see cref="AuthenticationSettings"/>, validated and resolved.
    /// </summary>
    public sealed class AclUserStore
    {

        #region Public-Members

        /// <summary>
        /// Gets the user connections start as, or null when connections must authenticate first. That is
        /// <c>default</c> when it exists, is enabled, and has nopass, as in Redis.
        /// </summary>
        public AclUser? InitialUser { get; }

        /// <summary>
        /// Gets the users, sorted by name.
        /// </summary>
        public IReadOnlyList<AclUser> Users { get; }

        #endregion


        #region Private-Members

        private readonly Dictionary<string, AclUser> _ByName;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="AclUserStore"/> class.
        /// </summary>
        /// <param name="settings">The authentication settings.</param>
        /// <exception cref="ArgumentException">Thrown when the settings are invalid; the message names the problem.</exception>
        public AclUserStore(AuthenticationSettings settings)
        {
            settings = settings ?? new AuthenticationSettings();
            _ByName = new Dictionary<string, AclUser>(StringComparer.Ordinal);
            foreach (UserSettings user in settings.Users)
            {
                if (user == null) continue;
                if (_ByName.ContainsKey(user.Name ?? "")) throw new ArgumentException("Authentication: user '" + user.Name + "' is defined twice.");

                List<string> hashes = new List<string>(user.PasswordHashes ?? new List<string>());
                foreach (string password in user.Passwords ?? new List<string>()) hashes.Add(AclUser.HashPassword(password));
                if (user.Enabled && !user.NoPass && hashes.Count == 0)
                    throw new ArgumentException("Authentication: user '" + user.Name + "' is enabled but has no password and no NoPass.");

                _ByName[user.Name ?? ""] = new AclUser(user.Name ?? "", user.Enabled, user.NoPass, hashes, user.Commands, user.KeyPatterns);
            }

            Users = _ByName.Values.OrderBy(u => u.Name, StringComparer.Ordinal).ToList();
            if (_ByName.TryGetValue("default", out AclUser? defaultUser) && defaultUser.Enabled && defaultUser.NoPass)
            {
                InitialUser = defaultUser;
            }
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Finds a user by name.
        /// </summary>
        /// <param name="name">The user name (case-sensitive, as in Redis).</param>
        /// <param name="user">The user when found.</param>
        /// <returns>True when found.</returns>
        public bool TryGet(string name, out AclUser? user)
        {
            return _ByName.TryGetValue(name, out user);
        }

        /// <summary>
        /// Authenticates a user name and password.
        /// </summary>
        /// <param name="name">The user name.</param>
        /// <param name="password">The password.</param>
        /// <returns>The user, or null for an unknown or disabled user or a wrong password.</returns>
        public AclUser? Authenticate(string name, string password)
        {
            if (!_ByName.TryGetValue(name, out AclUser? user)) return null;
            return user.CheckPassword(password) ? user : null;
        }

        #endregion

    }
}
