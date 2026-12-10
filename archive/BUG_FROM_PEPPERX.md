# RedisRespServer: Redis-faithful request framing (inline commands, protocol errors, limits, performance)

Status: implemented in RedisRespServer 0.4.0 (2026-12-10), together with REDIS_RESP_SERVER_IMPROVEMENTS.md (in this folder), which
superseded the 0.2.3 target below. The framing rules here remain the normative specification for the parser; the
test vectors run against `redis:8.12.1` from `docker/compose.test.yaml`. Every Redis behavior quoted was checked
against a real `redis:8.12.1` container on 2026-12-06 (see Appendix B).

Reported by: PepperX (a Redis-compatible server on .NET 10 that consumes RedisRespServer 0.2.2 from NuGet).

Target release: RedisRespServer 0.2.3 (shipped as 0.4.0).

## Contents

- 0. Summary
- 1. Current behavior (as of 0.2.2, commit 13db0f0)
- 2. Design overview and public API additions
- 3. Requirement 1: inline commands
- 4. Requirement 2: multibulk protocol errors and the ProtocolError API
- 5. Requirement 3: cross-protocol scripting guard (POST and Host:)
- 6. Requirement 4: configurable limits
- 7. Requirement 5: parse performance
- 8. Requirement 6: delivery through the existing events
- 9. Requirement 7: tests
- 10. Requirement 8: release 0.2.3
- 11. Requirement 9: how PepperX adopts 0.2.3
- Appendix A: Redis error strings
- Appendix B: verification transcript against redis:8.12.1
- Appendix C: reference implementation in PepperX
- Appendix D: other defects found while reading the library

## 0. Summary

`RespListener` frames requests by decoding socket bytes as a Latin1 string and recognising only RESP type
prefixes. Redis does not frame requests that way: a request whose first byte is `*` is a multibulk (an array of
bulk strings), and anything else is an inline command (one text line). Because of this mismatch:

- An inline command such as `PING\r\n` (sent by `redis-benchmark -t ping_inline`, `telnet`, `nc`, and many
  health checks) stalls the connection forever. The bytes stay in the buffer, nothing is dispatched, and every
  later request on that connection is stuck behind them.
- Malformed headers (`*abc\r\n`, `$abc\r\n`, `*1\r\n@x\r\n`) also stall forever instead of producing Redis's
  `Protocol error` reply and closing the connection.
- There is no bulk length limit and no line length limit, so a client can make the server buffer without bound.
- Parsing is superlinear: a single 20,000-argument multibulk takes about 9.3 seconds to parse (Section 1.4).

This plan adds a Redis-faithful framing mode (opt-in), fixes the stall in the existing mode too, adds a
`ProtocolError` event so a host that pipelines replies can order the error behind earlier replies, adds the
limits, and replaces the string parser with an incremental byte parser.

## 1. Current behavior (as of 0.2.2, commit 13db0f0)

All citations are to `src/RedisRespServer/RespListener.cs` unless stated.

### 1.1 Read loop: `HandleClientAsync`

- Reads into a 4096-byte buffer (`byte[] buffer = new byte[4096]`).
- Appends every byte to a `List<byte> rawByteBuffer` one at a time, and appends
  `Encoding.Latin1.GetString(buffer, 0, bytesRead)` to a `StringBuilder dataBuffer`.
- Calls `ProcessRespData` after every read. If it returns `true` ("unparseable") and nothing was reported yet,
  records `RespInstrumentation.ParseFailed(RespTelemetry.ErrorUnknownPrefix)` once per connection
  (`parseErrorReported`). It never replies, never closes, and never discards the bytes, so the connection is
  stuck until the client disconnects.

### 1.2 `ProcessRespData`

- Calls `dataBuffer.ToString()` on every read, so the whole pending buffer is copied into a new string each time.
- Loops: `data.Substring(processedChars)` then `TryParseRespMessageWithBytes`. When that returns `null` it sets
  `unparseable = remainingData.Length > 0 && !IsRespPrefix(remainingData[0])` and stops.
- `null` means both "incomplete" and "cannot parse", so a parse failure on a valid prefix (for example a
  non-numeric length) is indistinguishable from "need more bytes" and stalls silently without even the
  `unknown_prefix` counter.
- Copies each message's bytes out of `rawByteBuffer` one byte at a time, then `RemoveRange` on both buffers.

### 1.3 `TryParseRespMessageWithBytes` and `IsRespPrefix`

- `IsRespPrefix` accepts `+ - : $ * , # ( ! = % ~ | >`. Any other first byte (including every letter, so every
  inline command) is unparseable.
- The top-level message may be any RESP2 or RESP3 type. `+PING\r\n` is dispatched as a `SimpleString` event, and
  `$4\r\nPING\r\n` as a `BulkString` event. Redis treats both as inline commands (`+PING` and `$4` are unknown
  commands to Redis).
- Lines are found with `data.IndexOf("\r\n")`; a bare LF is never a line end.
- Lengths are parsed with `int.TryParse`, which accepts `+4`, ` 4`, `04` and rejects values above
  `int.MaxValue`. Redis's `string2ll` rejects the first three. A failed parse returns `null` (stall).
- Arrays and the RESP3 aggregates recurse with `data.Substring(consumed)` for every element, so an N-element
  array allocates N suffix strings of decreasing length: O(N squared) bytes copied per parse attempt.
- An incomplete array is re-parsed from its first byte after every 4096-byte read.
- Array elements may be any type (the `array-mixed` and `array-nested` cases in `Resp2ParsingSuite` depend on
  this). Redis requires every multibulk element to be a `$` bulk string.
- No limit on bulk length, element count, or line length.
- `TryParseRespMessage(string)` (the non-byte variant) is unused except by its own recursion.

### 1.4 Measured parse cost (0.2.2 Release build, loopback, one write per request)

A single `*N` multibulk of `$len\r\nargI\r\n` elements, timed from the client write to `ArrayReceived`:

| Arguments | Request bytes | Time |
|---|---|---|
| 1,000 | 11,897 | 20 ms |
| 5,000 | 63,897 | 146 ms |
| 10,000 | 128,898 | 1,132 ms |
| 20,000 | 268,898 | 9,279 ms |

Doubling the argument count from 10,000 to 20,000 multiplies the time by about 8, so the cost is roughly cubic
(quadratic Substring copying per attempt, times one attempt per 4 KiB read).

### 1.5 Dispatch: `DispatchRespMessageWithBytes`

- Runs synchronously on the read loop and raises exactly one typed event (`ArrayReceived` for `*`).
- `RespDataReceivedEventArgs.Value` for an array is `object[]` of Latin1-decoded strings. `RawBytes` is `null`
  for arrays (the per-element `elementBytes` list is built and then discarded). `MessageBytes` holds the wire
  bytes of the message.
- `DataReceived` is declared and `OnDataReceived` exists, but nothing calls `OnDataReceived`. The event is never
  raised (see Appendix D).

### 1.6 Replies

The library never writes to a client socket. Hosts write replies themselves through
`ClientInfo.TcpClient.GetStream()` (README "Sending Responses to Clients"). The `Func<..., string>` handlers on
`RespInterface` (for example `ArrayHandler`) have their return value ignored. So any reply the library sends
(the protocol error reply below) is a new kind of write and must be coordinated with the host's writes.

### 1.7 Telemetry (TELEMETRY.md, `RespTelemetry.cs`, `RespInstrumentation.cs`)

- `redisresp.parse.errors{error_type}` is documented as "Input the parser cannot interpret (`unknown_prefix`),
  once per connection". `RespTelemetry.ErrorUnknownPrefix = "unknown_prefix"` is the only error type.
- `redisresp.connections.closed{close_reason}` has `client_closed`, `client_reset`, `server_disconnect`,
  `server_shutdown`, `error`.
- TELEMETRY.md has a Prometheus alert on `increase(redisresp_parse_errors_total[15m]) > 10`, and
  `assets/grafana/redish-connections.json` and `redish-overview.json` chart parse errors.
- `RespTelemetrySuite` case `unknown-prefix` asserts the counter is exactly 1 after two writes of garbage.

### 1.8 Existing tests that encode the current behavior

In `src/Test.Shared/Suites/RespNegativeSuite.cs`:

- `invalid-prefix-no-event` (`@invalid\r\n` raises no event)
- `malformed-integer-no-event` (`:notanumber\r\n`)
- `non-numeric-bulk-length-no-event` (`$abc\r\ndata\r\n` raises no event; today this stalls)
- `bad-input-does-not-crash-server` (`@garbage\r\n`)
- `empty-lines-resilience` (`\r\n\r\n`)

`Resp2ParsingSuite` and `Resp3ParsingSuite` send top-level non-array values (`+OK`, `:1`, `%`, `~`, `>`, ...)
and expect typed events. Section 2.1 keeps all of these passing in the default mode, except where a case
asserts a stall (listed in Section 9.6).

## 2. Design overview and public API additions

### 2.1 Two framing modes

