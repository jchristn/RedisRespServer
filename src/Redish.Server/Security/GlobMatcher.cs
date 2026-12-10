namespace Redish.Server.Security
{
    using System;

    /// <summary>
    /// Redis's glob matching (<c>stringmatchlen</c>): <c>*</c>, <c>?</c>, <c>[abc]</c>, <c>[^abc]</c>, <c>[a-z]</c>,
    /// and <c>\</c> to escape. Used for ACL key patterns, KEYS, and SCAN MATCH.
    /// </summary>
    public static class GlobMatcher
    {

        #region Public-Methods

        /// <summary>
        /// Gets whether a string matches a Redis glob pattern (case-sensitive).
        /// </summary>
        /// <param name="pattern">The pattern.</param>
        /// <param name="value">The string to test.</param>
        /// <returns>True on a match.</returns>
        public static bool IsMatch(string pattern, string value)
        {
            if (pattern == null) throw new ArgumentNullException(nameof(pattern));
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (pattern == "*") return true;
            return Match(pattern, 0, value, 0, 0);
        }

        /// <summary>
        /// Gets the literal prefix of a pattern (the text before its first special character), for narrowing a
        /// sorted key lookup.
        /// </summary>
        /// <param name="pattern">The pattern.</param>
        /// <returns>The literal prefix, possibly empty.</returns>
        public static string LiteralPrefix(string pattern)
        {
            int i = 0;
            while (i < pattern.Length && pattern[i] != '*' && pattern[i] != '?' && pattern[i] != '[' && pattern[i] != '\\') i++;
            return pattern.Substring(0, i);
        }

        #endregion


        #region Private-Methods

        private static bool Match(string p, int pi, string s, int si, int depth)
        {
            // Redis limits recursion the same way to keep pathological patterns linear.
            if (depth > 1000) return false;

            while (pi < p.Length && si <= s.Length)
            {
                char pc = p[pi];
                if (pc == '*')
                {
                    while (pi + 1 < p.Length && p[pi + 1] == '*') pi++;
                    if (pi + 1 == p.Length) return true;
                    for (int start = si; start <= s.Length; start++)
                    {
                        if (Match(p, pi + 1, s, start, depth + 1)) return true;
                    }

                    return false;
                }

                if (si == s.Length) return false;

                if (pc == '?')
                {
                    si++;
                    pi++;
                    continue;
                }

                if (pc == '[')
                {
                    pi++;
                    bool not = pi < p.Length && p[pi] == '^';
                    if (not) pi++;
                    bool matched = false;
                    while (pi < p.Length && p[pi] != ']')
                    {
                        if (p[pi] == '\\' && pi + 1 < p.Length)
                        {
                            pi++;
                            if (p[pi] == s[si]) matched = true;
                        }
                        else if (pi + 2 < p.Length && p[pi + 1] == '-')
                        {
                            char lo = p[pi];
                            char hi = p[pi + 2];
                            if (lo > hi) { char t = lo; lo = hi; hi = t; }
                            if (s[si] >= lo && s[si] <= hi) matched = true;
                            pi += 2;
                        }
                        else if (p[pi] == s[si])
                        {
                            matched = true;
                        }

                        pi++;
                    }

                    // An unterminated class ends at the end of the pattern, as in Redis.
                    if (not) matched = !matched;
                    if (!matched) return false;
                    si++;
                    if (pi < p.Length) pi++;
                    continue;
                }

                if (pc == '\\' && pi + 1 < p.Length)
                {
                    pi++;
                    pc = p[pi];
                }

                if (pc != s[si]) return false;
                si++;
                pi++;
            }

            while (pi < p.Length && p[pi] == '*') pi++;
            return pi == p.Length && si == s.Length;
        }

        #endregion

    }
}
