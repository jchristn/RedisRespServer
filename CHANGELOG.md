# Changelog

Notes from current version:

RedisRespServer 0.6.1 (documentation only; no API or behavior change)

- `REDIS_PERFORMANCE_COMPARISON.md` moved to `docs/`, with Round 2: Redish v0.6.0 against v0.5.0 and Redis 8.12.1. In
  RAM mode Redish v0.6.0 runs at 1.17x to 2.24x of Redis's throughput on all 12 workloads; storing values as bytes took
  the 64 KiB `SET` from 0.83x to 2.24x (p99.9 12.0 to 6.2 ms, CPU per operation down 45%). SQLite mode completes every
  workload at 0.06x to 0.45x of a non-persistent Redis, bound by its per-batch commit.
- README links the comparison. The package carries the updated README.

Dashboard (`jchristn77/redish-ui:v0.6.0`, rebuilt)
- Keys: switching from one key to another no longer fails with React error #31. The detail panel kept the previous
  key's value for one render and showed it with the new key's viewer (for example a sorted set's `{member, score}`
  list in the string viewer). The panel now starts fresh for each key and type, and the string viewer shows any
  non-string value as JSON.
- The sidebar shows the dashboard's version beneath "Command reference", read from `package.json` at build time.

---

RedisRespServer 0.6.0 and Redish.Server v0.6.0 (images `jchristn77/redish:v0.6.0` and `jchristn77/redish-ui:v0.6.0`)

Library: bytes first. Breaking changes, with migration below.
- `RespRequest.TakeArgument(int)` and `OwnedRespRequest.TakeArgument(int)` replace `TryTakeOwned`. One call keeps an
  argument at the lowest cost: an argument received into its own array is handed over without a copy, any other is
  copied once into an array of its exact length. Each argument can be taken once; a second take throws
  `InvalidOperationException`.
- New `RespListenerSettings.OwnedBulkThreshold` (default 16384, minimum 1024): the size from which a bulk string is
  received into its own array. It was a fixed 16 KiB.
- `RespListenerSettings.DecodeValues` defaults to `false`. Requests no longer carry Latin-1 strings in
  `RespDataReceivedEventArgs.Value` (two bytes per byte, one string per argument) unless a host opts in; read
  `Arguments`, or `RequestReceived` for no copies. Values that are not requests are still decoded.
- `RespReplyBuffer.AppendBulk(byte[])` and `AppendBulk(ReadOnlyMemory<byte>)`: a value of `DirectWriteThreshold`
  (64 KiB) or more is held by reference and written from the caller's memory at flush, in order with the other
  replies, so a stored value goes out with no copy. New `HasReferences` and `WrittenSequence`; `CopyTo` and
  `TryCopyTo` include referenced values; `WrittenSpan` and `WrittenMemory` throw while a value is held by reference.
  `WriteBulkAsync`, which wrote around the buffer, is removed.
- `RespInterface`'s 18 functional handlers (`ArrayHandler`, `DataHandler`, `SimpleStringHandler`, ...) are
  `Action<RespDataReceivedEventArgs>`. They were `Func<RespDataReceivedEventArgs, string>` with the result ignored.

Migrating from 0.5.0
- `request.TryTakeOwned(i, out byte[] v) ? v : request.ToArray(i)` becomes `request.TakeArgument(i)`.
- `buffer.WriteBulkAsync(stream, value)` becomes `buffer.AppendBulk(value)`, then the usual `Flush`/`FlushAsync`. The
  value must not change until the flush.
- Code that reads a request's `e.Value` either reads `e.Arguments`, or sets `DecodeValues = true`.
- `handler = e => { ...; return null; }` becomes `handler = e => { ... }`.
- `AppendBulk(array)` with an array of 64 KiB or more that changes before the flush: append `array.AsSpan()` (always
  copied) instead.

Redish.Server
- Values are bytes end to end. Strings, hash values, list elements, set and sorted-set members, stream values, and
  JSON documents are stored as `byte[]` and are binary safe (every byte 0x00 to 0xFF, in RAM and SQLite). Keys, hash
  and stream field names, and stream ids stay strings, decoded as Latin-1 (one character per byte, so they
  round-trip exactly); they are small and serve as dictionary keys, glob and ACL patterns, and the SQLite key column.
