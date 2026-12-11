namespace RedisResp
{
    using System;

    /// <summary>
    /// A bulk value a <see cref="RespReplyBuffer"/> writes from the caller's memory instead of copying it: the value
    /// goes out at <see cref="Position"/> in the buffered bytes.
    /// </summary>
    internal readonly struct RespReplyReference
    {

        #region Public-Members

        /// <summary>
        /// Gets the offset in the buffered bytes before which the value is written.
        /// </summary>
        public int Position { get; }

        /// <summary>
        /// Gets the value.
        /// </summary>
        public ReadOnlyMemory<byte> Value { get; }

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="RespReplyReference"/> struct.
        /// </summary>
        /// <param name="position">The offset in the buffered bytes before which the value is written.</param>
        /// <param name="value">The value.</param>
        public RespReplyReference(int position, ReadOnlyMemory<byte> value)
        {
            Position = position;
            Value = value;
        }

        #endregion

    }
}
