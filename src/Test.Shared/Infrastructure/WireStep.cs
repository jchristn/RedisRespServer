namespace Test.Shared.Infrastructure
{
    using System;

    /// <summary>
    /// One raw protocol step: writes sent on a fresh connection, the exact reply expected, and whether the server must
    /// close the connection. Writes are Latin-1 strings, so every byte value can be written.
    /// </summary>
    public sealed class WireStep
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the writes, sent 40 ms apart.
        /// </summary>
        public string[] Writes { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the exact reply bytes.
        /// </summary>
        public string Expected { get; set; } = String.Empty;

        /// <summary>
        /// Gets or sets whether the server must close the connection.
        /// </summary>
        public bool ExpectClose { get; set; } = false;

        /// <summary>
        /// Gets or sets whether, when the connection stays open, a PING must still be answered with PONG.
        /// </summary>
        public bool Probe { get; set; } = true;

        #endregion


        #region Public-Methods

        /// <summary>
        /// A step that stays open and still answers PING.
        /// </summary>
        public static WireStep Open(string payload, string expected)
        {
            return new WireStep { Writes = new string[] { payload }, Expected = expected };
        }

        /// <summary>
        /// A step after which the server closes the connection.
        /// </summary>
        public static WireStep Closed(string payload, string expected)
        {
            return new WireStep { Writes = new string[] { payload }, Expected = expected, ExpectClose = true, Probe = false };
        }

        /// <summary>
        /// A step of several writes that stays open.
        /// </summary>
        public static WireStep Split(string[] writes, string expected)
        {
            return new WireStep { Writes = writes, Expected = expected };
        }

        /// <summary>
        /// A step that stays open but answers nothing more, so no PING probe follows.
        /// </summary>
        public static WireStep Pending(string payload)
        {
            return new WireStep { Writes = new string[] { payload }, Expected = String.Empty, Probe = false };
        }

        /// <summary>
        /// A step that stays open with the reply shown and no PING probe.
        /// </summary>
        public static WireStep OpenNoProbe(string payload, string expected)
        {
            return new WireStep { Writes = new string[] { payload }, Expected = expected, Probe = false };
        }

        #endregion

    }
}
