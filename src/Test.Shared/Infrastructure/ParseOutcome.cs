namespace Test.Shared.Infrastructure
{
    using System.Collections.Generic;
    using RedisResp;

    /// <summary>
    /// What a request reader made of a byte stream: the requests it completed, their wire bytes, and how it ended.
    /// </summary>
    public sealed class ParseOutcome
    {

        #region Public-Members

        /// <summary>
        /// Gets the arguments of every completed request, in order; empty for a request Redis ignores.
        /// </summary>
        public List<List<byte[]>> Requests { get; } = new List<List<byte[]>>();

        /// <summary>
        /// Gets the consumed bytes of every completed request, in order (non-copying reader only).
        /// </summary>
        public List<byte[]> Wires { get; } = new List<byte[]>();

        /// <summary>
        /// Gets or sets whether the stream ended in a protocol error.
        /// </summary>
        public bool Errored { get; set; } = false;

        /// <summary>
        /// Gets or sets the protocol error.
        /// </summary>
        public RespProtocolErrorEnum Error { get; set; } = RespProtocolErrorEnum.None;

        /// <summary>
        /// Gets or sets Redis's error text of the protocol error.
        /// </summary>
        public string ErrorMessage { get; set; } = null;

        /// <summary>
        /// Gets or sets whether bytes of an incomplete request were left at the end of the stream.
        /// </summary>
        public bool Leftover { get; set; } = false;

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        #endregion


        #region Private-Methods

        #endregion

    }
}
