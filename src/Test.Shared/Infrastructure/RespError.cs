namespace Test.Shared.Infrastructure
{
    /// <summary>
    /// An error reply parsed by <see cref="RespReply"/>.
    /// </summary>
    public sealed class RespError
    {

        #region Public-Members

        /// <summary>
        /// Gets the error text without the leading <c>-</c>.
        /// </summary>
        public string Message { get; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="RespError"/> class.
        /// </summary>
        /// <param name="message">The error text.</param>
        public RespError(string message)
        {
            Message = message;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Returns the error text.
        /// </summary>
        /// <returns>The error text.</returns>
        public override string ToString()
        {
            return "-" + Message;
        }

        #endregion

    }
}