- Large values are not copied. `SET` stores the array the library received a 16 KiB-or-larger value into
  (`TakeArgument`), and `GET` hands the stored array to the reply buffer, which writes a 64 KiB-or-larger value from it
  directly. 1,000 SETs of 64 KiB allocate 1.02 x the value bytes in the whole process (Release). Stored arrays are never
  changed in place, so a pending reply always sends the value as it was.
- Handlers write replies into the `RespReplyBuffer` (RESP2 or RESP3 per client) instead of building strings; telemetry
  reads the outcome from the reply's first bytes. Replies are byte-identical to v0.5.0 across 215 compared commands.
- New `APPEND` and `SETRANGE` (81 commands).
- Numbers are parsed from the bytes with Redis's rules and error texts: no `+`, spaces, or leading zeros in integers;
  `INCR`/`DECR` overflow is `ERR increment or decrement would overflow`; `INCRBYFLOAT` rejects a NaN or infinite
  result; `ZADD` rejects the whole command on an invalid score (it skipped the bad pair before); `ZINCRBY` rejects a
  NaN result. Sorted-set members with equal scores sort by their bytes.
- Embedder API: `byte[]? Get(string)`, `void Set(string, byte[])` (the array is stored and returned without a copy),
  and `string? GetString(string)` / `void Set(string, string)` using UTF-8.
- SQLite: the value format is unchanged (version 1). v0.5.0 wrote values whose characters were all bytes as those
  bytes (Latin-1), which is exactly what v0.6.0 writes, so existing files are read byte for byte and v0.5.0 can read
  files v0.6.0 wrote. Values v0.5.0 stored as UTF-16 (only possible through the embedder `Set(string, string)` with
  characters above U+00FF) are read as their UTF-8 bytes. Tested with v0.5.0 blobs and rows.
- Redish references the `RedisRespServer` 0.6.0 package instead of the project.

---

RedisRespServer 0.5.0 and Redish.Server v0.5.0 (images `jchristn77/redish:v0.5.0` and `jchristn77/redish-ui:v0.5.0`)

Library
- Reply writer. `RespReplyBuffer` implements `IBufferWriter<byte>`; `BeginBulk()` returns a `RespBulkScope` that
  serializers such as `Utf8JsonWriter` write a bulk into, with the length written on dispose. `WrittenSpan`,
  `WrittenMemory`, `CopyTo`, `TryCopyTo`, and a synchronous `Flush(Stream)`. `ReadOnlySpan<byte>` overloads of
  `AppendSimpleString` and `AppendError` (CR and LF rejected). RESP3 writers: map, set, push, attribute, double,
  boolean, null, null array, big number, verbatim string. They follow the new `Protocol` property and write Redis's
  RESP2 equivalents in RESP2. Doubles are formatted exactly as Redis formats them. No allocation per reply after
  warm-up. Source note: `AppendSimpleString(null)` and `AppendError(null)` with a literal `null` are now ambiguous;
  write `(string)null`.
- `RespReplyReader`: reads RESP2 and RESP3 replies (streamed forms included) incrementally from a span or a
  `ReadOnlySequence<byte>`, with `consumed` covering one whole reply. A zero-allocation token walk
  (`RespReplyToken`) or a tree (`RespReplyValue`); depth, element, bulk, and line limits with distinct errors
  (`RespReplyErrorEnum`); push replies flagged; never throws on malformed input.
- `RespRequest.Detach()` and `TryDetach(maxBytes, out OwnedRespRequest)`: keep a whole request after its batch.
  Small arguments and the wire bytes are copied once into one pooled buffer; arguments of 16 KiB or more are moved in.
  `OwnedRespRequest` has the view's read API; `Dispose` returns the buffer, and use after dispose throws.
- `RespRequestReader.TryParse` over `ReadOnlySpan<byte>` or `ReadOnlySequence<byte>`: a resumable, allocation-free
  parser for proxies and inspectors, with the listener's framing, limits, and errors. `buffer[..consumed]` is the
  request's original bytes and each `Range` locates an argument. New `RespParseStatusEnum.NeedMoreRanges`,
  `BytesNeeded`, `TryGetUnescaped`, and `HasUnescapedArguments`. `TryRead` is unchanged.
- Lock-free client registry: `RetrieveClientByGuid` takes no lock, new `TryRetrieveClient`, `ConnectedClientsCount`
  is a counter, `RetrieveClients` returns a weakly consistent snapshot. Racing disconnects still raise
  `ClientDisconnected` once.
