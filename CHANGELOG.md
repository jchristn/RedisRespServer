# Changelog

Notes from current version:

v0.3.0
- PROXY protocol v2 on `RespListener`, off by default. Set `RespListener.ProxyProtocol` (`ProxyProtocolSettings`:
  `Enabled`, `TrustedProxies` as addresses or CIDR ranges, `HeaderTimeoutMs`). A connection from a trusted peer may
  start with a binary v2 header; a `PROXY` header's source address becomes the client's `RemoteEndPoint`, and the
  parsed header (destination address and TLVs) is on `ClientInfo.ProxyHeader` and
  `ClientConnectedEventArgs.ProxyHeader`. Untrusted peers are never inspected; a trusted peer without a header is a
  direct client; a `LOCAL` header keeps the socket address; a malformed or incomplete header closes the connection
  and raises `ErrorOccurred` with a `ProxyProtocolException`. See the README's PROXY Protocol v2 section.
- New public types: `ProxyProtocolSettings`, `ProxyProtocolReader`, `ProxyProtocolHeader`, `ProxyProtocolTlv`,
  `ProxyProtocolCommandEnum`, `ProxyProtocolReadResult`, `ProxyProtocolException`.
- `ClientConnected` is now raised from the connection's own task after the optional header is read, not from the
  accept loop. Handlers still run before the client's first message is dispatched.
- New test suite `ProxyProtocol` (16 cases): parsing, trusted-peer matching, and listener behavior.

v0.2.2
- NuGet packaging fixes.

v0.2.1
- Dependency updates:
  - RedisRespServer: System.Text.Encoding.CodePages 10.0.11 -> 10.0.12.
  - Redish.Server: SerializationHelper 2.0.3 -> 2.1.0, SyslogLogging 2.2.1 -> 2.3.1.
  - Tests: Touchstone.Core, Touchstone.Cli, Touchstone.XunitAdapter, and Touchstone.NunitAdapter 0.1.12 -> 0.2.0;
    Microsoft.NET.Test.Sdk 18.9.0 -> 18.10.1; NUnit 4.5.1 -> 5.0.0; NUnit3TestAdapter 6.2.0 -> 6.3.0;
    StackExchange.Redis 3.1.13 -> 3.3.1; Microsoft.Extensions.Logging.Console 10.0.11 -> 10.0.12.
- Test client fix: `RespRawClient` no longer cancels a socket read when a read times out. The read stays
  pending and its bytes go to the next call. Before, a cancelled read that raced with arriving data could drop
  that data, so the pipelined-replies test failed intermittently when the server stalled under load.

v0.2.0
- Observability for every component. See TELEMETRY.md for the full catalog.
  - RedisRespServer library: a Meter and ActivitySource named `RedisRespServer` (public names in `RespTelemetry`).
    Covers listener and connection lifecycle with close reasons, bytes and messages by RESP type and protocol,
    message size, dispatch latency and outcome, and parse, accept, and client-loop errors. It also opens one
    `resp.dispatch` server span per message. Emission uses the BCL only (adds a `System.Diagnostics.DiagnosticSource`
    reference for histogram bucket advice) and is a no-op until a host subscribes.
  - Redish.Server: metrics and spans for each command with `execute` and `respond` stages, error replies and
    exceptions, keyspace hits and misses, AUTH outcomes, and undelivered replies. Gauges for keys, clients by
    protocol, build info, configuration, and uptime. The TTL expiration sweep is instrumented as a background job,
    with per-stage metrics (queued, snapshot, evict), active and passive expiry, last success, overlap, and traces
    for sweeps that do work or fail. Sweep failures were previously unobserved.
  - Redish.Server hosts telemetry with Radiant 0.1.2: OTLP export, an in-process Prometheus endpoint (port 9464),
    .NET runtime metrics, and server log lines forwarded to Loki with trace correlation. Configure it in the new
    `Telemetry` section of `redish.json`. Startup failures are logged, never fatal. The server now disposes
    cleanly on shutdown.
  - Dashboard backend: OpenTelemetry HTTP server spans and `http.server.request.duration` by route template,
    Redis client spans and integration metrics, a connection-pool gauge, and Node.js runtime metrics. The Overview
    page gains an External Services card linking Grafana, Prometheus, Tempo, and Loki.
  - `docker/compose.yaml` brings up Redish, the dashboard, Prometheus, Tempo, Loki, and Grafana, with healthchecks
    and six provisioned dashboards in a Redish folder (`assets/grafana/`). `docker/update.sh` and `update.bat`
    refresh the stack.
- Telemetry test suites for the library, the server, and the dashboard backend.
- Redish.Server no longer sleeps 1 ms after every reply. The delay ran after the reply was flushed, so it
  never throttled anything; it only held each handler open and inflated the `respond` stage. Writes to one
  client are now serialized with a per-client lock, so pipelined replies cannot interleave or reorder when
  a write has to wait. The sample servers drop the same delay.

v0.1.0
- Initial alpha release

Notes from previous releases:

Notes from previous releases will be pasted here.
