namespace Sample.RedisClient
{
    /// <summary>
    /// A field and value pair supplied to a multi-field write command.
    /// </summary>
    public class FieldValueEntry
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the field.
        /// </summary>
        public string Field { get; set; }

        /// <summary>
        /// Gets or sets the value.
        /// </summary>
        public string Value { get; set; }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="FieldValueEntry"/> class.
        /// </summary>
        /// <param name="field">The field.</param>
        /// <param name="value">The value.</param>
        public FieldValueEntry(string field, string value)
        {
            Field = field;
            Value = value;
        }

        #endregion


        #region Public-Methods

        #endregion


        #region Private-Methods

        #endregion

    }
}