- `ClientConnectedEventArgs` adds `Client`, `LocalEndPoint` (the socket's own address), `IsTls`, `TlsProtocol`, and
  `ClientCertificate`; `ClientDisconnectedEventArgs` adds `LocalEndPoint`.
- `RespInterface` subscribes to the listener's `ArrayReceived` and `DataReceived` only while one of its array or data
  events or handlers is set. Before, every `RespInterface` host paid for a copy of every argument and an event-args
  object per request even when it read only `RequestReceived`.

Redish.Server
- Fixed: in `Sqlite` mode, two connections sending `SET` at the same time deadlocked the server (the `SET` command
  committed while holding its key lock, the reverse of the store's lock order). Present in v0.2.0 and v0.2.1.
- Fixed: the `Logging` settings were never applied, so every command logged a Debug line to the console and a syslog
  datagram. They are applied now, and the shipped default `MinimumSeverity` is 1 (Info). The per-command
  "executed" debug lines, which also wrote keys and values to the log, are removed; telemetry spans cover commands.
- Server GC. Requests are read from the zero-copy request view, replies are encoded straight into the pooled reply
  buffer, RAM storage has no global lock, and command lookup and key locks allocate less.
- `CLIENT LIST` and `CLIENT INFO` report `laddr`; `CLIENT KILL` accepts `LADDR`. Client addresses come from the
  connect event instead of listener lookups.
- See `docs/REDIS_PERFORMANCE_COMPARISON.md` for measurements against Redis 8.12.1.

Dashboard
- Version 0.5.0, no functional change.

---

Redish.Server v0.2.1 (images `jchristn77/redish:v0.2.1` and `jchristn77/redish-ui:v0.2.1`; the RedisRespServer
package is unchanged at 0.4.0)

Server
- `CLIENT KILL`: the old `ip:port` form and the filter form (`ID`, `ADDR`, `USER`, `MAXAGE`, `SKIPME`, default
  `SKIPME yes`), returning `+OK` or the number of clients closed, as in Redis. A client that kills itself is closed
  after its replies are written. Needs `@admin` (it is `@dangerous`), like Redis.
- `INFO` with no section (or `default`, `all`, `everything`) returns every section: server, clients, memory,
  persistence, stats, replication, cpu, keyspace. Before, it returned an abbreviated subset without clients, stats or
  keyspace. `INFO` accepts several sections and ignores unknown ones, as Redis does.
- New `# Clients` section (`connected_clients`) and a real `total_commands_processed` count.
- New `# Persistence` section: `redish_storage_mode` (`ram` or `sqlite`); in SQLite mode also the database path, file
  and write-ahead-log sizes, stored rows, pending writes, synchronous mode, and value-cache usage, entries, hits,
  misses, evictions, shards and hit ratio.
- `INFO server` reports `redish_version`.

Dashboard
- Internationalized: English, Spanish, Portuguese, French, Italian, German, Chinese, Arabic (right-to-left), Russian,
  Malay, Hindi and Japanese, plus expansion and RTL pseudo-locales. Language menu on the login page and in the top
  bar; the choice persists. Locale-aware numbers, bytes, durations and dates. See `dashboard/I18N.md`.
- Every control has a tooltip (hover or keyboard focus).
- Darker palette, dark theme by default; compact navigation; icon buttons for refresh, theme, GitHub, Discord,
  language and logout.
- Overview: Version and Storage KPI cards, and a Storage section with the SQLite and cache statistics (or a warning
  that data is in memory only).
- Clients is a sortable, filterable, paged table with column selection and a Disconnect action (`CLIENT KILL ID`,
  with confirmation). The dashboard's own connection is marked and cannot be disconnected.
- Keys: the pattern box explains glob syntax (`*`, `?`, `[abc]`, `[a-z]`, `\`). Deletes and flushes use
  confirmation dialogs instead of browser prompts.
- Backend errors carry stable codes (`code`, `params`) so the UI can localize them.
- CI: `.github/workflows/dashboard.yml` runs the backend tests, the i18n tests, the i18n gate and the build on every
  push and pull request.

Redish.Server v0.2.0 (images `jchristn77/redish:v0.2.0` and `jchristn77/redish-ui:v0.2.0`; the RedisRespServer
package is unchanged at 0.4.0)

Authentication
- Users and permissions in `redish.json` (`Authentication.Users`), with Redis ACL semantics: passwords (plain text or
  SHA-256 hashes), `NoPass`, disabled users, command rules by category, command, and subcommand, and key patterns.
  The default settings keep Redis's default: one `default` user with no password.
- `AUTH` (both forms), `HELLO <proto> AUTH <user> <password> SETNAME <name>`, `RESET`, and `QUIT`. `NOAUTH`,
  `WRONGPASS`, `NOPERM` (command, subcommand, and key), and the order of checks match Redis 8.12.1 byte for byte,
  and Redis's limits for unauthenticated connections apply until a connection authenticates.
- `ACL WHOAMI`, `USERS`, `LIST`, and `CAT` report the configured users; `SETUSER`, `DELUSER`, `SAVE`, and `LOAD`
  are refused. `CLIENT LIST` and `CLIENT INFO` show `user=`.
- A command table generated from Redis 8.12.1's `COMMAND INFO` (arity, flags, key positions, ACL categories) drives
  argument-count checks, permissions, and key locks.

Storage
- `Storage.Mode` `Sqlite`: keys in a SQLite database file (WAL), with RAM as a bounded LRU cache (the Caching library,
  5.1.6). Changes made by a batch of requests are committed before the batch's replies are written; a failed commit
  discards the replies and disconnects the client. Settings: `DatabaseFile`, `CacheMaxBytes`, `CacheShards`,
  `Synchronous` (`Normal` or `Full`). A lock file keeps a second server off the same database.
- Logical databases: `SELECT` now isolates keys (before, every database shared one keyspace), `FLUSHDB` clears the
  selected database, and the new `FLUSHALL` clears all. `DBSIZE` and `INFO keyspace` count each database.
- Each command holds locks on the keys it names while it runs, so concurrent read-modify-write commands on one key
  no longer lose updates (8 connections x 1,000 `INCR` now always gives 8,000).
- `SCAN` pages with a real cursor and honours `MATCH`, `COUNT`, and `TYPE`. Before, it returned every key at once.
- New `RANDOMKEY`. `DEL` and `EXISTS` accept several keys (before, only the first was used).
- The unknown-command error matches Redis: the name as sent, then `, with args beginning with:` and the arguments.

Dashboard (v0.2.0)
- Login with user name and password. Each browser session gets its own authenticated connection, kept server-side
  behind an `HttpOnly`, `SameSite=Strict` cookie; logout and a 30-minute idle timeout close it. Before, the backend
  connected to whatever address a request header named and shared one connection among all browsers.
- `REDISH_DASHBOARD_TARGETS` limits the servers a login may reach (default `localhost:6379,127.0.0.1:6379`;
  compose sets `redish:6379`), and the login page offers those servers as a list. User name and password are
  optional. A failed login leaves the current session open. Error messages are redacted of credentials. Removed
  the `cors` dependency.

Telemetry
- New metrics: `redish.auth.rejections` (by `reason`: `noauth`, `noperm`), `redish.storage.commit.duration`,
  `redish.storage.commit.keys`, and `redish.storage.errors`. The Caching library's meter is collected for the
  SQLite read cache (`cache_name` `redish-sqlite-NN`). New Grafana panels for storage, the read cache, and refused
  commands, and new recommended alerts.

Also in this release
- Redish.Server runs on the 0.4.0 request path: Redis framing (inline commands, Redis's protocol errors, the POST
  and Host: guard), commands read from `Arguments`, each request executed in order on its connection's read loop,
  and replies appended to a per-connection `RespReplyBuffer` written once per batch on `RequestsParsed`. Before,
  each command ran in an `async void` handler and wrote its own reply under a per-client lock.
- Fix: Redish.Server replies are encoded as Latin-1, matching how arguments are decoded. Before, replies were
  encoded as UTF-8 while bulk lengths counted characters, so any value with a byte of 0x80 or more (UTF-8 text
  such as "é", or binary data) got a reply whose length did not match its bytes. `INFO` declares its exact
  byte length.
- Redish.Server settings: `MaxBulkLength` (Redis's `proto-max-bulk-len`, default 512 MiB) and `Tls` (`Enabled`,
  `CertificateFile`, `CertificatePassword`, `HandshakeTimeoutMs`).
- Removed Redish.Server's `InlineCommandHandler`, which ran bulk strings as commands without replying; inline
  commands are now parsed by the library.
- Telemetry: Redish's `respond` stage now measures encoding the reply; socket write failures are counted per batch
  in `redish.response.errors`; `client_gone` is no longer emitted.
- New test suite `RedishProtocol` (8 cases).
- README: full accuracy pass and a new Motivation section (exploration, testing, and production).
- Moved the completed design documents to `archive/`.

v0.4.0
Production plumbing: the parser, the read loop, and the connection API were rewritten so a production server can
run on the library (PepperX will move back onto it). Public API changes are additive; behavior changes are listed
under "Behavior changes".

- Parser: incremental and linear-time over bytes. Earlier versions decoded the receive buffer to a string and
  re-parsed from the start on every read, which was roughly cubic in the request size. Measured on loopback,
  Release, one write per request, from the write to `ArrayReceived`:

  | Request | 0.3.0 | 0.4.0 |
  |---|---|---|
  | 10,000 arguments (129 KB) | 1,132 ms | 0.3 ms |
  | 100,000 arguments (1.4 MB) in one write | not measured | 7.0 ms (best of three) |
  | 100,000 arguments in 1,000-byte writes | not measured | 6.4 ms |
  | 100,000 inline `PING`s in one write | stalled (inline unsupported) | 7.1 ms |
  | One 64 MiB bulk argument | not measured | 64.0 MiB allocated in the process |

  The 0.3.0 numbers were measured on 0.2.2, which has the same parser. 0.3.0 took 20 ms for 1,000 arguments and 9,279 ms for 20,000 (each doubling multiplied the time by about 8).
  In 0.4.0, 10 times the arguments takes about 14 times as long (10,000 vs 100,000), within noise of linear.

- Arguments as bytes: `RespDataReceivedEventArgs.Arguments` (`IReadOnlyList<byte[]>`) holds every request's exact
  argument bytes, `IsInline` marks inline commands, and `MessageSize` is the wire size. A bulk string of 16 KiB or
  more is received into an array of its declared length (straight from the socket when nothing else is
  buffered) and handed out with no further copy.
- Request framing: `RespListenerSettings` (new constructor `RespListener(int port, RespListenerSettings)`) and
  `RespFramingEnum`. `Framing = Redis` frames requests exactly as Redis 8.12.1 does: a multibulk of bulk strings,
  or an inline command. The default, `Typed`, keeps typed events for every RESP2 and RESP3 value.
- Inline commands: a request that does not start with a RESP type prefix (`Typed`) or with `*` (`Redis`) is an
  inline command, parsed with Redis's rules (quotes, escapes, LF or CRLF, blank lines ignored, a NUL byte before
  the line end keeps the line incomplete) and raised as `ArrayReceived`. Before, it stalled the connection
  forever.
- Protocol errors: malformed requests get Redis's exact `-ERR Protocol error: ...` reply after the replies to the
  earlier requests, and the connection is closed. New `ProtocolError` event (on `RespListener` and
  `RespInterface`, with `RespProtocolErrorEventArgs` and `RespProtocolErrorEnum`): a host that queues replies sets
  `Handled`, sends `Reply` in order, and calls `DisconnectClientByGuid`; otherwise the listener closes the
  connection within `ProtocolErrorCloseTimeout` (default 30 s). Unhandled, the listener writes the reply and closes
  once the client closes or within one second.
- `POST` and `Host:` close the connection with no reply, as Redis does (`CloseOnCrossProtocolCommands`, default
  true); Redis's warning is logged at most once a minute per listener.
- Limits: `MaxBulkLength` (default 512 MiB, as Redis's `proto-max-bulk-len`), `MaxBulkLengthProvider`,
  `MaxMultibulkLength`, and `AuthenticationRequired` (Redis's unauthenticated limits: 10 elements, 16 KiB bulk
  strings). All are read on every header, so they can change at runtime. `ValidateBulkTerminator` (default false)
  checks the CRLF after bulk payloads, which Redis does not.
- Zero-copy requests: `RequestReceived` (with `RespRequestEventArgs`) is raised before `ArrayReceived` with a pooled
  `RespRequest` that reads arguments in place in the receive buffer (`Count`, indexer, `GetMemory`, `ToArray`,
  `TryTakeOwned`, `Wire`, `Size`, `IsInline`, `IsValid`). It is valid until `RequestsParsed` for its batch; reading
  it later throws `InvalidOperationException`. A host that subscribes only to `RequestReceived` causes no library
  allocation per request (measured: 0 bytes per `PING` round trip and per pipelined `GET`/`SET`).
  `DecodeValues` and `RetainMessageBytes` (both default true) turn off `Value` strings and `MessageBytes`.
- Batch end: `RequestsParsed` (with `RespRequestsParsedEventArgs`: `Count`, `Bytes`) is raised after the last
  message parsed from one read, so a host can flush its replies once per batch.
- `RespRequestReader`: the same incremental parser, public, for hosts that read their own sockets.
- `RespReplyBuffer`: builds replies in a pooled buffer (`AppendSimpleString`, `AppendError`, `AppendInteger`,
  `AppendBulk`, `AppendNullBulk`, `AppendArrayHeader`, `AppendRaw`, `FlushAsync`) and writes bulk replies of 64
  KiB or more straight from the caller's array (`WriteBulkAsync`).
- TLS: `RespListenerSettings.Tls` (`RespTlsSettings`: `Enabled`, `Certificate`, `HandshakeTimeoutMs`,
  `ClientCertificateRequired`, `ClientCertificateValidation`, `EnabledProtocols`). The handshake runs after the
  PROXY header and before `ClientConnected`. `ClientInfo.IsTls` and `RemoteCertificate`. `StartAsync` throws
  `InvalidOperationException` for a missing certificate or one without a private key.
- Connection API: `ClientInfo.Stream` (the TLS stream or the socket stream: write replies here),
  `ClientInfo.LocalEndPoint` (the PROXY destination when a header was sent), `ClientInfo.Closed` (a task),
  `ClientInfo.Metadata`; `RetrieveClients(predicate)`, `DisconnectClientByGuid(guid, reason)`,
  `DisconnectClients(predicate, reason)`, and `DisconnectClientAsync(guid, finalReply, flushTimeout, reason)`.
- Socket handling: `ListenAddress` (default `IPAddress.Any`; `IPv6Any` accepts IPv4 too), `ListenBacklog` (512),
  `NoDelay` (true). Pooled receive buffers that grow only when a message needs it and shrink back to 16 KiB when
  drained. Waiting reads and writes allocate nothing.
- `RespInterface`: `ProtocolError`, `RequestsParsed`, and `RequestReceived` with their `...Action` and
  `...EventHandler` forms. The documentation of the `Func<..., string>` handlers now says their return value is
  ignored (it always was).
- Telemetry: `redisresp.parse.errors` counts each protocol error kind (`unbalanced_quotes`, `inline_too_big`,
  `invalid_multibulk_length`, `unauthenticated_multibulk_length`, `expected_bulk`, `invalid_bulk_length`,
  `unauthenticated_bulk_length`, `mbulk_count_too_big`, `bulk_count_too_big`); close reasons `protocol_error` and
  `security_warning`; new counters `redisresp.requests.inline` and `redisresp.tls.handshake.errors`; a `tls` label
  on `redisresp.connections.accepted`; `resp.inline` on the `resp.dispatch` span. `RespTelemetry.ErrorUnknownPrefix`
  is kept but no longer emitted. The `RedishProtocolErrors` alert text in TELEMETRY.md is updated.
- Behavior changes:
  - Input starting with an unknown type prefix is an inline command, not a stall.
  - Malformed requests are answered and closed instead of stalling the connection.
  - `DataReceived` is now raised, once per dispatched message after its typed event. It was declared but never
    raised; a host that subscribed to both `DataReceived` and a typed event now receives both.
  - `ClientDisconnected` is raised exactly once per connection (it could be raised twice on a server-side
    disconnect), never under the listener's lock. `Stop` waits up to 5 seconds for connections to close.
  - The `TcpListener` is created in `StartAsync`, so settings can change between construction and start.
  - RESP3 null (`_\r\n`) is parsed (`NullReceived`), and doubles parse with the invariant culture, including
    `inf`, `-inf`, and `nan`.
- Redish.Server and the samples write replies to `ClientInfo.Stream`.
- Tests: 359 cases (from 274). New suites: `RespInlineProtocol` (RRS-INL-01 to 15, each vector checked byte for
  byte against `redis:8.12.1` from `docker/compose.test.yaml` when it is reachable, then against the library),
  `RespRequestFraming` (RRS-INL-16 to 25, every split point), `RespTypedFraming` (RRS-TYP-01 to 06),
  `RespPipeline` (batches, a 10,000-deep pipeline, RRS-PERF-01 to 05), `RespConnectionApi`, `RespTls`
  (including StackExchange.Redis over TLS), `RespReplyBuffer`, `RespRequestView` (allocation budgets), and
  `RespWire` (reader ports from PepperX). `REDISRESP_TEST_SUITES` runs selected suites.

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
