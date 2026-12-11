namespace RedisResp
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// Provides data for events raised when RESP data is received.
    /// </summary>
    /// <remarks>
    /// This event argument class contains all the information about a received RESP protocol message,
    /// including the parsed data type, the actual value, raw protocol data, and timestamp.
    /// It is used by all RESP data type events in the RespListener.
    /// </remarks>
    public class RespDataReceivedEventArgs : EventArgs
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the type of RESP data that was received.
        /// </summary>
        /// <value>The RESP data type enumeration value.</value>
        public RespDataType DataType { get; set; }

        /// <summary>
        /// Gets or sets the parsed value of the received data.
        /// </summary>
        /// <value>
        /// The parsed data value. Type varies based on DataType:
        /// - SimpleString/Error/BulkString/VerbatimString/BigNumber: string (bytes decoded as Latin-1, one character per byte)
        /// - Integer: long
        /// - Double: double
        /// - Boolean: bool
        /// - Array/Map/Set/Attribute/Push: object[] of element values (a map's keys and values alternate)
        /// - Null: null
        /// For requests, null unless <see cref="RespListenerSettings.DecodeValues"/> is true (it is false by default); read
        /// <see cref="Arguments"/>.
        /// </value>
        public object Value { get; set; }

        /// <summary>
        /// Gets or sets the raw RESP protocol data as received, as a Latin-1 string.
        /// </summary>
        /// <value>The unparsed raw data string including RESP protocol markers. Computed from <see cref="MessageBytes"/>
        /// on first read when not set; null when <see cref="MessageBytes"/> is not retained.</value>
        public string RawData
        {
            get
            {
                if (_RawData == null && MessageBytes != null) _RawData = Encoding.Latin1.GetString(MessageBytes);
                return _RawData;
            }
            set
            {
                _RawData = value;
            }
        }

        /// <summary>
        /// Gets or sets the timestamp when the data was received.
        /// </summary>
        /// <value>The UTC timestamp of when the data was processed.</value>
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Gets or sets the unique identifier of the client that sent the data.
        /// </summary>
        /// <value>The GUID of the client that sent the RESP data.</value>
        public Guid ClientGUID { get; set; }

        /// <summary>
        /// Gets or sets the raw binary data for bulk strings.
        /// </summary>
        /// <value>The original binary data before string conversion, used to preserve binary content.</value>
        /// <remarks>Populated for top-level BulkString, BlobError, and VerbatimString values. For requests use <see cref="Arguments"/>.</remarks>
        public byte[] RawBytes { get; set; }

        /// <summary>
        /// Gets or sets the complete unmolested message bytes as received from the network.
        /// </summary>
        /// <value>The original binary message data including all RESP protocol markers and terminators, or null when
        /// <see cref="RespListenerSettings.RetainMessageBytes"/> is false.</value>
        /// <remarks>For an inline command, the line including its line ending.</remarks>
        public byte[] MessageBytes { get; set; }

        /// <summary>
        /// Gets or sets the RESP protocol version used to parse this message.
        /// </summary>
        /// <value>The RESP protocol version (RESP2 or RESP3) that was used to parse this message.</value>
        /// <remarks>
        /// This indicates which protocol parsing logic was used for this message.
        /// RESP2 supports basic data types, while RESP3 includes enhanced data types.
        /// </remarks>
        public RespVersionEnum ProtocolVersion { get; set; } = RespVersionEnum.RESP2;

        /// <summary>
        /// Gets or sets the request's arguments as exact bytes, the command first.
        /// </summary>
        /// <value>
        /// Set for every request: an inline command, or an array whose elements are all non-null bulk strings (in
        /// <see cref="RespFramingEnum.Redis"/> framing every array is one). Otherwise null. A host may keep the arrays:
        /// they are not copies of anything the listener reuses. Bulk strings of
        /// <see cref="RespListenerSettings.OwnedBulkThreshold"/> bytes or more are the arrays they were received into.
        /// </value>
        public IReadOnlyList<byte[]> Arguments { get; set; } = null;

        /// <summary>
        /// Gets or sets whether the request was an inline command (a plain-text line, as <c>telnet</c> sends).
        /// </summary>
        public bool IsInline { get; set; } = false;

        /// <summary>
        /// Gets or sets the message's wire size in bytes. Always set, even when <see cref="MessageBytes"/> is not retained.
        /// </summary>
        public long MessageSize { get; set; } = 0;

        #endregion


        #region Private-Members

        private string _RawData = null;

        #endregion

    }
}
