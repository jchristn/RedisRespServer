namespace Sample.RedisClient
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// Encodes commands as RESP and formats replies for display.
    /// </summary>
    internal static class RedisResponseFormatter
    {

        #region Public-Members

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Formats a reply for display in the style of redis-cli.
        /// </summary>
        /// <param name="response">The reply.</param>
        /// <returns>The display text.</returns>
        public static string FormatResponse(RedisResponse response)
        {
            return response.Type switch
            {
                RedisResponseType.SimpleString => $"(string) \"{response.Value}\"",
                RedisResponseType.Error => $"(error) {response.Value}",
                RedisResponseType.Integer => $"(integer) {response.Value}",
                RedisResponseType.BulkString => response.Value != null ? $"(string) \"{response.Value}\"" : "(nil)",
                RedisResponseType.Null => "(nil)",
                RedisResponseType.Array => FormatArray(response.Value as List<object>),
                _ => $"(unknown) {response.Value}"
            };
        }

        /// <summary>
        /// Encodes a space-separated command line as a RESP array of bulk strings.
        /// </summary>
        /// <param name="command">The command line.</param>
        /// <returns>The RESP-encoded command.</returns>
        public static string FormatAsRespCommand(string command)
        {
            string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            StringBuilder sb = new StringBuilder();
            
            sb.AppendLine($"*{parts.Length}");
            
            foreach (string part in parts)
            {
                sb.AppendLine($"${part.Length}");
                sb.AppendLine(part);
            }
            
            return sb.ToString();
        }

        #endregion


        #region Private-Methods

        private static string FormatArray(List<object>? array)
        {
            if (array == null || array.Count == 0)
                return "(empty list or set)";

            StringBuilder result = new StringBuilder();
            for (int i = 0; i < array.Count; i++)
            {
                result.AppendLine($"{i + 1}) \"{array[i]}\"");
            }
            return result.ToString().TrimEnd();
        }

        #endregion

    }
}