Add `RespFramingEnum` (new file `RespFramingEnum.cs`, same style as `RespVersionEnum`):

| Value | Meaning |
|---|---|
| `Typed = 0` (default in 0.2.3) | Today's behavior: any top-level RESP2 or RESP3 value raises its typed event, and aggregate elements may be any type. Changes: a first byte that is not a RESP prefix starts an inline command (Section 3) instead of stalling; malformed headers give a protocol error (Section 4) instead of stalling; the limits in Section 6 apply; the parser is the new byte parser (Section 7). |
| `Redis = 1` | Exactly Redis 8.12.1 `processInputBuffer`: a request starting with `*` is a multibulk whose elements must all be `$` bulk strings; anything else is inline. Only `ArrayReceived` (and `DataReceived`) are raised. |

Reason for the default: `Typed` keeps every existing public behavior that a host could rely on (the
RESP2/RESP3 parsing suites, `Redish.Server`'s `OnBulkStringReceived`) while still fixing the stall for every
host without code changes. PepperX opts into `Redis`. The owner may make `Redis` the default in a later minor
release; note that in the CHANGELOG as a planned change if desired.

Both modes run on one incremental parser. The mode is checked at exactly two points: (a) the top-level
dispatch on the first byte (`*` vs typed prefix vs inline), and (b) the element header inside an aggregate (`$`
required in `Redis`, any prefix in `Typed`).

### 2.2 `RespListenerSettings` (new class, new file)

Add a constructor `RespListener(int port, RespListenerSettings settings)`; keep `RespListener(int port = 6379)`
(it uses `new RespListenerSettings()`). Expose the instance as `RespListener.Settings` (read-only reference; the
object's properties are read live, see below). Validate in setters and throw `ArgumentOutOfRangeException` /
`ArgumentNullException` as the repo does elsewhere.

| Property | Type | Default | Notes |
|---|---|---|---|
| `Framing` | `RespFramingEnum` | `Typed` | Read when a connection is accepted. |
| `MaxBulkLength` | `long` | `536870912` (512 MiB, Redis `proto-max-bulk-len` default) | Must be greater than 0. Read on every bulk header, so a host can change it at runtime. |
| `MaxBulkLengthProvider` | `Func<long>` | `null` | When set, called on every bulk header instead of reading `MaxBulkLength` (PepperX maps `CONFIG SET proto-max-bulk-len` to its own setting). |
| `MaxMultibulkLength` | `int` | `int.MaxValue` | Redis's only limit is `INT_MAX`. Lower values are a library extension. |
| `AuthenticationRequired` | `Func<Guid, bool>` | `null` | When set and it returns true for the connection, Redis's unauthenticated limits apply (Section 6.3). `null` means never. |
| `CloseOnCrossProtocolCommands` | `bool` | `true` | Section 5. |
| `ProtocolErrorCloseTimeout` | `TimeSpan` | 30 seconds | Section 4.4: how long a host that handled a protocol error may take to close the connection before the library closes it. Must be positive. |
| `DecodeValues` | `bool` | `true` | When false, requests that carry `Arguments` (Section 8) get `Value = null` and `RawData` is not built, saving one string per argument. Typed non-request values are always decoded. |
| `RetainMessageBytes` | `bool` | `true` | When false, `MessageBytes` is `null` (the new `MessageSize` is always set). |

Constants on `RespListener` (public, documented, not configurable because Redis's are compile-time):

- `public const int InlineMaxBytes = 65536;` (Redis `PROTO_INLINE_MAX_SIZE`)
- `public const int ReadChunkBytes = 16384;` (Redis `PROTO_IOBUF_LEN`; the read size, see Section 3.6)

### 2.3 `ProtocolError` event

New types (each in its own file, XML-documented like the rest of the library):

```csharp
public enum RespProtocolErrorEnum
{
    UnbalancedQuotes,
    InlineTooBig,
    InvalidMultibulkLength,
    UnauthenticatedMultibulkLength,
    ExpectedBulk,
    InvalidBulkLength,
    UnauthenticatedBulkLength,
    MultibulkCountTooBig,
    BulkCountTooBig,
    SecurityWarning
}

public class RespProtocolErrorEventArgs : EventArgs
{
    public Guid ClientGUID { get; set; }
    public IPEndPoint RemoteEndPoint { get; set; }
    public RespProtocolErrorEnum Kind { get; set; }

    // Redis's error text without the "-ERR " class and without CRLF,
    // for example "Protocol error: invalid bulk length". Null for SecurityWarning.
    public string Message { get; set; }

    // The exact reply bytes Redis sends, for example "-ERR Protocol error: invalid bulk length\r\n".
    // Empty (never null) for SecurityWarning.
    public byte[] Reply { get; set; }

    // Set to true by a subscriber that takes over sending Reply and closing the connection.
    public bool Handled { get; set; }

    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
```

On `RespListener`: `public event EventHandler<RespProtocolErrorEventArgs> ProtocolError;` and
`protected virtual void OnProtocolError(RespProtocolErrorEventArgs e)`.

On `RespInterface`, re-expose it with the existing triple pattern: `ProtocolError` event,
`ProtocolErrorAction` (`Action<RespProtocolErrorEventArgs>`), and `ProtocolErrorEventHandler`, wired in the
constructor and unwired in `Dispose`. `Handled` set by any of them counts.

Semantics are in Section 4.4.

### 2.4 Additions to `RespDataReceivedEventArgs`

| Property | Type | Meaning |
|---|---|---|
| `Arguments` | `IReadOnlyList<byte[]>` | The request's arguments as exact bytes, command first. Set for every request in `Redis` mode (inline or multibulk), and in `Typed` mode for inline requests and for top-level `*` arrays whose elements are all non-null bulk strings. Otherwise `null`. |
| `IsInline` | `bool` | True when the request was an inline command. |
| `MessageSize` | `long` | Wire size of the request in bytes (always set, even when `MessageBytes` is not retained). |

`RawData` becomes lazily computed: if it was not set, the getter returns `Encoding.Latin1.GetString(MessageBytes)`
(or `null` when `MessageBytes` is `null`) and caches it. The setter is unchanged. This keeps compatibility while
removing a per-request string copy.

### 2.5 Close reasons and disconnect events

- `ClientDisconnectedEventArgs.Reason`: `"Protocol error"` after a protocol error, `"Security warning"` after
  POST or Host:.
- Fix the double `ClientDisconnected` event (Appendix D item 2) in the same release: raise it exactly once per
  connection.

## 3. Requirement 1: inline commands

Applies in both modes. In `Redis` mode every request whose first byte is not `*` is inline. In `Typed` mode a
request is inline when its first byte is not one of `IsRespPrefix`'s characters.

### 3.1 Finding the line (Redis `processInlineBuffer`)

1. Search the unconsumed bytes for `\n`. The search stops at the first NUL byte (Redis uses `strchr` on a
   NUL-terminated buffer): if a NUL comes before the first `\n`, treat the line as not found.
2. If not found: if the unconsumed byte count is greater than `InlineMaxBytes` (65536), it is a protocol error
   `Protocol error: too big inline request` (Section 3.6). Otherwise wait for more bytes.
3. If found at index `i`: the line is bytes `[0, i)`; if `i > 0` and byte `i - 1` is `\r`, drop that one `\r`.
   Only one `\r` is dropped. Consume `i + 1` bytes.
4. Split the line with Section 3.2. If the split fails, protocol error
   `Protocol error: unbalanced quotes in request`.
5. If the split gives zero arguments (an empty or blank line), ignore it silently: no event, no reply. Continue
   with the next request.
6. Otherwise apply the security check (Section 5), then dispatch (Section 8).

Do not rescan bytes already searched when more bytes arrive: keep the scan offset in parser state (the line is
at most 64 KiB, so this is a constant-factor gain, but it is required for the linear-time target).

### 3.2 Splitting (Redis `sdssplitargs`)

Whitespace for skipping between arguments and for the "after a closing quote" check is C `isspace`: space,
`\t`, `\n`, `\v`, `\f`, `\r` (bytes 9 to 13 and 32).

Loop:

1. Skip whitespace. If the end of the line is reached, return the arguments collected so far.
2. Start a new argument (it may be empty, see `""` below). State: not in quotes.
3. Read bytes until the argument is done:
   - Not in quotes:
     - Space, `\n`, `\r`, `\t`, or end of line: the argument is done. (`\v` and `\f` do not end an unquoted
       argument; they are kept as bytes. They are only skipped between arguments.)
     - `"`: enter double-quote mode (this may happen mid-argument: `a"b c"` is one argument `ab c`).
     - `'`: enter single-quote mode.
     - Any other byte: append it.
   - In double quotes:
     - `\` followed by `x` followed by two hex digits (`0-9a-fA-F`): append the byte with that value, consume 4
       bytes.
     - `\` followed by any byte `c` (not end of line): consume 2 bytes and append: `n` gives `\n` (10), `r` gives
       `\r` (13), `t` gives `\t` (9), `b` gives `\b` (8), `a` gives BEL (7), anything else gives `c` itself
       (so `\\` gives `\`, `\"` gives `"`, `\q` gives `q`, `\x4g` gives `x` then `4g` continues normally).
     - `\` at the end of the line: append `\`; the next step sees end of line and fails.
     - `"`: closing quote. The next byte must be whitespace or the end of the line, otherwise the split fails
       (unbalanced quotes). The argument is done.
     - End of line: the split fails (unbalanced quotes).
     - Any other byte: append it.
   - In single quotes:
     - `\` followed by `'`: append `'`, consume 2 bytes.
     - `'`: closing quote, same rule as above (next byte must be whitespace or end of line, else fail).
     - End of line: the split fails.
     - Any other byte, including `\`: append it.
4. Append the argument and go to step 1.

The reference `RespRequestParser.SplitInline` in PepperX commit 7349fee implements exactly this (Appendix C).

### 3.3 Required results (all verified against Redis 8.12.1)

| Input bytes | Arguments / result |
|---|---|
| `PING\r\n` and `PING\n` | `PING` |
| `  PING   \r\n` | `PING` |
| `ECHO a\tb\r\n` | `ECHO`, `a`, `b` |
| `ECHO a\vb\r\n` | `ECHO`, `a\vb` (3 bytes) |
| `ECHO \v b\r\n` | `ECHO`, `b` |
| `PING\rX\r\n` | `PING`, `X` |
| `PING\r\r\n` | `PING` |
| `ECHO "a\x41\n\t"\r\n` | `ECHO`, `aA` LF TAB (4 bytes) |
| `ECHO "a b\x41\x4g\n\q"\r\n` | `ECHO`, `a bAx4g` LF `q` (9 bytes) |
| `ECHO "\x4a\x4A\t\r\b\a\\\""\r\n` | `ECHO`, `JJ` TAB CR BS BEL `\` `"` (8 bytes) |
| `ECHO "a\x"\r\n` | `ECHO`, `ax` |
| `ECHO "\x0"\r\n` | `ECHO`, `x0` |
| `ECHO "\xzz"\r\n` | `ECHO`, `xzz` |
| `ECHO ""\r\n` | `ECHO`, empty argument |
| `ECHO a"b c"\r\n` | `ECHO`, `ab c` |
| `ECHO "x"\t\r\n` | `ECHO`, `x` |
| `ECHO 'it\'s \x41'\r\n` | `ECHO`, `it's \x41` (9 bytes, backslash kept) |
| `ECHO 'a\nb'\r\n` | `ECHO`, `a\nb` (4 bytes) |
| `ECHO 'say "hi"'\r\n` | `ECHO`, `say "hi"` |
| `\r\n`, `\n\n\r\n`, `  \r\n` | ignored, no reply |
| `ECHO "abc\r\n` | unbalanced quotes |
| `ECHO "a"b\r\n` | unbalanced quotes (closing quote not followed by whitespace) |
| `ECHO 'a'b\r\n`, `ECHO 'abc\r\n` | unbalanced quotes |
| `ECHO a"b c"d\r\n` | unbalanced quotes |
| `ECHO "\"\r\n`, `ECHO "\\r\n` (one backslash then CRLF) | unbalanced quotes |
| `ECHO a\0b\r\nPING\r\n` | NUL before the line end: nothing is dispatched, no reply, the connection stays open (it errors only once more than 64 KiB is buffered with no line found) |

### 3.4 Typed-mode note

In `Typed` mode the inline decision is made only on the first byte of a top-level request. `+PING\r\n` stays a
`SimpleString` event in `Typed` mode. In `Redis` mode it is the inline command `+PING`, and
`$4\r\nPING\r\n` is two inline commands, `$4` then `PING`.

### 3.5 Errors

- `Protocol error: unbalanced quotes in request`
- `Protocol error: too big inline request`

Reply bytes are `-ERR ` + message + `\r\n`. The connection closes after it (Section 4.4).

### 3.6 The 64 KiB check, exactly as Redis does it

Redis reads at most 16384 bytes per read for inline requests and runs the check after each read: "no `\n`
found and more than 65536 unconsumed bytes". The read granularity is observable. On loopback with one client
write:

- `ECHO ` + 81000 `x` + `\r\n` (81,007 bytes): Redis answers the 81000-byte bulk. The line end lies within the
  first 5 x 16384 = 81920 bytes, so it is found before the check fails.
- `ECHO ` + 82000 `x` + `\r\n` (82,007 bytes): `-ERR Protocol error: too big inline request`, closed.
- 65536 bytes with no line end: no reply, connection open. 65537 or more (70,000 tested): error, closed.

So the library must:

- Read in chunks of `ReadChunkBytes` (16384), not 4096 (today's `HandleClientAsync` buffer). While a large bulk
  argument is pending, it may read more at once (Redis reads the remainder of a big argument directly), which
  does not affect the inline check.
- Run the "too big" checks once per read, after the read's bytes are added and after every complete request
  in the buffer has been parsed and dispatched, on the remaining unconsumed bytes.

The same applies to the multibulk count line and bulk count line checks in Section 4.

## 4. Requirement 2: multibulk protocol errors and the ProtocolError API

### 4.1 Multibulk parsing (Redis `processMultibulkBuffer`), `Redis` mode

Count line (request starts with `*`):

1. Search for `\r` (stopping at NUL, as in 3.1). Not found: if more than 65536 unconsumed bytes, error
   `Protocol error: too big mbulk count string`; else wait.
2. If the `\r` is the last unconsumed byte, wait (Redis needs one more byte, and it does not check that the byte
   after `\r` is `\n`: `*1\rX$4\r\nPING\r\n` is a valid `PING`).
3. Parse the bytes between `*` and `\r` with `string2ll` rules (4.3). Failure, or a value greater than
   `int.MaxValue` (or `MaxMultibulkLength`), gives `Protocol error: invalid multibulk length`.
4. If `AuthenticationRequired` returns true and the count is greater than 10:
   `Protocol error: unauthenticated multibulk length`.
5. Consume through the byte after `\r`. If the count is 0 or negative, the request is ignored (no event, no
   reply), and parsing continues with the next request.
6. Pre-size the argument list to `min(count, 1024)`, never to `count` (a client can send `*2147483647`).

Each element:

1. Search for `\r` (stopping at NUL). Not found: if more than 65536 unconsumed bytes, error
   `Protocol error: too big bulk count string`; else wait. If `\r` is the last unconsumed byte, wait.
2. If the first byte is not `$`: error `Protocol error: expected '$', got 'C'`, where `C` is that byte, except
   that `\r` and `\n` are written as a space (Redis replaces line breaks in error text). Any other byte is sent
   as is.
3. Parse the length with `string2ll`. Failure, a negative value, or a value greater than the current max bulk
   length (`MaxBulkLengthProvider()` if set, else `MaxBulkLength`) gives `Protocol error: invalid bulk length`.
4. If `AuthenticationRequired` returns true and the length is greater than 16384:
   `Protocol error: unauthenticated bulk length`.
5. Consume the header. Wait until `length + 2` bytes are available. Take `length` bytes as the argument, then
   skip the next 2 bytes without checking them (`*1\r\n$4\r\nPINGxxPING\r\n` is `PING` then the inline `PING`).

When all elements are read: security check (Section 5), then dispatch (Section 8).

### 4.2 `Typed` mode

Same rules for `*` with these differences: elements may be any RESP type (today's behavior). Aggregate count
lines (`*`, `%`, `~`, `|`, `>`) use the count rules above (`-1` is the null aggregate and raises
`NullReceived` as today; other negatives and 0 behave as today). Blob lengths (`$`, `!`, `=`) use the bulk length
rules above, except that `-1` is the null value as today. An element whose first byte is not a RESP prefix gives
`Protocol error: expected '$', got 'C'`. A top-level simple line (`+ - : , # (`) or top-level blob header longer
than 65536 bytes without `\r` gives `Protocol error: too big inline request`. Simple lines keep requiring CRLF
as today.

### 4.3 `string2ll` rules

Accept: `0`; an optional leading `-` followed by a digit `1-9` and further digits; at most 20 characters; value in
`long` range. Reject: empty, `+` sign, leading zeros (`04`, `-0`, `01`), spaces, any other byte. The reference
`TryParseInteger` in Appendix C implements this.

### 4.4 Error delivery and closing: the ProtocolError API

Redis's behavior: requests that were complete before the bad bytes are executed and answered in order; then the
error reply is sent; then the connection is closed. Nothing after the bad bytes is executed. Example (verified):
`PING\r\nECHO "x\r\nPING\r\n` gives `+PONG\r\n-ERR Protocol error: unbalanced quotes in request\r\n` and close.

Required library behavior, per connection, on the read loop:

1. Dispatch every complete request that precedes the error, in order, exactly as normal (synchronously, as
   today).
2. Record telemetry (Section 10.3). Log at `SeverityEnum.Debug`: `client {guid} protocol error: {Message}`.
3. Stop parsing. Discard all buffered and future bytes from this connection without parsing them. Keep reading
   from the socket (and discarding) until it closes, so unread bytes in the kernel buffer cannot turn the close
   into a TCP reset that destroys the reply in flight.
4. Raise `ProtocolError` once, on the read loop, after step 1. A host that queues requests from its event
   handlers is therefore guaranteed to receive the error after every earlier request.
5. If after the event `Handled` is true: the host owns the reply and the close. It sends `Reply` after its own
   replies to the earlier requests, then calls `DisconnectClientByGuid`. If the connection is still open after
   `ProtocolErrorCloseTimeout`, the library closes it (close reason `protocol_error`) and logs at `Warn`.
6. If `Handled` is false (no subscriber, or none set it): the library writes `Reply` to the socket itself, then
   closes the connection: `Socket.Shutdown(SocketShutdown.Send)` then `Close`. For hosts that write replies
   synchronously inside their event handlers (as the samples do), the earlier replies are already written, so the
   order is correct. Hosts that reply asynchronously (for example `Redish.Server`'s `async void` handlers) must
   subscribe and set `Handled` to guarantee the order; document this in the README.
7. `DisconnectClientByGuid` gains the same graceful close: `Shutdown(Send)` before `Close`, wrapped in try/catch.

Do not throw from the read loop because of a protocol error, and do not raise `ErrorOccurred` for it (it is a
client fault, not a server error).

### 4.5 Errors in this section (exact reply bytes)

| Kind | Reply bytes |
|---|---|
| `InvalidMultibulkLength` | `-ERR Protocol error: invalid multibulk length\r\n` |
| `UnauthenticatedMultibulkLength` | `-ERR Protocol error: unauthenticated multibulk length\r\n` |
| `ExpectedBulk` | `-ERR Protocol error: expected '$', got 'C'\r\n` |
| `InvalidBulkLength` | `-ERR Protocol error: invalid bulk length\r\n` |
| `UnauthenticatedBulkLength` | `-ERR Protocol error: unauthenticated bulk length\r\n` |
| `MultibulkCountTooBig` | `-ERR Protocol error: too big mbulk count string\r\n` |
| `BulkCountTooBig` | `-ERR Protocol error: too big bulk count string\r\n` |

### 4.6 Acceptance (each verified against Redis 8.12.1; all close the connection)

| Input | Reply |
|---|---|
| `*abc\r\n`, `*01\r\n`, `*-0\r\nPING\r\n`, `*+1\r\n$4\r\nPING\r\n`, `* 1\r\n...`, `*1\n$4\r\nPING\r\n`, `*3000000000\r\n` | invalid multibulk length |
| `*1\r\n$4\r\nPING\r\n*\r\n` | `+PONG\r\n` then invalid multibulk length |
| `*1\r\nPING\r\n` | `expected '$', got 'P'` |
| `*1\r\n:4\r\n` | `expected '$', got ':'` |
| `*1\r\n\r\n\r\n` | `expected '$', got ' '` |
| `*1\r\n$-1\r\n`, `*1\r\n$abc\r\n`, `*1\r\n$ 4\r\nPING\r\n`, `*1\r\n$+4\r\nPING\r\n`, `*1\r\n$04\r\nPING\r\n`, `*1\r\n$600000000\r\n` | invalid bulk length |
| `*` + 70000 x `1` | too big mbulk count string |
| `*1\r\n` + 70000 x `$` | too big bulk count string |

And these stay open with the reply shown: `*0\r\nPING\r\n`, `*-1\r\nPING\r\n`, `*-5\r\nPING\r\n` give `+PONG\r\n`;
`*1\r\n$4\r\nPINGxxPING\r\n` gives `+PONG\r\n+PONG\r\n`; `*1\rX$4\r\nPING\r\n` and `*1\r\n$4\rXPING\r\n` give
`+PONG\r\n`; `*2\r\n$4\r\nECHO\r\n$0\r\n\r\n` gives `$0\r\n\r\n`.

## 5. Requirement 3: cross-protocol scripting guard (POST and Host:)

### 5.1 Redis semantics (8.12.1)

`POST` and `host:` are entries in Redis's command table whose handler is `securityWarningCommand`. So the check
is: the first argument of a request (inline or multibulk) equals `POST` or `Host:`, compared ASCII
case-insensitively, exact length (4 or 5 bytes). It is not "the request contains Host:". An HTTP request is
seen by Redis as a series of inline requests, one per line: `GET / HTTP/1.1` is an ordinary (failing) command,
and the following `Host: example` line is the one that triggers the guard. A `POST` request line triggers it
on its first line.

`securityWarningCommand` logs at warning level, at most once every 60 seconds per process, then calls
`freeClientAsync`. No reply is sent. The logged text (from the container's log) is:

```
Possible SECURITY ATTACK detected. It looks like somebody is sending POST or Host: commands to Redis. This is likely due to an attacker attempting to use Cross Protocol Scripting to compromise your Redis instance. Connection from 192.168.65.1:54121 aborted.
```

(When the peer address is unknown Redis logs the same text ending in `Connection aborted.`)

`freeClientAsync` also discards output not yet written, so Redis drops the replies to requests that arrived in
the same read as the POST: `PING\r\nPOST / HTTP/1.1\r\n` in one write gives no bytes at all, while `PING\r\n` and
then, in a later write, `POST / HTTP/1.1\r\n` gives `+PONG\r\n` and close.

### 5.2 Required library behavior

When `CloseOnCrossProtocolCommands` is true (default), in both modes, after a request is fully parsed and before
dispatch:

1. If its first argument is `POST` or `Host:` (case-insensitive), do not dispatch it. Treat it as a protocol
   error with `Kind = SecurityWarning`, `Message = null`, `Reply` empty, following Section 4.4 (earlier requests
   are dispatched; then `ProtocolError`; then default close without writing anything, or host close).
2. Log through `Logger` at `SeverityEnum.Warn` the Redis text above with `Connection from {ip}:{port} aborted.`,
   rate-limited to once per 60 seconds per `RespListener` instance (track the last log time with
   `Interlocked`).
3. In `Typed` mode the check applies to inline requests and to `*` arrays whose first element is a bulk string.

Documented divergence: the library does not drop replies to earlier requests in the same read; it lets them
complete, then closes. This is what PepperX's reference does. Tests send the POST in a later write so both
servers agree.

### 5.3 Acceptance (all close the connection)

| Writes | Reply |
|---|---|
| `POST / HTTP/1.1\r\nHost: localhost\r\n\r\n` | none |
| `PING\r\n`, then 40 ms later `post /x HTTP/1.1\r\nPING\r\n` | `+PONG\r\n` |
| `Host: example\r\n` | none |
| `*2\r\n$5\r\nHOST:\r\n$1\r\nx\r\n` | none |
| `PING\r\n`, then `*1\r\n$4\r\npost\r\n` | `+PONG\r\n` |
| `PING\r\n`, then `GET / HTTP/1.1\r\nHost: x\r\n` | `+PONG\r\n` (Redis drops the GET error reply because it is in the same read as Host:; the library test must accept either `+PONG\r\n` followed by nothing, or include the GET reply, and should therefore not use this vector for exact-byte comparison) |

And `ProtocolError` is raised with `Kind == SecurityWarning`, and the `Logger` receives exactly one warning for
two such connections within 60 seconds.

## 6. Requirement 4: configurable limits

### 6.1 Max bulk length (`proto-max-bulk-len`)

- `MaxBulkLength` default 536870912, or `MaxBulkLengthProvider` when set; read on every bulk header (4.1 step 3).
- A bulk length greater than the limit is `Protocol error: invalid bulk length`. A length equal to the limit is
  accepted.
- Verified with a Redis started with `--proto-max-bulk-len 1mb`: `*1\r\n$1048577\r\n` gives invalid bulk length
  and close; `*1\r\n$1048576\r\n` is accepted (waits for the payload).
- Do not allocate the argument array until its payload has arrived, or allocate lazily in bounded steps, so a
  header alone cannot make the server allocate 512 MiB.

### 6.2 Max multibulk count

- Redis has no configurable limit: a count above `INT_MAX` (2147483647) is `invalid multibulk length`.
- `MaxMultibulkLength` (default `int.MaxValue`) lets a host lower it; a count above it gives the same error.

### 6.3 Unauthenticated limits

Redis 8.12.1 applies these when the connection must authenticate and has not (verified with `--requirepass`):

- multibulk count above 10: `-ERR Protocol error: unauthenticated multibulk length\r\n`, close (`*11\r\n`); `*10\r\n` is fine.
- bulk length above 16384: `-ERR Protocol error: unauthenticated bulk length\r\n`, close (`*2\r\n$16385\r\n`); `$16384` is fine.

The library applies them only when `AuthenticationRequired` is set and returns true for the connection. The
check order is: invalid first, then unauthenticated. Document that the callback is evaluated at parse time,
which for a host that executes requests asynchronously may be before an earlier `AUTH` in the same pipeline has
run; Redis evaluates it after earlier requests have executed. Hosts with that concern can leave it `null`.

### 6.4 Line limits

`InlineMaxBytes` (65536) bounds inline lines and the `*` and `$` count lines (Sections 3.6, 4.1). This bounds the
memory a client can make the server hold without a complete header.

## 7. Requirement 5: parse performance

### 7.1 Requirements

1. No Latin1 string of the receive buffer. Delete `StringBuilder dataBuffer`, `List<byte> rawByteBuffer`,
   `TryParseRespMessageWithBytes`, and the unused `TryParseRespMessage`. Parse `ReadOnlySpan<byte>` (or
   `ReadOnlySequence<byte>` if the implementation uses `System.IO.Pipelines`; a single growable `byte[]` with
   start and end offsets, as in the reference, is simpler and sufficient).
2. Incremental: parser state survives between reads. For a multibulk it keeps the remaining element count, the
   current bulk length (or "header pending"), and the arguments parsed so far. A read that completes element K
   resumes at element K, never at element 0. For an inline line it keeps the scan offset.
3. Each argument's bytes are copied once, from the receive buffer into its own `byte[]` (or zero times if the
   implementation reads big arguments directly into their final array, as Redis does above 32 KiB).
4. Strings are created only at dispatch and only when `DecodeValues` is true (one `Encoding.Latin1.GetString`
   per argument, to keep `Value`'s current contents).
5. Buffer management: compact (move unconsumed bytes to the front) only when free space is needed; grow by
   doubling; when a pending bulk argument is larger than free space, grow to fit it; after the buffer drains,
   shrink buffers above 1 MiB back to the default size. Never use `List<byte>.RemoveRange` or per-byte copies.
6. The read loop reads into the parser's free space (`ReadChunkBytes`, or the rest of a pending big argument).

### 7.2 Targets and benchmark

Add a Touchstone stress case (in `StressSuite`) and, optionally, a `src/Test.Benchmark` BenchmarkDotNet project
that is not part of the test run.

- RRS-PERF-01: one multibulk of 100,000 arguments (`arg0` .. `arg99999`, about 1.4 MB) sent in one write,
  timed from the write to `ArrayReceived`, best of three runs: must complete in under 500 ms in Release on a
  developer machine (expected well under 100 ms).
- RRS-PERF-02: linearity. Time 10,000 and 100,000 arguments (best of three each). The ratio must be at most 20
  (linear is 10; today it is about cubic).
- RRS-PERF-03: the same 100,000-argument request written in 1,000-byte chunks with no delay: under 1 second,
  proving there is no re-parse from the start per read.
- RRS-PERF-04: one 64 MiB bulk argument (`*2\r\n$3\r\nSET\r\n$67108864\r\n...`): completes, peak managed
  allocation for the request under 3 x 64 MiB (measure with `GC.GetAllocatedBytesForCurrentThread` around the
  parse in a parser unit test, or `GC.GetTotalAllocatedBytes` around the case).
- RRS-PERF-05: inline `PING\r\n` x 100,000 in one write: all dispatched in under 500 ms.

Record the before and after numbers from Section 1.4 and these cases in the CHANGELOG entry.

## 8. Requirement 6: delivery through the existing events

- An inline request is dispatched exactly like a multibulk request: `DataType = RespDataType.Array`,
  `ProtocolVersion = RESP2`, `ArrayReceived` (and therefore `RespInterface.ArrayReceived`, `ArrayHandler`, and
  `ArrayEventHandler`) is raised. `Value` is `object[]` of Latin1 strings, one per argument (same shape as a
  multibulk today), unless `DecodeValues` is false. `Arguments` holds the exact bytes. `IsInline` is true.
  `MessageBytes` holds the line's wire bytes including its line ending (ignored blank lines before it are not
  included). `MessageSize` is its length. `RawBytes` stays `null` as for arrays today.
- A host that handles arrays today (PepperX, Redish.Server, the samples) handles inline commands with no code
  change.
- Fix `DataReceived`: raise it once for every dispatched message, after the typed event, with the same event
  args. It is declared and documented as "Raised when any RESP data is received" but is never raised today
  (Appendix D item 1). Note the fix in the CHANGELOG, because a host that subscribed to both `DataReceived` and
  a typed event will start receiving both.
- Telemetry for inline requests: `redisresp.messages.received{resp_type=Array, resp_protocol=RESP2}` and the
  `resp.dispatch Array` span exactly as for a multibulk, plus Section 10.3's additions.

## 9. Requirement 7: tests

All tests live in `src/Test.Shared` as Touchstone descriptors (run by `Test.Automated`, `Test.Xunit`,
`Test.Nunit`), per `src/CLAUDE.md`.

### 9.1 Infrastructure

1. `Infrastructure/RedisReference.cs`: endpoint from environment variable `REDISRESP_TEST_REDIS`, default
   `127.0.0.1:6391`; `IsAvailable()` probes with a 2-second TCP connect, cached. Same shape as PepperX's
   `src/Test.Shared/RedisReference.cs`.
2. `docker/compose.test.yaml`: one service `redis` from image `redis:8.12.1`, port `6391:6379`, healthcheck
   `redis-cli ping`. Document `docker compose -f docker/compose.test.yaml up -d --wait` in `src/CLAUDE.md` and
   the README testing section.
3. `Infrastructure/CommandHost.cs`: a minimal host on a `ListenerHarness` (constructor takes a
   `RespListenerSettings`) that answers exactly like Redis for the commands the vectors use, writing
   synchronously from `ArrayReceived` using `e.Arguments`:
   - `PING` with no argument: `+PONG\r\n`. With one argument: that argument as a bulk string. More:
     `-ERR wrong number of arguments for 'ping' command\r\n`.
   - `ECHO` with one argument: the argument as a bulk string. Otherwise
     `-ERR wrong number of arguments for 'echo' command\r\n`.
   - Any other command: `-ERR unknown command '<name>'` then, only if there are arguments,
     `, with args beginning with: ` followed by `'<arg>' ` for each argument (note the space after each closing
     quote), then `\r\n`. Vectors only use short ASCII names and arguments (Redis truncates each to 128 bytes).
   - Command names are matched case-insensitively.
   It exposes the list of `RespDataReceivedEventArgs` and `RespProtocolErrorEventArgs` it saw.
4. A raw step runner (port PepperX's `RunStepAsync` and `ReadAsync` from the reference suite, Appendix C): opens a
   fresh `TcpClient` with `NoDelay`, sends each write (Latin1 bytes) with 40 ms between writes, reads until the
   expected byte count arrived and (if a close is expected) until the peer closes, then keeps listening 250 ms
   for extra bytes or an unexpected close, with a 15-second deadline. A read of 0 bytes or an `IOException` counts
   as closed. For steps that stay open it then sends `PING\r\n` and requires `+PONG\r\n`, proving the
   connection still works. It asserts the exact reply bytes and the open or closed state.
5. Every vector runs against Redis first (when `RedisReference.IsAvailable()`), then against the library's
   `CommandHost` in `Redis` framing mode. Redis disagreeing with the expected bytes fails the test (it means the
   vector is wrong). When Redis is not available, the library half still runs (do not skip the case).

### 9.2 Suite `RespInlineProtocolSuite` (Redis mode), modeled on PepperX T-INL-01..15

Use these ids and the exact vectors from PepperX's suite (Appendix C has the source; copy the vectors verbatim).

| Id | Name | Vectors |
|---|---|---|
| RRS-INL-01 | Simple inline commands, CRLF or bare LF | PepperX T-INL-01 |
| RRS-INL-02 | Empty and blank lines are ignored | T-INL-02 |
| RRS-INL-03 | Double quotes, escapes, `\xHH` | T-INL-03 |
| RRS-INL-04 | Single quotes | T-INL-04 |
| RRS-INL-05 | Unbalanced quotes: error and close | T-INL-05 |
| RRS-INL-06 | Inline and multibulk mixed in one pipeline | T-INL-06 |
| RRS-INL-07 | Requests split across writes | T-INL-07 |
| RRS-INL-08 | 64 KiB inline limit | T-INL-08, plus the 16 KiB-read boundary: `ECHO ` + 81000 `x` + CRLF in one write stays open with the 81000-byte bulk reply; `ECHO ` + 82000 `x` + CRLF gives too big inline request and close; 65536 bytes without a line end stays open with no reply (no PING probe) |
| RRS-INL-09 | Only the CR before LF is stripped | T-INL-09 |
| RRS-INL-10 | Not starting with `*` means inline, whatever the first byte | T-INL-10 |
| RRS-INL-11 | Malformed multibulk and bulk headers | T-INL-11, plus `*1\r\n:4\r\n` and `*1\r\n\r\n\r\n` from 4.6 |
| RRS-INL-12 | Multibulk leniencies | T-INL-12 |
| RRS-INL-13 | POST and Host: close without a reply | T-INL-13, plus `PING\r\n` then `*1\r\n$4\r\npost\r\n` |
| RRS-INL-14 | NUL before the line end leaves the request pending | T-INL-14 |
| RRS-INL-15 | Inline arguments carry exact bytes | Replaces PepperX's SET/GET/APPEND case (the library has no storage): `ECHO "a b\x00\xff\n"\r\n` must reply `$6\r\na b\0\xff\n\r\n` on both, and the library's `Arguments[1]` must equal bytes `61 20 62 00 FF 0A`, `IsInline` true, `Value[1]` equal to the Latin1 string of those bytes |

In addition to bytes on the wire, for every vector that dispatches, the library half asserts the
`Arguments` list of each dispatched request (write these expectations from Section 3.3), and for every vector
that errors, asserts exactly one `ProtocolError` with the right `Kind` and `Message`.

### 9.3 New library-only cases

| Id | Name | Checks |
|---|---|---|
| RRS-INL-16 | Every split point | For each "open" vector in 01 to 12, send it split into two writes at every byte offset (and once one byte per write): the dispatched `Arguments` sequence and reply bytes equal the single-write result. |
| RRS-INL-17 | Max bulk length | Settings `MaxBulkLength = 1048576`: `*1\r\n$1048577\r\n` gives invalid bulk length and close; `*1\r\n$1048576\r\n` + payload + CRLF dispatches. Then change `MaxBulkLength` on the live listener to 1024 and verify a new connection gets the new limit. Same with `MaxBulkLengthProvider`. |
| RRS-INL-18 | Max multibulk length | `MaxMultibulkLength = 3`: `*4\r\n` gives invalid multibulk length and close; `*3` dispatches. |
| RRS-INL-19 | Unauthenticated limits | `AuthenticationRequired = _ => true`: `*11\r\n` and `*2\r\n$16385\r\n` give the unauthenticated errors and close; `*10\r\n` and `$16384` are accepted. With the callback returning false, neither error occurs. Compare against Redis only if `REDISRESP_TEST_REDIS_AUTH` names a Redis started with `--requirepass`; otherwise use the bytes from Appendix B. |
| RRS-INL-20 | Host-handled protocol error keeps pipeline order | A host that subscribes to `ProtocolError`, sets `Handled = true`, and answers requests from a queue drained by a background task with a 50 ms delay per request. Send `PING\r\nPING\r\nPING\r\n*x\r\n`: reply is three `+PONG\r\n` then the invalid multibulk length error, then close (host calls `DisconnectClientByGuid`). |
| RRS-INL-21 | Default protocol error handling | No subscriber: `*x\r\n` gives the error reply and close; `ClientDisconnected` raised exactly once with reason `Protocol error`. |
| RRS-INL-22 | Handled but never closed | Subscriber sets `Handled` and does nothing; with `ProtocolErrorCloseTimeout = 500 ms` the connection closes after about 500 ms with no reply. |
| RRS-INL-23 | Bytes after the error are ignored | `*x\r\nPING\r\n` plus 1 MiB of garbage in later writes: exactly one error reply, no dispatch, close, no `ErrorOccurred`. |
| RRS-INL-24 | Security log rate limit | Two POST connections within one second: one `Warn` log line with the Redis text; two `ProtocolError` events with `Kind = SecurityWarning`. |
| RRS-INL-25 | DataReceived is raised | One inline and one multibulk request each raise `DataReceived` exactly once. |

### 9.4 `Typed` mode cases (`RespTypedFramingSuite`)

| Id | Checks |
|---|---|
| RRS-TYP-01 | `PING\r\n` dispatches `ArrayReceived` with `Arguments = [PING]`, `IsInline = true` (the stall is fixed without opting in). |
| RRS-TYP-02 | `+OK\r\n`, `:1\r\n`, `$3\r\nfoo\r\n`, `%1\r\n+a\r\n:1\r\n` raise the same typed events and values as today. |
| RRS-TYP-03 | `$abc\r\ndata\r\n` gives `-ERR Protocol error: invalid bulk length\r\n` and close (was a stall). |
| RRS-TYP-04 | `*abc\r\n` gives invalid multibulk length and close; `*1\r\n@x\r\n` gives `expected '$', got '@'` and close. |
| RRS-TYP-05 | `*2\r\n$4\r\nECHO\r\n:1\r\n` raises `ArrayReceived` with `Value = ["ECHO", 1L]` and `Arguments = null` (mixed types keep today's shape). |
| RRS-TYP-06 | `POST / HTTP/1.1\r\n` closes without a reply in `Typed` mode too; with `CloseOnCrossProtocolCommands = false` it dispatches. |

### 9.5 Telemetry cases (extend `RespTelemetrySuite`)

- Each protocol error kind increments `redisresp.parse.errors` once with its `error_type` (Section 10.3).
- Close reasons `protocol_error` and `security_warning` are recorded on `redisresp.connections.closed`.
- `redisresp.requests.inline` counts inline requests only.
- The `resp.dispatch` span of an inline request has `resp.inline = true`.

### 9.6 Existing cases to update

- `RespNegativeSuite.invalid-prefix-no-event`: `@invalid\r\n` is now an inline request in `Typed` mode. Rename to
  `invalid-prefix-is-inline` and assert one `ArrayReceived` with argument `@invalid`.
- `RespNegativeSuite.non-numeric-bulk-length-no-event`: still no data event, but now also assert the
  invalid bulk length reply and the close.
- `RespNegativeSuite.bad-input-does-not-crash-server`: keep; it still passes (the bad client gets an array event).
- `RespNegativeSuite.malformed-integer-no-event`: unchanged (`:notanumber` is still parsed and unhandled).
- `RespTelemetrySuite.unknown-prefix`: `?garbage` no longer fails. Replace it with a case that sends `*x\r\n`
  and asserts `parse.errors{error_type=invalid_multibulk_length} == 1`.
- `ClientConnectionSuite` or `RespListenerLifecycleSuite`: add an assertion that `ClientDisconnected` fires once
  for a server-side `DisconnectClientByGuid`.

## 10. Requirement 8: release 0.2.3

### 10.1 Version

`src/RedisRespServer/RedisRespServer.csproj`: `<Version>0.2.3</Version>`, and `PackageReleaseNotes`:
`Inline commands, Redis request framing mode, protocol errors with a ProtocolError event, bulk and multibulk limits, linear-time byte parser. See CHANGELOG.md.`

### 10.2 CHANGELOG.md

The file's newest entry is `v0.2.1`; 0.2.2 (commit 13db0f0, NuGet packaging: Source Link, copyright) has no
entry. Add both, newest first:

```
v0.2.3
- Inline commands: a request that does not start with a RESP type prefix (Typed framing) or with '*' (Redis
  framing) is parsed as an inline command with Redis 8.12.1's rules (quotes, escapes, LF or CRLF, empty lines
  ignored) and raised as ArrayReceived. Before, it stalled the connection forever.
- RespListenerSettings and RespFramingEnum. Framing = Redis frames requests exactly as Redis does: multibulk of
  bulk strings or inline. The default, Typed, keeps typed events for every RESP2 and RESP3 value.
- Protocol errors: malformed requests get Redis's exact "-ERR Protocol error: ..." reply after the earlier
  requests, and the connection is closed. New ProtocolError event (RespListener and RespInterface) lets a host
  that queues replies send the error in order (set Handled and call DisconnectClientByGuid).
- POST and Host: requests close the connection without a reply, as Redis does (cross-protocol scripting guard),
  with Redis's warning logged at most once a minute.
- Limits: MaxBulkLength (default 512 MiB, proto-max-bulk-len) or MaxBulkLengthProvider, MaxMultibulkLength,
  optional unauthenticated limits, and the 64 KiB inline and header line limits.
- Parser rewritten over bytes, incremental across reads. 20,000-argument request: 9.3 s before, <N> ms after;
  100,000 arguments: <N> ms.
- RespDataReceivedEventArgs: Arguments (exact bytes), IsInline, MessageSize; RawData is computed on demand.
- Fixed: DataReceived was never raised; it is now raised once per message after the typed event.
- Fixed: ClientDisconnected was raised twice when the server closed a connection.
- Telemetry: parse.errors error types per protocol error, close reasons protocol_error and security_warning,
  redisresp.requests.inline, span attribute resp.inline. unknown_prefix is no longer emitted.

v0.2.2
- NuGet packaging: Source Link (PublishRepositoryUrl, EmbedUntrackedSources, ContinuousIntegrationBuild on CI),
  copyright (c)2026.
```

### 10.3 TELEMETRY.md and `RespTelemetry`

New public constants in `RespTelemetry` (XML-documented):

| Constant | Value |
|---|---|
| `InlineRequests` | `redisresp.requests.inline` |
| `AttributeInline` | `resp.inline` |
| `CloseProtocolError` | `protocol_error` |
| `CloseSecurityWarning` | `security_warning` |
| `ErrorUnbalancedQuotes` | `unbalanced_quotes` |
| `ErrorInlineTooBig` | `inline_too_big` |
| `ErrorInvalidMultibulkLength` | `invalid_multibulk_length` |
| `ErrorUnauthenticatedMultibulkLength` | `unauthenticated_multibulk_length` |
| `ErrorExpectedBulk` | `expected_bulk` |
| `ErrorInvalidBulkLength` | `invalid_bulk_length` |
| `ErrorUnauthenticatedBulkLength` | `unauthenticated_bulk_length` |
| `ErrorMultibulkCountTooBig` | `mbulk_count_too_big` |
| `ErrorBulkCountTooBig` | `bulk_count_too_big` |

Keep `ErrorUnknownPrefix` (public API) with an XML note that it is no longer emitted since 0.2.3.

TELEMETRY.md, `RedisRespServer` library table:

- `redisresp.connections.closed`: add `protocol_error` and `security_warning` to the close reasons.
- `redisresp.parse.errors`: description becomes "Requests refused with a protocol error (each one closes its
  connection). `error_type`: `unbalanced_quotes`, `inline_too_big`, `invalid_multibulk_length`,
  `unauthenticated_multibulk_length`, `expected_bulk`, `invalid_bulk_length`, `unauthenticated_bulk_length`,
  `mbulk_count_too_big`, `bulk_count_too_big`." POST and Host: are counted by close reason
  `security_warning`, not here.
- New row: `redisresp.requests.inline` | `redisresp_requests_inline_total` | Counter | `{request}` | none |
  "Inline requests parsed (also counted in `redisresp.messages.received` as `Array`)."
- Span table, `resp.dispatch`: add attribute `resp.inline` (true for inline requests, absent otherwise).
- Logs: the security warning (Warn, rate-limited) and the per-connection protocol error (Debug).
- The Prometheus alert on `redisresp_parse_errors_total`: update its summary to "Clients are sending malformed
  RESP requests". Check `assets/grafana/redish-connections.json` and `redish-overview.json` parse-error panels
  still render (they group by `error_type`, so new values appear automatically; update any panel description
  that mentions `unknown_prefix`).

### 10.4 README.md

Add a section "Request framing and inline commands" after "Supported RESP Data Types", covering:

- The two framing modes, with a `RespListenerSettings` example for `Redis` mode.
- Inline commands are delivered as `ArrayReceived` with `IsInline` and `Arguments`.
- Protocol errors: the reply texts (link to this table or repeat Appendix A), the close, and the
  `ProtocolError` event with a short example of a host that queues replies (set `Handled`, enqueue `e.Reply`,
  then `DisconnectClientByGuid` after earlier replies), and the warning that hosts that reply asynchronously
  must use it to keep order.
- POST and Host: behavior.
- Limits and their defaults.
- Update "Testing and Validation": `redis-benchmark` (including `PING_INLINE`), `telnet`, and `nc` work.
- Update the feature list: "Redis request framing, inline commands, and Redis's protocol errors".

## 11. Requirement 9: how PepperX adopts 0.2.3

All paths are in `/Users/joelchristner/Code/PepperX`. Do this on a PepperX branch after 0.2.3 is published to
NuGet. Do not merge the held reference commit 7349fee (it replaced the library with PepperX's own
`RespTcpListener`); use it only as a source for the test suite and the queue marker.

1. Package: `src/PepperX.Server/PepperX.Server.csproj` `RedisRespServer` `0.2.2` to `0.2.3`. Update the
   dependency line in `CHANGELOG.md` that lists `RedisRespServer 0.2.2`.
2. `src/PepperX.Server/Api/Resp/RespProtocolHandler.cs`, `Start()`:
   - Construct the listener with settings:
     ```csharp
     _Listener = new RespListener(_RespSettings.Port, new RespListenerSettings
     {
         Framing = RespFramingEnum.Redis,
         MaxBulkLengthProvider = () => _Settings.Resp.MaxValueBytes,
         DecodeValues = false
     });
     ```
     `MaxValueBytes` is what `CONFIG SET proto-max-bulk-len` changes (`RespConfigCommands.cs`), so the provider
     makes the limit live. Leave `AuthenticationRequired` null: PepperX's RESP port has no password
     (`RespServerCommands.Auth`).
   - Set `_Listener.Logger` to forward `SeverityEnum.Warn` to `_Logging.Warn` and lower severities to
     `_Logging.Debug`, so the security warning reaches PepperX's log.
   - Subscribe to protocol errors and queue them behind earlier requests:
     ```csharp
     _Interface.ProtocolErrorAction = e =>
     {
         e.Handled = true;
         StartQueue(e.ClientGUID).Writer.TryWrite(new RespProtocolErrorRequest(e.Message, e.Reply));
     };
     ```
3. Add `src/PepperX.Server/Api/Resp/RespProtocolErrorRequest.cs` from commit 7349fee, extended with a
   `byte[] Reply` property (the library's bytes; empty for POST and Host:).
4. `Enqueue`: use `e.Arguments` when it is not null (exact bytes, no Latin1 round trip); keep `ExtractArgs` as
   the fallback. Use `e.MessageSize` instead of `e.MessageBytes.Length` for byte statistics.
5. `PumpAsync`: before executing, if the item is a `RespProtocolErrorRequest`:
   - If `Reply` is not empty: `_Statistics.RecordError("ERR " + Message)`, add `Reply.Length` to `state.BytesOut`
     and `_Statistics.RecordBytes(0, ...)`, write it with `state.Outbound.Write(Reply)` (attach the outbound
     first if needed, as the normal path does).
   - Await `state.Outbound.DrainAsync(TimeSpan.FromSeconds(5))`, then call `_Listener.DisconnectClientByGuid`,
     and return (the queue ends), the same way `CloseRequested` is handled today.
6. Tests: add `src/Test.Shared/Suites/RespInlineProtocolSuite.cs` from commit 7349fee unchanged (T-INL-01 to
   T-INL-15; they already run each step against the pinned Redis and PepperX), and register it in
   `src/Test.Shared/PepperXSuites.cs` as that commit does. Keep the `LibraryTelemetrySuite` `RedisRespServer`
   case (7349fee removed it because it dropped the library; adoption keeps the library) and extend it to send
   `*x\r\n` and assert `redisresp.parse.errors{error_type=invalid_multibulk_length}` is recorded.
7. Benchmark scripts: restore `PING_INLINE` as an ordinary test.
   - `tests/RedisBenchmark.sh`: remove the separate time-limited `ping_inline` run in `bench()` (the
     `INLINE_TIMEOUT` variable and the "does not answer inline commands" message) and put `ping_inline` first in
     `DEFAULT_RESP_TESTS`; update the comment above `DEFAULT_TESTS`.
   - `tests/RedisBenchmark.bat`: same in `:bench` (remove the `:limited 30 ... ping_inline` call and its
     message, add `ping_inline` to the 900-second run list), and update the comment block above `:bench`.
   - Run both against a Memory node and confirm `PING_INLINE` is reported and comparable to `PING_MBULK`
     (the reference implementation measured 42.6k rps unpipelined and 394k rps at `-P 16`, equal to
     `PING_MBULK`).
8. Remove workarounds and stale notes: the `CHANGELOG.md` "Known issues" entry "Inline commands ... are not
   supported; the node does not answer them" becomes a "Fixed" entry; update `RESP_API.md` to describe inline
   support and protocol errors (7349fee's `RESP_API.md` diff has suitable text); add the new library series to
   PepperX's `TELEMETRY.md` where it lists the RedisRespServer library series.
9. Run the PepperX suites (RespInlineProtocol on Durable and Memory with the pinned Redis up, the RESP parity
   suites, and `LibraryTelemetry`) and the benchmark scripts. Then the held worktree
   `.claude/worktrees/agent-a3c5247b5e409e706` and branch `worktree-agent-a3c5247b5e409e706` can be removed.

## Appendix A: Redis error strings (8.12.1)

Each reply is the text below prefixed with `-ERR ` and followed by `\r\n`, then the connection is closed.

| Text | When |
|---|---|
| `Protocol error: unbalanced quotes in request` | inline line fails `sdssplitargs` |
| `Protocol error: too big inline request` | inline, no `\n` and more than 65536 unconsumed bytes after a read |
| `Protocol error: invalid multibulk length` | count fails `string2ll` or exceeds `INT_MAX` |
| `Protocol error: unauthenticated multibulk length` | auth required and count above 10 |
| `Protocol error: expected '$', got 'C'` | element header does not start with `$` (CR or LF shown as space) |
| `Protocol error: invalid bulk length` | length fails `string2ll`, is negative, or exceeds `proto-max-bulk-len` |
| `Protocol error: unauthenticated bulk length` | auth required and length above 16384 |
| `Protocol error: too big mbulk count string` | no `\r` in the count line and more than 65536 unconsumed bytes |
| `Protocol error: too big bulk count string` | no `\r` in a bulk header and more than 65536 unconsumed bytes |

POST and Host: send nothing and close; the server logs the "Possible SECURITY ATTACK detected" text in 5.1.

## Appendix B: verification transcript against redis:8.12.1

Probed on 2026-12-06 with raw sockets against `redis:8.12.1` (the PepperX test container on port 6391, and a
throwaway container started with `--requirepass` and `--proto-max-bulk-len 1mb`). Each line: input, whether the
server closed the connection, reply bytes.

```
PING\r\n                                  open   +PONG\r\n
PING\n                                    open   +PONG\r\n
\r\n\n\r\nPING\r\n                        open   +PONG\r\n
ECHO "a\x41\n\t"\r\n                      open   $4\r\naA\n\t\r\n
ECHO 'it\'s'\r\n                          open   $4\r\nit's\r\n
ECHO "abc"d\r\n                           closed -ERR Protocol error: unbalanced quotes in request\r\n
ECHO "abc\r\n                             closed -ERR Protocol error: unbalanced quotes in request\r\n
PING\r\nECHO "x\r\nPING\r\n               closed +PONG\r\n-ERR Protocol error: unbalanced quotes in request\r\n
*1\r\n$4\r\nPING\r\n*x\r\n                closed +PONG\r\n-ERR Protocol error: invalid multibulk length\r\n
*1\r\n$4\r\nPING\r\n*3000000000\r\n       closed +PONG\r\n-ERR Protocol error: invalid multibulk length\r\n
*01\r\n... / * 1\r\n... / *1\n$4\r\n...   closed -ERR Protocol error: invalid multibulk length\r\n
*1\r\n:4\r\n                              closed -ERR Protocol error: expected '$', got ':'\r\n
*1\r\n\r\n\r\n                            closed -ERR Protocol error: expected '$', got ' '\r\n
*1\r\n$-1 / $abc / $+4 / $04 / $600000000 closed -ERR Protocol error: invalid bulk length\r\n
*0\r\n*-1\r\nPING\r\n                     open   +PONG\r\n
*-5\r\nPING\r\n                           open   +PONG\r\n
*1\r\n$4\r\nPINGxx                        open   +PONG\r\n
'*' + 70000 x '1'                         closed -ERR Protocol error: too big mbulk count string\r\n
'*1\r\n$' + 70000 x '1'                   closed -ERR Protocol error: too big bulk count string\r\n
4 writes of 20000 x 'A'                   closed -ERR Protocol error: too big inline request\r\n
65536 x 'A'                               open   (nothing)
ECHO + 65530/70000/81000 x 'x' + CRLF     open   the bulk reply
ECHO + 82000/100000 x 'x' + CRLF          closed -ERR Protocol error: too big inline request\r\n
+PING\r\n                                 open   -ERR unknown command '+PING'\r\n
$4\r\nPING\r\n                            open   -ERR unknown command '$4'\r\n+PONG\r\n
PING\r\n | POST / HTTP/1.1\r\n            closed +PONG\r\n
PING\r\nPOST / HTTP/1.1\r\n (one write)   closed (nothing)
PING\r\n | GET / HTTP/1.1\r\nHost: x\r\n  closed +PONG\r\n
PING\r\n | *1\r\n$4\r\npost\r\n           closed +PONG\r\n
PI\0NG\r\n                                open   (nothing)
ECHO "\xzz"\r\n                           open   $3\r\nxzz\r\n
ECHO a\tb\r\n                             open   -ERR wrong number of arguments for 'echo' command\r\n
ECHO a\vb\r\n                             open   $3\r\na\vb\r\n
requirepass: *11\r\n                      closed -ERR Protocol error: unauthenticated multibulk length\r\n
requirepass: *10\r\n                      open   (nothing)
requirepass: *2\r\n$16385\r\n             closed -ERR Protocol error: unauthenticated bulk length\r\n
requirepass: *2\r\n$16384\r\n             open   (nothing)
proto-max-bulk-len 1mb (after AUTH): $1048577 closed, $1048576 open
```

(`|` separates writes sent about 50 ms apart.)

## Appendix C: reference implementation in PepperX

Commit `7349fee` in `/Users/joelchristner/Code/PepperX` (branch `worktree-agent-a3c5247b5e409e706`, worktree
`/Users/joelchristner/Code/PepperX/.claude/worktrees/agent-a3c5247b5e409e706`). Read with:

```
git -C /Users/joelchristner/Code/PepperX show 7349fee:src/PepperX.Server/Api/Resp/RespRequestParser.cs
git -C /Users/joelchristner/Code/PepperX show 7349fee:src/Test.Shared/Suites/RespInlineProtocolSuite.cs
git -C /Users/joelchristner/Code/PepperX show 7349fee -- src/PepperX.Server/Api/Resp/RespProtocolHandler.cs
```

- `RespRequestParser` (516 lines): the `Redis`-mode parser this plan describes. `GetWriteMemory`/`Advance`/`Next`
  buffer API, `SplitInline` (sdssplitargs), `TryParseInteger` (string2ll), `IndexOfBeforeNul` (strchr
  semantics), `IsSecurityWarning`, `ReadChunkBytes = 16384`, `InlineMaxBytes = 65536`, buffer compaction and
  shrinking. It can be ported nearly as is for `Redis` mode; it lacks the `Typed` mode, the unauthenticated
  limits, `MaxMultibulkLength`, and big-argument direct reads.
- `RespInlineProtocolSuite`: T-INL-01 to T-INL-15, with the raw step runner (`RunStepAsync`, `ReadAsync`) and the
  exact vectors used in Section 9.2. It passed 15/15 against Redis 8.12.1 and PepperX on both of PepperX's
  storage modes.
- `RespProtocolErrorRequest` and the `PumpAsync` change: the host-side queue marker pattern Section 11 reuses.

## Appendix D: other defects found while reading the library

1. `RespListener.DataReceived` is never raised: `OnDataReceived` has no caller in `RespListener.cs`.
   `RespInterface.DataReceived`, `DataHandler`, and `DataEventHandler` therefore never fire. Fixed in Section 8.
2. `ClientDisconnected` is raised twice for a server-side close: `DisconnectClientByGuid` (and `Stop`) raise it,
   and `HandleClientAsync`'s `finally` raises it again unconditionally when the read loop ends. Protocol-error
   closes would hit this on every error. Fix: raise it only in `HandleClientAsync`'s `finally`, with the reason
   chosen there (the `finally` already knows whether the client was removed by the server), or guard with a
   per-connection flag.
3. Array element bytes are discarded: `TryParseRespMessageWithBytes` collects `elementBytes` for `*` and drops
   them, so hosts recover argument bytes by re-encoding Latin1 strings (PepperX's `ExtractArgs` does this).
   Addressed by `Arguments`.
4. The `Func<RespDataReceivedEventArgs, string>` handlers on `RespInterface` (for example `ArrayHandler`) are
   documented as returning a response but their return value is ignored. Not changed by this plan; consider
   documenting it.
5. `Redish.Server` handles requests in `async void` event handlers (`OnArrayReceived`), so its replies can be
   reordered relative to the read loop. It should subscribe to `ProtocolError` (or move to a per-connection
   queue) if exact error ordering matters there. Out of scope for 0.2.3.
6. CHANGELOG.md has no entry for 0.2.2 (Section 10.2 adds it).

## Appendix E: performance evidence from PepperX (M21, 2026-12-06)

PepperX's performance phase measured the cost of the current parser in a real host. These numbers are
the acceptance evidence for requirement 5 (section 7); PepperX rechecks them after adopting 0.2.3.

- **Allocation per request.** On PepperX's `get-set-small` workload (50 connections, one `SET` or `GET`
  per request), the whole server allocates about 2.8 KB per operation; about 2 KB of that is inside the
  library: a Latin-1 string per argument, the receive buffer turned back into a string on every socket
  read, and a `Substring` per message. PepperX's target is 256 B per operation for the whole server, so
  the library's share must fall to a small fraction of that (no per-read string, no per-argument string;
  argument bytes handed to the host as spans or pooled arrays).
- **Large values.** `set-large` (values of hundreds of KB) runs at 0.13 of Redis's throughput and
  allocates megabytes per operation, because each read re-scans and re-stringifies everything buffered
  so far: quadratic in the size of a partly received request. With incremental parsing a large bulk
  string must cost one copy of its bytes.
- **Pipelines.** With 16 requests pipelined per connection, p99 latency is 6.99 ms against a target in
  the low single milliseconds; the same buffering cost repeats for every message left in the buffer.
- **Many arguments.** Measured separately for this plan: 10,000 arguments take 1.1 s and 20,000 take
  9.3 s to parse (section 7).

Acceptance for 0.2.3, measured in the library's own benchmark (section 7, RRS-PERF cases) and confirmed
in PepperX: allocation per parsed request independent of how the bytes arrived (one read or many), a
1 MiB bulk string parsed with one copy, and parse time linear in the request size.
