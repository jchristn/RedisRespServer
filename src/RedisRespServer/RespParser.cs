namespace RedisResp
{
    using System.Collections.Generic;

    /// <summary>
    /// Parses RESP2 and RESP3 messages from buffered client data.
    /// </summary>
    /// <remarks>
    /// Parsing is stateless: each call inspects the data from its start and returns null when a complete
    /// message is not yet available, so the caller can wait for more bytes.
    /// </remarks>
    internal static class RespParser
    {

        #region Public-Members

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Determines whether a character is a RESP2 or RESP3 type prefix.
        /// </summary>
        /// <param name="c">The leading character of a message.</param>
        /// <returns>True when the character introduces a RESP type.</returns>
        internal static bool IsRespPrefix(char c)
        {
            switch (c)
            {
                case '+':
                case '-':
                case ':':
                case '$':
                case '*':
                case ',':
                case '#':
                case '(':
                case '!':
                case '=':
                case '%':
                case '~':
                case '|':
                case '>':
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Attempts to parse one complete RESP message from the start of the supplied data, preserving the raw bytes of bulk strings.
        /// </summary>
        /// <param name="data">The buffered data, beginning at the message to parse.</param>
        /// <param name="rawByteBuffer">The raw bytes backing the buffered data.</param>
        /// <param name="byteOffset">The offset into <paramref name="rawByteBuffer"/> at which <paramref name="data"/> begins.</param>
        /// <returns>The parse result, or null when the data is incomplete or not a recognized RESP message.</returns>
        internal static RespParseResult TryParseRespMessageWithBytes(string data, List<byte> rawByteBuffer, int byteOffset)
        {
            if (string.IsNullOrEmpty(data)) return null;

            char firstChar = data[0];
            int crlfIndex = data.IndexOf("\r\n");
            if (crlfIndex == -1) return null; // Not enough data

            string content = data.Substring(1, crlfIndex - 1);

            switch (firstChar)
            {
                case '+': // Simple String
                    return new RespParseResult(content, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case '-': // Error
                    return new RespParseResult(content, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case ':': // Integer
                    long parsedInt;
                    object intValue = long.TryParse(content, out parsedInt) ? parsedInt : (object)content;
                    return new RespParseResult(intValue, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case '$': // Bulk String - PRESERVE RAW BYTES
                    if (!int.TryParse(content, out int length)) return null;

                    if (length == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    int expectedEndIndex = crlfIndex + 2 + length + 2; // command + length + data + \r\n
                    if (data.Length < expectedEndIndex) return null; // Not enough data

                    // Extract raw bytes for bulk string data
                    int bulkDataStartByte = byteOffset + crlfIndex + 2;
                    byte[] bulkDataBytes = new byte[length];
                    if (bulkDataStartByte + length <= rawByteBuffer.Count)
                    {
                        for (int i = 0; i < length; i++)
                        {
                            bulkDataBytes[i] = rawByteBuffer[bulkDataStartByte + i];
                        }
                    }

                    string bulkData = data.Substring(crlfIndex + 2, length);
                    return new RespParseResult(bulkData, data.Substring(0, expectedEndIndex), expectedEndIndex, bulkDataBytes);

                case '*': // Array
                    if (!int.TryParse(content, out int arrayLength)) return null;

                    if (arrayLength == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    List<object> elements = new List<object>();
                    List<byte[]> elementBytes = new List<byte[]>(); // Track raw bytes for each element
                    int consumed = crlfIndex + 2;
                    int consumedBytes = byteOffset + consumed;

                    for (int i = 0; i < arrayLength; i++)
                    {
                        string remainingData = data.Substring(consumed);
                        RespParseResult elementResult = TryParseRespMessageWithBytes(remainingData, rawByteBuffer, consumedBytes);

                        if (elementResult == null) return null; // Not enough data

                        elements.Add(elementResult.Message);
                        elementBytes.Add(elementResult.RawBytes);
                        consumed += elementResult.BytesConsumed;
                        consumedBytes += elementResult.BytesConsumed;
                    }

                    // Store element bytes in a way that can be retrieved
                    return new RespParseResult(elements.ToArray(), data.Substring(0, consumed), consumed);

                case ',': // Double (RESP3)
                    if (double.TryParse(content, out double doubleValue))
                    {
                        return new RespParseResult(doubleValue, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }
                    return new RespParseResult(content, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case '#': // Boolean (RESP3)
                    if (content == "t")
                    {
                        return new RespParseResult(true, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }
                    else if (content == "f")
                    {
                        return new RespParseResult(false, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }
                    return new RespParseResult(content, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case '(': // BigNumber (RESP3)
                    return new RespParseResult(content, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case '!': // BlobError (RESP3) - similar to bulk string but represents an error
                    if (!int.TryParse(content, out int errorLength)) return null;

                    if (errorLength == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    int expectedErrorEndIndex = crlfIndex + 2 + errorLength + 2;
                    if (data.Length < expectedErrorEndIndex) return null;

                    // Extract raw bytes for blob error data
                    int errorDataStartByte = byteOffset + crlfIndex + 2;
                    byte[] errorDataBytes = new byte[errorLength];
                    if (errorDataStartByte + errorLength <= rawByteBuffer.Count)
                    {
                        for (int i = 0; i < errorLength; i++)
                        {
                            errorDataBytes[i] = rawByteBuffer[errorDataStartByte + i];
                        }
                    }

                    string errorData = data.Substring(crlfIndex + 2, errorLength);
                    return new RespParseResult(new { Type = "BlobError", Message = errorData }, data.Substring(0, expectedErrorEndIndex), expectedErrorEndIndex, errorDataBytes);

                case '=': // VerbatimString (RESP3) - similar to bulk string with encoding prefix
                    if (!int.TryParse(content, out int verbatimLength)) return null;

                    if (verbatimLength == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    int expectedVerbatimEndIndex = crlfIndex + 2 + verbatimLength + 2;
                    if (data.Length < expectedVerbatimEndIndex) return null;

                    // Extract raw bytes for verbatim string data
                    int verbatimDataStartByte = byteOffset + crlfIndex + 2;
                    byte[] verbatimDataBytes = new byte[verbatimLength];
                    if (verbatimDataStartByte + verbatimLength <= rawByteBuffer.Count)
                    {
                        for (int i = 0; i < verbatimLength; i++)
                        {
                            verbatimDataBytes[i] = rawByteBuffer[verbatimDataStartByte + i];
                        }
                    }

                    string verbatimData = data.Substring(crlfIndex + 2, verbatimLength);
                    return new RespParseResult(verbatimData, data.Substring(0, expectedVerbatimEndIndex), expectedVerbatimEndIndex, verbatimDataBytes);

                case '%': // Map (RESP3) - similar to array but key-value pairs
                    if (!int.TryParse(content, out int mapLength)) return null;

                    if (mapLength == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    List<object> mapElements = new List<object>();
                    int mapConsumed = crlfIndex + 2;
                    int mapConsumedBytes = byteOffset + mapConsumed;

                    // Map has mapLength * 2 elements (key-value pairs)
                    for (int i = 0; i < mapLength * 2; i++)
                    {
                        string remainingMapData = data.Substring(mapConsumed);
                        RespParseResult mapElementResult = TryParseRespMessageWithBytes(remainingMapData, rawByteBuffer, mapConsumedBytes);

                        if (mapElementResult == null) return null;

                        mapElements.Add(mapElementResult.Message);
                        mapConsumed += mapElementResult.BytesConsumed;
                        mapConsumedBytes += mapElementResult.BytesConsumed;
                    }

                    return new RespParseResult(mapElements.ToArray(), data.Substring(0, mapConsumed), mapConsumed);

                case '~': // Set (RESP3) - similar to array
                    if (!int.TryParse(content, out int setLength)) return null;

                    if (setLength == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    List<object> setElements = new List<object>();
                    int setConsumed = crlfIndex + 2;
                    int setConsumedBytes = byteOffset + setConsumed;

                    for (int i = 0; i < setLength; i++)
                    {
                        string remainingSetData = data.Substring(setConsumed);
                        RespParseResult setElementResult = TryParseRespMessageWithBytes(remainingSetData, rawByteBuffer, setConsumedBytes);

                        if (setElementResult == null) return null;

                        setElements.Add(setElementResult.Message);
                        setConsumed += setElementResult.BytesConsumed;
                        setConsumedBytes += setElementResult.BytesConsumed;
                    }

                    return new RespParseResult(setElements.ToArray(), data.Substring(0, setConsumed), setConsumed);

                case '|': // Attribute (RESP3) - similar to map but metadata
                    if (!int.TryParse(content, out int attributeLength)) return null;

                    if (attributeLength == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    List<object> attributeElements = new List<object>();
                    int attributeConsumed = crlfIndex + 2;
                    int attributeConsumedBytes = byteOffset + attributeConsumed;

                    // Attribute has attributeLength * 2 elements (key-value pairs)
                    for (int i = 0; i < attributeLength * 2; i++)
                    {
                        string remainingAttributeData = data.Substring(attributeConsumed);
                        RespParseResult attributeElementResult = TryParseRespMessageWithBytes(remainingAttributeData, rawByteBuffer, attributeConsumedBytes);

                        if (attributeElementResult == null) return null;

                        attributeElements.Add(attributeElementResult.Message);
                        attributeConsumed += attributeElementResult.BytesConsumed;
                        attributeConsumedBytes += attributeElementResult.BytesConsumed;
                    }

                    return new RespParseResult(attributeElements.ToArray(), data.Substring(0, attributeConsumed), attributeConsumed);

                case '>': // Push (RESP3) - similar to array
                    if (!int.TryParse(content, out int pushLength)) return null;

                    if (pushLength == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    List<object> pushElements = new List<object>();
                    int pushConsumed = crlfIndex + 2;
                    int pushConsumedBytes = byteOffset + pushConsumed;

                    for (int i = 0; i < pushLength; i++)
                    {
                        string remainingPushData = data.Substring(pushConsumed);
                        RespParseResult pushElementResult = TryParseRespMessageWithBytes(remainingPushData, rawByteBuffer, pushConsumedBytes);

                        if (pushElementResult == null) return null;

                        pushElements.Add(pushElementResult.Message);
                        pushConsumed += pushElementResult.BytesConsumed;
                        pushConsumedBytes += pushElementResult.BytesConsumed;
                    }

                    return new RespParseResult(pushElements.ToArray(), data.Substring(0, pushConsumed), pushConsumed);

                default:
                    return null;
            }
        }

        /// <summary>
        /// Attempts to parse one complete RESP2 message from the start of the supplied string.
        /// </summary>
        /// <param name="data">The buffered data, beginning at the message to parse.</param>
        /// <returns>The parse result, or null when the data is incomplete or not a recognized RESP message.</returns>
        internal static RespParseResult TryParseRespMessage(string data)
        {
            if (string.IsNullOrEmpty(data)) return null;

            char firstChar = data[0];
            int crlfIndex = data.IndexOf("\r\n");
            if (crlfIndex == -1) return null; // Not enough data

            string content = data.Substring(1, crlfIndex - 1);

            switch (firstChar)
            {
                case '+': // Simple String
                    return new RespParseResult(content, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case '-': // Error
                    return new RespParseResult(new { Type = "Error", Message = content }, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case ':': // Integer
                    long parsedInt;
                    object intValue = long.TryParse(content, out parsedInt) ? parsedInt : (object)content;
                    return new RespParseResult(intValue, data.Substring(0, crlfIndex + 2), crlfIndex + 2);

                case '$': // Bulk String
                    if (!int.TryParse(content, out int length)) return null;

                    if (length == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    int expectedEndIndex = crlfIndex + 2 + length + 2; // command + length + data + \r\n
                    if (data.Length < expectedEndIndex) return null; // Not enough data

                    string bulkData = data.Substring(crlfIndex + 2, length);
                    return new RespParseResult(bulkData, data.Substring(0, expectedEndIndex), expectedEndIndex);

                case '*': // Array
                    if (!int.TryParse(content, out int arrayLength)) return null;

                    if (arrayLength == -1)
                    {
                        return new RespParseResult(null, data.Substring(0, crlfIndex + 2), crlfIndex + 2);
                    }

                    List<object> elements = new List<object>();
                    int consumed = crlfIndex + 2;

                    for (int i = 0; i < arrayLength; i++)
                    {
                        string remainingData = data.Substring(consumed);
                        RespParseResult elementResult = TryParseRespMessage(remainingData);

                        if (elementResult == null) return null; // Not enough data

                        elements.Add(elementResult.Message);
                        consumed += elementResult.BytesConsumed;
                    }

                    return new RespParseResult(elements.ToArray(), data.Substring(0, consumed), consumed);

                default:
                    return null;
            }
        }

        #endregion


        #region Private-Methods

        #endregion

    }
}
