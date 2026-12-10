namespace RedisResp
{
    using System;

    /// <summary>
    /// Stable public names for the telemetry emitted by the RedisRespServer library.
    /// </summary>
    /// <remarks>
    /// The library emits metrics through a <see cref="System.Diagnostics.Metrics.Meter"/> and traces through an
    /// <see cref="System.Diagnostics.ActivitySource"/>, both named <see cref="MeterName"/> /
    /// <see cref="ActivitySourceName"/>. It takes no dependency on any exporter or SDK; emission is effectively
    /// free until a host subscribes (for example with Radiant: <c>settings.Sources.AddMeter(RespTelemetry.MeterName)</c>
    /// and <c>settings.Sources.AddActivitySource(RespTelemetry.ActivitySourceName)</c>).
    /// These names are a public contract consumed by dashboards and alerts; they do not change between releases.
    /// All label values are drawn from small, fixed sets. Identifiers and payloads are never placed on metrics.
    /// This class is thread safe (it holds only constants).
    /// </remarks>
    public static class RespTelemetry
    {

        #region Public-Members

        /// <summary>
        /// Name of the meter used by the library: <c>RedisRespServer</c>.
        /// </summary>
        public const string MeterName = "RedisRespServer";

        /// <summary>
        /// Name of the activity source used by the library: <c>RedisRespServer</c>.
        /// </summary>
        public const string ActivitySourceName = "RedisRespServer";

        /// <summary>
        /// Up/down counter of listeners currently accepting connections. Unit <c>{listener}</c>.
        /// </summary>
        public const string ListenersActive = "redisresp.listeners.active";

        /// <summary>
        /// Up/down counter of client connections currently open. Unit <c>{connection}</c>.
        /// </summary>
        public const string ConnectionsActive = "redisresp.connections.active";

        /// <summary>
        /// Counter of client connections accepted. Unit <c>{connection}</c>.
        /// </summary>
        public const string ConnectionsAccepted = "redisresp.connections.accepted";

        /// <summary>
        /// Counter of client connections closed, labeled by <see cref="AttributeCloseReason"/>. Unit <c>{connection}</c>.
        /// </summary>
        public const string ConnectionsClosed = "redisresp.connections.closed";

        /// <summary>
        /// Histogram of client connection lifetimes, labeled by <see cref="AttributeCloseReason"/>. Unit <c>s</c>.
        /// </summary>
        public const string ConnectionDuration = "redisresp.connection.duration";

        /// <summary>
        /// Counter of failures accepting a client connection, labeled by <see cref="AttributeErrorType"/>. Unit <c>{error}</c>.
        /// </summary>
        public const string AcceptErrors = "redisresp.accept.errors";

        /// <summary>
        /// Counter of bytes read from client sockets. Unit <c>By</c>.
        /// </summary>
        public const string BytesReceived = "redisresp.network.received";

        /// <summary>
        /// Counter of complete RESP messages parsed, labeled by <see cref="AttributeRespType"/> and
        /// <see cref="AttributeRespProtocol"/>. Unit <c>{message}</c>.
        /// </summary>
        public const string MessagesReceived = "redisresp.messages.received";

        /// <summary>
        /// Histogram of complete RESP message sizes, labeled by <see cref="AttributeRespType"/>. Unit <c>By</c>.
        /// </summary>
        public const string MessageSize = "redisresp.message.size";

        /// <summary>
        /// Histogram of time spent dispatching one message to subscribers (event handlers run synchronously
        /// inside this window), labeled by <see cref="AttributeRespType"/> and <see cref="AttributeOutcome"/>. Unit <c>s</c>.
        /// </summary>
        public const string DispatchDuration = "redisresp.dispatch.duration";

        /// <summary>
        /// Counter of input the parser could not interpret (for example an unknown type prefix), labeled by
        /// <see cref="AttributeErrorType"/>. Unit <c>{error}</c>.
        /// </summary>
        public const string ParseErrors = "redisresp.parse.errors";

        /// <summary>
        /// Counter of unexpected errors on a client connection loop, labeled by <see cref="AttributeErrorType"/>. Unit <c>{error}</c>.
        /// </summary>
        public const string ClientErrors = "redisresp.client.errors";

        /// <summary>
        /// Prefix of the server span opened for every dispatched RESP message. The full span name is
        /// <c>resp.dispatch {RespDataType}</c>, for example <c>resp.dispatch Array</c>.
        /// </summary>
        public const string SpanDispatch = "resp.dispatch";

        /// <summary>
        /// RESP data type of a message (a <see cref="RespDataType"/> name, or <c>Unknown</c>).
        /// </summary>
        public const string AttributeRespType = "resp.type";

        /// <summary>
        /// RESP protocol generation of a message: <c>RESP2</c>, <c>RESP3</c>, or <c>Unknown</c>.
        /// </summary>
        public const string AttributeRespProtocol = "resp.protocol";

        /// <summary>
        /// Outcome of an operation: <c>ok</c>, <c>error</c>, or <c>unhandled</c> (the message was parsed but matched no dispatch path).
        /// </summary>
        public const string AttributeOutcome = "outcome";

        /// <summary>
        /// Why a connection closed: <c>client_closed</c>, <c>client_reset</c>, <c>server_disconnect</c>,
        /// <c>server_shutdown</c>, or <c>error</c>.
        /// </summary>
        public const string AttributeCloseReason = "close.reason";

        /// <summary>
        /// OpenTelemetry <c>error.type</c>: an exception type name or a short fixed code such as <c>unknown_prefix</c>.
        /// </summary>
        public const string AttributeErrorType = "error.type";

        /// <summary>
        /// Span-only attribute: the library-assigned client GUID. Never used as a metric label.
        /// </summary>
        public const string AttributeClientId = "resp.client.id";

        /// <summary>
        /// Span-only attribute: the size of the message in bytes.
        /// </summary>
        public const string AttributeMessageSize = "resp.message.size";

        /// <summary>
        /// Span-only attribute: the remote client address (OpenTelemetry <c>client.address</c>).
        /// </summary>
        public const string AttributeClientAddress = "client.address";

        /// <summary>
        /// Span-only attribute: the remote client port (OpenTelemetry <c>client.port</c>).
        /// </summary>
        public const string AttributeClientPort = "client.port";

        /// <summary>
        /// Outcome value for a successful operation.
        /// </summary>
        public const string OutcomeOk = "ok";

        /// <summary>
        /// Outcome value for a failed operation.
        /// </summary>
        public const string OutcomeError = "error";

        /// <summary>
        /// Outcome value for a message that was parsed but matched no dispatch path.
        /// </summary>
        public const string OutcomeUnhandled = "unhandled";

        /// <summary>
        /// Close reason: the client closed the connection cleanly.
        /// </summary>
        public const string CloseClientClosed = "client_closed";

        /// <summary>
        /// Close reason: the connection was reset or aborted by the peer.
        /// </summary>
        public const string CloseClientReset = "client_reset";

        /// <summary>
        /// Close reason: the server disconnected the client explicitly.
        /// </summary>
        public const string CloseServerDisconnect = "server_disconnect";

        /// <summary>
        /// Close reason: the listener was stopped.
        /// </summary>
        public const string CloseServerShutdown = "server_shutdown";

        /// <summary>
        /// Close reason: an unexpected error ended the connection loop.
        /// </summary>
        public const string CloseError = "error";

        /// <summary>
        /// Close reason: the client sent a malformed request and was answered with a protocol error.
        /// </summary>
        public const string CloseProtocolError = "protocol_error";

        /// <summary>
        /// Close reason: the client sent <c>POST</c> or <c>Host:</c> (cross-protocol scripting guard).
        /// </summary>
        public const string CloseSecurityWarning = "security_warning";

        /// <summary>
        /// Parse error type: the message began with a byte that is not a RESP2 or RESP3 type prefix.
        /// </summary>
        /// <remarks>No longer emitted since 0.4.0: such a message is an inline command.</remarks>
        public const string ErrorUnknownPrefix = "unknown_prefix";

        /// <summary>
        /// Parse error type: an inline command has unbalanced quotes.
        /// </summary>
        public const string ErrorUnbalancedQuotes = "unbalanced_quotes";

        /// <summary>
        /// Parse error type: more than 64 KiB without the end of an inline line.
        /// </summary>
        public const string ErrorInlineTooBig = "inline_too_big";

        /// <summary>
        /// Parse error type: an array count is invalid or too large.
        /// </summary>
        public const string ErrorInvalidMultibulkLength = "invalid_multibulk_length";

        /// <summary>
        /// Parse error type: an unauthenticated client sent an array of more than 10 elements.
        /// </summary>
        public const string ErrorUnauthenticatedMultibulkLength = "unauthenticated_multibulk_length";

        /// <summary>
        /// Parse error type: an array element does not start with <c>$</c>.
        /// </summary>
        public const string ErrorExpectedBulk = "expected_bulk";

        /// <summary>
        /// Parse error type: a bulk length is invalid, negative, or above the maximum.
        /// </summary>
        public const string ErrorInvalidBulkLength = "invalid_bulk_length";

        /// <summary>
        /// Parse error type: an unauthenticated client sent a bulk string longer than 16384 bytes.
        /// </summary>
        public const string ErrorUnauthenticatedBulkLength = "unauthenticated_bulk_length";

        /// <summary>
        /// Parse error type: more than 64 KiB without the end of an array count line.
        /// </summary>
        public const string ErrorMultibulkCountTooBig = "mbulk_count_too_big";

        /// <summary>
        /// Parse error type: more than 64 KiB without the end of a bulk length line.
        /// </summary>
        public const string ErrorBulkCountTooBig = "bulk_count_too_big";

        /// <summary>
        /// Counter: inline requests parsed (also counted in <see cref="MessagesReceived"/> as <c>Array</c>).
        /// </summary>
        public const string InlineRequests = "redisresp.requests.inline";

        /// <summary>
        /// Counter: failed TLS handshakes, by <see cref="AttributeErrorType"/> (<see cref="ErrorTimeout"/> or <see cref="ErrorFailed"/>).
        /// </summary>
        public const string TlsHandshakeErrors = "redisresp.tls.handshake.errors";

        /// <summary>
        /// Span attribute on <see cref="SpanDispatch"/>: true for an inline request (absent otherwise).
        /// </summary>
        public const string AttributeInline = "resp.inline";

        /// <summary>
        /// Attribute on <see cref="ConnectionsAccepted"/>: <c>true</c> for a TLS connection, <c>false</c> otherwise.
        /// </summary>
        public const string AttributeTls = "tls";

        /// <summary>
        /// TLS handshake error type: the client did not complete the handshake in time.
        /// </summary>
        public const string ErrorTimeout = "timeout";

        /// <summary>
        /// TLS handshake error type: the handshake failed.
        /// </summary>
        public const string ErrorFailed = "failed";

        /// <summary>
        /// Label value used when a RESP type or protocol could not be determined.
        /// </summary>
        public const string Unknown = "Unknown";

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
