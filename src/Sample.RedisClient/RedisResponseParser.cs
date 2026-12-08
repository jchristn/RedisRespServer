namespace Sample.RedisClient
{
    using System.Collections.Generic;

    /// <summary>
    /// Detects and parses complete RESP replies received from a Redis server.
    /// </summary>
    internal static class RedisResponseParser
    {

        #region Public-Members

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Determines whether the buffered text holds a complete RESP reply.
        /// </summary>
        /// <param name="response">The buffered reply text.</param>
        /// <returns>True when a complete reply is available.</returns>
        public static bool IsCompleteResponse(string response)
        {
            if (string.IsNullOrEmpty(response)) return false;
            
            char firstChar = response[0];
            
            return firstChar switch
            {
                '+' or '-' or ':' => response.Contains("\r\n"),
                '$' => ParseBulkStringComplete(response),
                '*' => ParseArrayComplete(response),
                _ => false
            };
        }

        /// <summary>
        /// Parses a complete RESP reply.
        /// </summary>
        /// <param name="response">The reply text.</param>
        /// <returns>The parsed reply.</returns>
        public static RedisResponse ParseResponse(string response)
        {
            if (string.IsNullOrEmpty(response))
                return new RedisResponse(RedisResponseType.Error, "Empty response");

            char firstChar = response[0];
            
            return firstChar switch
            {
                '+' => ParseSimpleString(response),
                '-' => ParseError(response),
                ':' => ParseInteger(response),
                '$' => ParseBulkString(response),
                '*' => ParseArray(response),
                _ => new RedisResponse(RedisResponseType.Error, $"Unknown response type: {firstChar}")
            };
        }

        #endregion


        #region Private-Methods

        private static bool ParseBulkStringComplete(string response)
        {
            if (!response.StartsWith("$")) return false;
            
            // Find the first \r\n to get the length line
            int firstCrLf = response.IndexOf("\r\n");
            if (firstCrLf == -1) return false;
            
            string lengthLine = response[..firstCrLf];
            if (!int.TryParse(lengthLine[1..], out int length))
                return false;
            
            if (length == -1) 
                return response.Length >= firstCrLf + 2; // $-1\r\n (just need the final \r\n)
            
            // Calculate expected total response length: $<length>\r\n<content>\r\n
            int expectedLength = lengthLine.Length + 2 + length + 2; // header + \r\n + content + \r\n
            return response.Length >= expectedLength;
        }

        private static bool ParseArrayComplete(string response)
        {
            if (!response.StartsWith("*")) return false;
            
            // Find the first \r\n to get the count line
            int firstCrLf = response.IndexOf("\r\n");
            if (firstCrLf == -1) return false;
            
            string countLine = response[..firstCrLf];
            if (!int.TryParse(countLine[1..], out int count))
                return false;
            
            if (count == -1) return true; // Null array
            
            int position = firstCrLf + 2; // Skip past the first \r\n
            
            // Check if we have all array elements
            for (int i = 0; i < count; i++)
            {
                if (position >= response.Length) return false;
                
                char elementType = response[position];
                
                // Calculate where this element should end
                switch (elementType)
                {
                    case '+': // Simple string
                    case '-': // Error  
                    case ':': // Integer
                        int elementEnd = response.IndexOf("\r\n", position);
                        if (elementEnd == -1) return false;
                        position = elementEnd + 2;
                        break;
                        
                    case '$': // Bulk string
                        int lengthEnd = response.IndexOf("\r\n", position);
                        if (lengthEnd == -1) return false;
                        
                        string lengthStr = response[(position + 1)..lengthEnd];
                        if (!int.TryParse(lengthStr, out int bulkLength)) return false;
                        
                        if (bulkLength == -1)
                        {
                            position = lengthEnd + 2; // Just $-1\r\n
                        }
                        else
                        {
                            int expectedEnd = lengthEnd + 2 + bulkLength + 2; // $<len>\r\n<content>\r\n
                            if (response.Length < expectedEnd) return false;
                            position = expectedEnd;
                        }
                        break;
                        
                    case '*': // Nested array
                        return false; // Simplified - don't support nested arrays for completion check
                        
                    default:
                        return false; // Unknown element type
                }
            }
            
            return true; // All elements accounted for
        }

        private static RedisResponse ParseSimpleString(string response)
        {
            string content = response[1..].TrimEnd('\r', '\n');
            return new RedisResponse(RedisResponseType.SimpleString, content);
        }

        private static RedisResponse ParseError(string response)
        {
            string content = response[1..].TrimEnd('\r', '\n');
            return new RedisResponse(RedisResponseType.Error, content);
        }

        private static RedisResponse ParseInteger(string response)
        {
            string content = response[1..].TrimEnd('\r', '\n');
            if (long.TryParse(content, out long value))
            {
                return new RedisResponse(RedisResponseType.Integer, value);
            }
            return new RedisResponse(RedisResponseType.Error, $"Invalid integer: {content}");
        }

        private static RedisResponse ParseBulkString(string response)
        {
            if (!response.StartsWith("$"))
                return new RedisResponse(RedisResponseType.Error, "Invalid bulk string format");

            // Find the first \r\n to get the length line
            int firstCrLf = response.IndexOf("\r\n");
            if (firstCrLf == -1)
                return new RedisResponse(RedisResponseType.Error, "Invalid bulk string format");

            string lengthLine = response[..firstCrLf];
            if (!int.TryParse(lengthLine[1..], out int length))
                return new RedisResponse(RedisResponseType.Error, "Invalid bulk string length");

            if (length == -1)
                return new RedisResponse(RedisResponseType.Null, null);

            // Extract content starting after the first \r\n
            int contentStartIndex = firstCrLf + 2;
            if (response.Length < contentStartIndex + length)
                return new RedisResponse(RedisResponseType.Error, "Incomplete bulk string");

            string content = response.Substring(contentStartIndex, length);
            return new RedisResponse(RedisResponseType.BulkString, content);
        }

        private static RedisResponse ParseArray(string response)
        {
            if (!response.StartsWith("*"))
                return new RedisResponse(RedisResponseType.Error, "Invalid array format");

            // Find the first \r\n to get the count line
            int firstCrLf = response.IndexOf("\r\n");
            if (firstCrLf == -1)
                return new RedisResponse(RedisResponseType.Error, "Invalid array format");

            string countLine = response[..firstCrLf];
            if (!int.TryParse(countLine[1..], out int count))
                return new RedisResponse(RedisResponseType.Error, "Invalid array count");

            if (count == -1)
                return new RedisResponse(RedisResponseType.Null, null);

            List<object> elements = new List<object>();
            int position = firstCrLf + 2; // Skip past the first \r\n

            for (int i = 0; i < count; i++)
            {
                if (position >= response.Length)
                    return new RedisResponse(RedisResponseType.Error, "Incomplete array");

                // Determine the type of the current element
                char elementType = response[position];
                int elementEnd = position;

                // Find the end of this element based on its type
                switch (elementType)
                {
                    case '+': // Simple string
                    case '-': // Error
                    case ':': // Integer
                        elementEnd = response.IndexOf("\r\n", position);
                        if (elementEnd == -1) 
                            return new RedisResponse(RedisResponseType.Error, "Incomplete array element");
                        elementEnd += 2; // Include the \r\n
                        break;

                    case '$': // Bulk string
                        int lengthEnd = response.IndexOf("\r\n", position);
                        if (lengthEnd == -1)
                            return new RedisResponse(RedisResponseType.Error, "Incomplete bulk string length");
                        
                        string lengthStr = response[(position + 1)..lengthEnd];
                        if (!int.TryParse(lengthStr, out int bulkLength))
                            return new RedisResponse(RedisResponseType.Error, "Invalid bulk string length");
                        
                        if (bulkLength == -1)
                        {
                            elementEnd = lengthEnd + 2; // Just $-1\r\n
                        }
                        else
                        {
                            elementEnd = lengthEnd + 2 + bulkLength + 2; // $<len>\r\n<content>\r\n
                        }
                        break;

                    case '*': // Nested array - recursively calculate size
                        int nestedCountEnd = response.IndexOf("\r\n", position);
                        if (nestedCountEnd == -1)
                            return new RedisResponse(RedisResponseType.Error, "Incomplete nested array");
                        
                        // For simplicity, find the end by recursively parsing
                        // This is a simplified approach - in practice you'd need full recursive parsing
                        return new RedisResponse(RedisResponseType.Error, "Nested arrays not fully supported");

                    default:
                        return new RedisResponse(RedisResponseType.Error, $"Unknown element type: {elementType}");
                }

                // Extract the element response
                string elementResponse = response[position..elementEnd];
                RedisResponse elementResult = ParseResponse(elementResponse);
                elements.Add(elementResult.Value ?? "(null)");
                
                position = elementEnd;
            }

            return new RedisResponse(RedisResponseType.Array, elements);
        }

        #endregion

    }
}
