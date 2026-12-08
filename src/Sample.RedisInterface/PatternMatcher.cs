namespace Sample.RedisInterface
{
    /// <summary>
    /// Simple glob-style pattern matching used by the HSCAN, KEYS, and SCAN command handlers.
    /// </summary>
    public static class PatternMatcher
    {

        #region Public-Members

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Determines whether text matches a pattern.
        /// </summary>
        /// <param name="text">The text to match.</param>
        /// <param name="pattern">The pattern (supports * wildcard).</param>
        /// <returns>True if the text matches the pattern.</returns>
        public static bool IsMatch(string text, string pattern)
        {
            if (pattern == "*") return true;
            if (pattern == text) return true;
            
            // Simple wildcard matching
            if (pattern.Contains("*"))
            {
                string[] parts = pattern.Split('*');
                if (parts.Length == 2)
                {
                    string prefix = parts[0];
                    string suffix = parts[1];
                    return text.StartsWith(prefix) && text.EndsWith(suffix) && text.Length >= prefix.Length + suffix.Length;
                }
            }
            
            return false;
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
