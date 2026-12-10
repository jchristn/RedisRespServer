# RedisRespServer Improvements

An implementation brief for RedisRespServer (`~/Code/RedisRespServer`, NuGet `RedisRespServer`). It lists the changes
the library needs so that any RESP server built on it can be fast, Redis-faithful, and safe to expose. The findings
came from benchmarking and building PepperX (a Redis-compatible server) and its multi-tenant RESP proxy, which left
this library for an in-repo parser and listener. Each item gives the problem with evidence in the current code, the
proposed public API, behaviour, compatibility, tests, and acceptance criteria.

## Status

| | |
|---|---|
| Library version checked | 0.3.0 plus the refactor at HEAD `1c38078` ("no var, no tuples, no god files"; no behaviour change). Every "Problem" below was checked against that commit on 2026-12-10 by reading the code; nothing was built or run, because a build regenerates the tracked `src/RedisRespServer/RedisRespServer.xml` |
| Fixed upstream since the findings | None of items 1 to 8 and 10 to 13. Partly present: item 8 (enumeration and close by GUID already exist). Fixed: the missing CHANGELOG entry for 0.2.2 (BUG_FROM_PEPPERX.md Appendix D item 6) |
| Package version in PepperX | 0.3.0 |
| Still used by PepperX | `RedisResp.ProxyProtocolReader.ReadAsync` (PROXY v2 header) and `RedisResp.ProxyProtocolSettings.IsTrusted` (address and CIDR matching, also used for HTTP forwarded headers) |
| Replaced in PepperX by | `src/PepperX.Core/Resp/RespRequestParser.cs`, `RespRequestReader.cs`, `RespParseStatusEnum.cs` (shared with the proxy since PepperX P4), and `src/PepperX.Server/Api/Resp/RespConnectionListener.cs`, `RespConnection.cs` |
| Tests to port | PepperX `src/Test.Shared/Suites/RespWireSuite.cs` (16 cases, mapped per item below); the inline protocol vectors T-INL-01 to T-INL-15 (BUG_FROM_PEPPERX.md section 9.2); `RespReplyReaderSuite.cs` (9 cases) only if a reply reader is added (appendix A) |
| Companion document | `BUG_FROM_PEPPERX.md`: the exact-byte specification for items 4 and 5, referenced section by section (see "Relationship to BUG_FROM_PEPPERX.md") |
| Upstream work started | Yes: all items 1 to 8 and 10 to 13 implemented in 0.4.0 (2026-12-10). See "Implementation record" below |
| Plan status | Implemented and released as 0.4.0 on 2026-12-10, with the maintainer's approval (version 0.4.0, one release). Next: move PepperX back onto the library (BUG_FROM_PEPPERX.md section 11, with 0.4.0 in place of 0.2.3) |
| Kept current by | PepperX `WARDEN_PLAN.md`, decision D15 and item PF17: every horizontally applicable RESP finding is added here |

## How to use this plan

This document is written for an agent or developer who will implement it in this repository.

1. Read this file top to bottom, then the sections of `BUG_FROM_PEPPERX.md` that "Relationship to
   BUG_FROM_PEPPERX.md" marks as normative. Where the two disagree, this file wins.
2. Work in the order given in "Suggested order of work". Items are numbered for reference, not for order. Item
   numbers 1 to 9 are stable because other documents cite them.
3. One commit per item (or per step where a step groups items that share a rewrite). Each commit builds, passes the
   whole Touchstone suite (`dotnet run --project src/Test.Automated`), and updates `CHANGELOG.md`, the README, and
   `TELEMETRY.md` where it changes behaviour or telemetry.
4. Follow `src/CLAUDE.md` and the style of the existing library code: no `var`, no tuples, one public type per file,
   `#region` blocks, `_PascalCase` private fields, XML documentation on every public member, settings classes that
   validate in their setters and throw `ArgumentOutOfRangeException` or `ArgumentNullException`, enums named
   `...Enum`, and the `RespInterface` triple pattern (event, `...Action`, `...EventHandler`) for every new listener
   event.
5. Tests live in `src/Test.Shared` as Touchstone descriptors. Byte-exact protocol cases run against a pinned Redis
   first (BUG_FROM_PEPPERX.md section 9.1: `redis:8.12.1` on `127.0.0.1:6391`, environment variable
   `REDISRESP_TEST_REDIS`), then against the library, and the library half still runs when Redis is absent.
   Allocation cases run only in Release (a Debug build compiles async methods as classes, so every await allocates);
   they skip in Debug with a message.
6. Do not change `<Version>` in `src/RedisRespServer/RedisRespServer.csproj` until the maintainer approves the
   version note at the end.
7. Do not break existing public API. Where an item changes observable behaviour (a stall becomes a reply and a
   close, an event that never fired starts firing), the item says so and the CHANGELOG must say so.
8. When an item is done, tick it in the Status table, add a Log row, and note any departure from this brief in the
   item itself.

## Suggested order of work

| Step | Items | Why this order |
|---|---|---|
| 1 | 8 (defects part), 6 (socket options) | Small and independent. Later tests rely on `ClientDisconnected` firing once and on `TCP_NODELAY`. |
| 2 | 1, 2, 11 | One rewrite of the read loop: incremental byte parser, arguments as bytes, allocation-free waits. Design the loop to read from a `Stream` or a `Socket` so item 10 fits without another rewrite. |
| 3 | 3, then 5, then 4 | The batch event first, so protocol errors (item 4) can be delivered after the batch of earlier requests. Inline commands before protocol errors because they share the line rules. |
| 4 | 10 | TLS needs the new loop (step 2) and `ClientInfo.Stream` (item 8). |
| 5 | 8 (API part) | Connection metadata, filtered enumeration and close, close with a final reply. |
| 6 | 7, 12 | Write helper for large replies; pooled request view. Both are performance work on top of a correct core. |
| 7 | 13, release | Documentation, telemetry catalogue, CHANGELOG, version (after approval). |

## Relationship to BUG_FROM_PEPPERX.md

`BUG_FROM_PEPPERX.md` (2026-12-06) is a detailed plan for Redis-faithful framing, written against 0.2.2 for a 0.2.3
release that never shipped. Decision: **reference it section by section rather than copy it.** It holds every exact
reply byte, verified against Redis 8.12.1 (its Appendix B), and copying 500 lines of vectors would create two
copies to keep in step. This file is the single source of truth for scope, order, public API, and acceptance; the
sections marked normative below are the single source of truth for wire bytes. Where they disagree, this file wins,
and the overrides are listed here.

| BUG_FROM_PEPPERX.md section | Status | Used by |
|---|---|---|
| 0. Summary | Background; still accurate for 0.3.0 | 1, 4, 5 |
| 1. Current behavior (0.2.2) | Accurate in substance; line references moved (table below) | 1, 2, 4, 5 |
| 2.1 Two framing modes (`RespFramingEnum`) | Normative | 4, 5 |
| 2.2 `RespListenerSettings` | Normative, extended by items 4, 6, 10 (full class under item 4) | 4, 6, 10 |
| 2.3 `ProtocolError` event | Normative | 4 |
| 2.4 `RespDataReceivedEventArgs` additions | Normative | 2 |
| 2.5 Close reasons, single `ClientDisconnected` | Normative | 8 |
| 3. Inline commands | Normative | 5 |
| 4. Multibulk protocol errors and delivery | Normative, plus the `ValidateBulkTerminator` option (item 4) | 4 |
| 5. POST and Host: guard | Normative | 4 |
| 6. Limits | Normative; resolves the PF3 caveat (item 1) | 4 |
| 7.1 Parser requirements | Requirements 1 to 4 and 6 normative. Requirement 5's "shrink above 1 MiB" is replaced by item 6 (return buffers over 64 KiB when idle). The direct receive into the final array (item 1) is required, not optional | 1, 6 |
| 7.2 Performance targets RRS-PERF-01 to 05 | Normative acceptance | 1 |
| 8. Delivery through existing events | Normative, including the `DataReceived` fix | 2, 8 |
| 9. Tests | Normative; this file adds the RespWireSuite ports and the cases of items 3, 6 to 8, 10 to 12 | all |
| 10. Release 0.2.3 | Superseded by the version note at the end. 10.2's CHANGELOG text is a usable draft (its v0.2.2 entry is already in CHANGELOG.md); 10.3 (telemetry) and 10.4 (README) stay normative and are extended by items 10 and 13 | 13 |
| 11. How PepperX adopts 0.2.3 | Obsolete for the library implementer. PepperX left the package; PepperX's PF17.3 decides any return | none |
| Appendix A (error strings), B (Redis transcript) | Normative | 4, 5 |
| Appendix C (reference implementation, commit `7349fee`) | Reference only. That commit is no longer on any PepperX branch; read it while it still exists (`git -C ~/Code/PepperX show 7349fee:<path>`), otherwise the vectors in sections 3.3, 4.6 and Appendix B are enough | 4, 5 |
| Appendix D (other defects) | D1 and D2 still open (item 8); D3 is item 2; D4 is item 13; D5 (Redish.Server's `async void` handlers) stays out of scope; D6 fixed upstream | 2, 8, 13 |
| Appendix E (performance evidence) | Evidence for item 1 | 1 |

Line references in section 1, mapped to HEAD `1c38078` (the refactor moved parsing into `RespParser.cs`):

| BUG section | Then | Now |
|---|---|---|
| 1.1 `HandleClientAsync` | `RespListener.cs` | `RespListener.cs:546-648`: 4096-byte buffer at 548, `StringBuilder` at 549, `List<byte>` at 550, byte-by-byte append at 583-586, Latin-1 decode at 590, `unknown_prefix` once per connection at 594-600 |
| 1.2 `ProcessRespData` | `RespListener.cs` | `RespListener.cs:650-695`: `ToString()` at 652, `Substring` per message at 659, stall decision at 665, byte-by-byte message copy at 670-677, `Remove`/`RemoveRange` at 687-691 |
| 1.3 `TryParseRespMessageWithBytes`, `IsRespPrefix` | `RespListener.cs` | `RespParser.cs:68-325` and `RespParser.cs:37-59`; `IndexOf("\r\n")` at 73, `int.TryParse` at 92 and 117, `Substring` per array element at 131, element bytes collected and dropped at 125, 137, 143, unknown prefix returns `null` at 322 |
| 1.3 unused `TryParseRespMessage` | `RespListener.cs` | `RespParser.cs:332-396`, still called only by itself |
| 1.5 Dispatch | `RespListener.cs` | `RespListener.cs:697-879` |
| Appendix D1 `DataReceived` never raised | `RespListener.cs` | `OnDataReceived` at `RespListener.cs:433` has no caller; `RespInterface.cs:577` subscribes to an event that never fires |
| Appendix D2 double `ClientDisconnected` | `RespListener.cs` | Raised at `RespListener.cs:220-225` (`DisconnectClientByGuid`) and 313-318 (`Stop`), then again at 641-646 (`finally`) |

Where PepperX's current parser departs from Redis. PepperX's `RespWireSuite` encodes these; when porting its cases,
expect Redis's result by default and PepperX's only with the noted setting:

| Input | Redis 8.12.1 (BUG Appendix B) | PepperX today | Library default | Opt-in |
|---|---|---|---|---|
| `*1\r\n$4\r\nPINGxx` | `+PONG`, open (the two bytes after a bulk are skipped unchecked) | invalid bulk length | Redis | `ValidateBulkTerminator = true` gives PepperX's error |
| `*2000000\r\n` | accepted (limit is `INT_MAX`) | invalid multibulk length (1,048,576 cap) | Redis | `MaxMultibulkLength = 1048576` |
| `*1\r\n$4\n` with nothing after | waits for `\r` (error only past 64 KiB) | invalid bulk length | Redis | `ValidateBulkTerminator = true` also rejects a bare LF in a header line |

## Evidence

The fair S1 benchmark (4 cores each, Redis 8.12.1, both in containers on one Docker network):

| Workload | PepperX on RedisRespServer 0.3.0 | PepperX on the in-repo listener | Redis |
|---|---:|---:|---:|
| `set-large` (64 KiB SET) | 584 ops/s (0.007x) | 98.6k ops/s (1.18x) | 84k ops/s |
| `pipeline-16` | 211k ops/s (0.09x) | 1.75M ops/s (0.73x) | 2.39M ops/s |
| `get-set-small` | 145k ops/s (0.61x) | 316k ops/s (1.28x) | 247k ops/s |
| `incr-hot-key` | 191k ops/s (0.72x) | 277k ops/s (1.05x) | 265k ops/s |

A full survey on 0.3.0 also stalled loading 200-command `HSET` pipelines.

Later evidence, cited in the items:

- 1 MiB values (PF3): receiving each bulk string straight into its final array and letting the host keep it moved
  `value-size-1m` from 0.58x to 1.91x of Redis locally, and to 1.92x (p99 14.2 ms) in Docker S1 on 2026-12-10 with
  the host's LOH threshold at 1.0625 MiB (items 1, 13).
- Async waits: Switchboard 7.2.2 measured 184 bytes per waiting socket read and 176 per waiting write before
  pooled async method builders, 0 after (item 11).
- Per-command arguments: PepperX's parser allocates about 150 bytes for a `GET` and 210 for a `SET` in its
  `List<byte[]>`; the rest of its proxy's hot path allocates nothing per command (item 12).

## Items

Priorities: critical, high, medium, low. "Problem" cites HEAD `1c38078`.

| # | Item | Priority | Upstream status |
|---|---|---|---|
| 1 | Incremental byte parser, direct receive of large bulk strings | critical | Open |
| 2 | Arguments as bytes | high | Open |
| 3 | Batch-end event | high | Open |
| 4 | Protocol errors, limits, and the POST/Host: guard, as Redis does them | medium | Open |
| 5 | Inline commands | medium | Open |
| 6 | Buffer and socket handling | medium | Open |
| 7 | Write helper for large replies | medium | Open |
| 8 | Connection API and lifecycle defects | medium (was low) | Partly present (enumeration, find, close by GUID) |
| 9 | Keep: PROXY v2, telemetry names | none | Present |
| 10 | TLS on RESP listeners | medium | Open (new) |
| 11 | Allocation-free async waits | medium | Open (new) |
| 12 | Pooled request view, no per-command argument allocation | low | Open (new) |
| 13 | Documentation: client compatibility and host tuning | low | Open (new) |

### 1. Parse bytes incrementally; do not decode the buffer to a string (critical)

**Problem.** `HandleClientAsync` reads 4096 bytes at a time (`RespListener.cs:548`, 577), appends every byte to a
`List<byte>` one at a time (583-586), and appends a Latin-1 string of the read to a `StringBuilder` (590-591).
`ProcessRespData` turns the whole pending buffer into a new string after every read (652) and takes a `Substring`
per message (659). `RespParser.TryParseRespMessageWithBytes` is stateless (`RespParser.cs:9-11`) and takes a
`Substring` of the rest of the buffer for every array element (131). Cost grows quadratically with value size and
pipeline depth, and an incomplete request is re-parsed from its first byte after every read. Measured on 0.2.2 (same
code): 10,000 arguments in one request took 1.1 s and 20,000 took 9.3 s (BUG_FROM_PEPPERX.md section 1.4);
`set-large` ran at 0.007x of Redis (Evidence).

A stateless parser that grows the buffer to a bulk string's declared length still receives every large value into a
buffer as large as the value and copies it once more before the host sees it (PepperX PF3).

**Proposed API.** The parser can stay internal. Making it public is optional and helps proxies, which need to frame
requests without a listener (PepperX's proxy reuses its parser this way). If public:

```csharp
namespace RedisResp
{
    public enum RespParseStatusEnum
    {
        Complete = 0,
        Incomplete = 1,
        Error = 2
    }

    public sealed class RespRequestReader
    {
        public RespRequestReader(RespListenerSettings settings);

        public RespParseStatusEnum TryRead(ReadOnlySpan<byte> buffer, out List<byte[]> arguments, out int consumed, out RespProtocolErrorEnum error);

        public bool InRequest { get; }
        public long RequestBytes { get; }
        public bool IsInline { get; }
        public bool HasPendingBulk { get; }
        public Memory<byte> PendingBulk { get; }
        public void AdvanceBulk(int count);
        public bool PendingBulkIsOwned { get; }
        public void Reset();
    }
}
```

`RespProtocolErrorEnum` is BUG_FROM_PEPPERX.md section 2.3's enum (item 4). Item 12 adds a pooled alternative to the
`List<byte[]>` output.

**Behaviour and edge cases.**

- Keep a request's parse state between reads: remaining element count, current bulk length or "header pending", the
  arguments parsed so far, and the scan offset of an inline line. A read that completes element K resumes at K.
- When a bulk string's length line arrives (and passes item 4's limits), allocate its array once at the declared
  length with `GC.AllocateUninitializedArray<byte>` (zero length: `Array.Empty<byte>()`), copy in what is already
  buffered, and expose the rest as `PendingBulk`. When the receive buffer is empty and 8 KiB or more of the bulk is
  pending, the read loop receives straight into `PendingBulk` and calls `AdvanceBulk`. The trailing CRLF and the
  next requests arrive through the normal buffer.
- Below 8 KiB pending, read into the receive buffer as usual (many small reads into a large array cost more than
  one copy).
- Line ends, integer rules (`string2ll`), and errors follow BUG_FROM_PEPPERX.md sections 3 and 4.
- Allocating at the declared length lets a client make the server allocate up to the maximum bulk length before
  sending any payload. Item 4's `MaxBulkLength` and the unauthenticated limit (16384 bytes before AUTH,
  BUG_FROM_PEPPERX.md section 6.3) bound this; document it.
- Delete `StringBuilder dataBuffer`, `List<byte> rawByteBuffer`, `TryParseRespMessageWithBytes`, and the unused
  `TryParseRespMessage`. `RespParseResult` stays if `Typed` framing still needs it for non-request values.
- Typed framing (`RespFramingEnum.Typed`) keeps parsing every RESP2 and RESP3 type on the same incremental parser
  (BUG_FROM_PEPPERX.md section 2.1).

**Backward compatibility.** No public API removed. Typed events keep their `Value` shapes. Behaviour changes only
where the old parser stalled.

**Tests to add.**

- BUG_FROM_PEPPERX.md section 7.2, RRS-PERF-01 to 05 (`StressSuite`).
- Ports from PepperX `RespWireSuite`: `ParseMultiBulk`, `ParseBinary`, `ParseEveryPrefix` (every strict prefix of a
  request is `Incomplete`), `ReaderSplitReads` (same requests however the bytes are split, directly received or
  buffered), `ReaderBoundaries` (bulk strings at and around the receive buffer size, the 8 KiB direct-read threshold,
  and 1 MiB), `LargeValueSplit` (4 MiB value in small writes arrives intact), `LargeValuesPipelined` (values around
  1 MiB pipelined in one write and in uneven writes, through a small SET/GET host in the test).
- Allocation (Release): a 1 MiB bulk argument allocates one array of its size plus a bounded constant, whether it
  arrives in one write or in 1,000-byte writes.

**Acceptance criteria.** RRS-PERF-01 to 05 pass. A 1 MiB bulk string is copied at most once (zero times when received
directly). Allocation per parsed request does not depend on how the bytes were split. Parse time is linear in the
request size.

**PepperX reference:** `src/PepperX.Core/Resp/RespRequestReader.cs` (`TryRead`, `PendingBulk`, `AdvanceBulk`,
`GC.AllocateUninitializedArray` at 223), `src/PepperX.Core/Resp/RespRequestParser.cs` (`TryParse`, line 39), and the
read loop in `src/PepperX.Server/Api/Resp/RespConnectionListener.cs:241-347` (direct receive at 305-313).

### 2. Deliver arguments as bytes (high)

**Problem.** Arguments of an array arrive as Latin-1 strings in `object[] Value`. The parser collects each element's
bytes (`RespParser.cs:125`, 137) and then drops them (143), so `RawBytes` is `null` for arrays
(`RespDataReceivedEventArgs.cs:56` documents it as bulk-string only). Hosts re-encode each argument to `byte[]`: an
extra copy and allocation per argument, and a Latin-1 round trip for binary values. In PepperX's `get-set-small`
workload, about 2 KB of the 2.8 KB allocated per operation was inside the library (BUG_FROM_PEPPERX.md Appendix E).

Proxies also need the request's wire bytes without a copy, to forward them unchanged (PepperX's proxy forwards a
`ReadOnlyMemory<byte>` slice of its receive buffer per request). Today `MessageBytes` is a byte-by-byte copy
(`RespListener.cs:670-677`).

**Proposed API.** BUG_FROM_PEPPERX.md section 2.4, unchanged:

```csharp
public class RespDataReceivedEventArgs : EventArgs
{
    // existing members unchanged
    public IReadOnlyList<byte[]> Arguments { get; set; }
    public bool IsInline { get; set; }
    public long MessageSize { get; set; }
    // RawData becomes lazily computed from MessageBytes
}
```

and the `DecodeValues` and `RetainMessageBytes` settings (section 2.2). The zero-copy wire slice is item 12's
`RespRequest.Wire`.

**Behaviour and edge cases.** As BUG_FROM_PEPPERX.md sections 2.4 and 8. `Arguments` holds the arrays the parser
allocated, so a host may keep them; when item 1 received a bulk directly, that array is the argument itself. Hosts
must not assume `Arguments` arrays are copies of anything else.

**Backward compatibility.** Additive. `DecodeValues` and `RetainMessageBytes` default to today's behaviour.

**Tests to add.** RRS-INL-15 (BUG section 9.2); `Arguments` assertions on every dispatching vector (section 9.2);
port PepperX `TakeOwnedArguments` as "an argument array handed to the host is the parsed array, not a copy".

**Acceptance criteria.** With `DecodeValues = false` and `RetainMessageBytes = false`, a pipelined `GET k` allocates
in the library no more than the argument list and its arrays (about 150 bytes, Release). Binary arguments arrive
byte-exact.

**PepperX reference:** `Request(conn, args, size)` in `RespConnectionListener.cs:38`.

### 3. A batch-end event (high)

**Problem.** The library raises one event per request (`ProcessRespData` loop, `RespListener.cs:657-682`) and
nothing marks the end of a read. A host that replies per event writes one socket send per request, so a pipeline of
16 pays 16 sends. `pipeline-16` ran at 0.09x of Redis on 0.3.0 and 0.73x on PepperX's listener with one flush per
read (Evidence).

**Proposed API.**

```csharp
public class RespRequestsParsedEventArgs : EventArgs
{
    public Guid ClientGUID { get; set; }
    public int Count { get; set; }
    public long Bytes { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

// RespListener
public event EventHandler<RespRequestsParsedEventArgs> RequestsParsed;
protected virtual void OnRequestsParsed(RespRequestsParsedEventArgs e);

// RespInterface (triple pattern)
public event EventHandler<RespRequestsParsedEventArgs> RequestsParsed;
public Action<RespRequestsParsedEventArgs> RequestsParsedAction { get; set; }
public EventHandler<RespRequestsParsedEventArgs> RequestsParsedEventHandler { get; set; }
```

**Behaviour and edge cases.**

- Raised on the connection's read loop after the last request event of one read, before the next socket read, only
  when at least one request was dispatched. `Count` is the number of requests, `Bytes` their wire size.
- Ignored requests (`*0`, `*-1`, blank inline lines) do not count.
- On a protocol error, raised for the requests before the error, then `ProtocolError` (item 4).
- A request completed by a direct receive (item 1) ends its own batch.
- The library does not await handlers. A host that runs the batch inline and has a command that must wait continues
  it asynchronously and keeps reply order itself.
- Exceptions in a handler are caught and raised as `ErrorOccurred`, as dispatch does today.

**Backward compatibility.** Additive.

**Tests to add.** Port PepperX `DeepPipeline` (10,000 pipelined commands in one write are answered in order) with a
host that buffers replies per batch and flushes on `RequestsParsed`; a case that counts `RequestsParsed` events for
one write of 16 requests (exactly one) and for 16 writes 50 ms apart (16); a split-write case where one request spans
two reads (one event, after it completes).

**Acceptance criteria.** The `DeepPipeline` port passes; a 16-deep pipeline costs one host flush per read.

**PepperX reference:** `RequestsParsed` in `RespConnectionListener.cs:44`, raised at 269 and 290; `RespCommandQueue.cs` runs the
batch inline on the read loop.

### 4. Protocol errors, limits, and the POST/Host: guard, as Redis does them (medium)

**Problem.** `TryParseRespMessageWithBytes` returns `null` both for "incomplete" and "cannot parse"
(`RespParser.cs:92`, 117, 322), so `$abc\r\n`, `*abc\r\n`, and `*1\r\n@x\r\n` stall the connection forever. A bad
first byte is counted once as `unknown_prefix` (`RespListener.cs:594-600`) and the bytes are never discarded, replied
to, or closed. There is no bulk length, multibulk count, or line length limit, so a client can make the server buffer
without bound. `POST` and `Host:` are dispatched like any command.

**Specification.** BUG_FROM_PEPPERX.md sections 2.2, 2.3, 4, 5, 6, Appendix A and B are normative: exact error
texts, `string2ll` rules, the 64 KiB line checks after each 16 KiB read, the `ProtocolError` event with `Handled`,
delivery order (earlier replies, then the error, then close), the graceful close (keep reading and discarding until
the peer closes, so the reply is not lost to a TCP reset), the unauthenticated limits, and the cross-protocol guard.

**Proposed API.** The settings class from BUG_FROM_PEPPERX.md section 2.2, with this brief's additions (items 4, 6,
10) in one place:

```csharp
public class RespListenerSettings
{
    // BUG_FROM_PEPPERX.md section 2.2
    public RespFramingEnum Framing { get; set; } = RespFramingEnum.Typed;
    public long MaxBulkLength { get; set; } = 536870912;
    public Func<long> MaxBulkLengthProvider { get; set; } = null;
    public int MaxMultibulkLength { get; set; } = int.MaxValue;
    public Func<Guid, bool> AuthenticationRequired { get; set; } = null;
    public bool CloseOnCrossProtocolCommands { get; set; } = true;
    public TimeSpan ProtocolErrorCloseTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public bool DecodeValues { get; set; } = true;
    public bool RetainMessageBytes { get; set; } = true;

    // Item 4
    public bool ValidateBulkTerminator { get; set; } = false;

    // Item 6
    public IPAddress ListenAddress { get; set; } = IPAddress.Any;
    public int ListenBacklog { get; set; } = 512;
    public bool NoDelay { get; set; } = true;

    // Item 10
    public RespTlsSettings Tls { get; set; } = new RespTlsSettings();
}

// RespListener
public RespListener(int port, RespListenerSettings settings);
public RespListenerSettings Settings { get; }
public const int InlineMaxBytes = 65536;
public const int ReadChunkBytes = 16384;
public event EventHandler<RespProtocolErrorEventArgs> ProtocolError;
```

`RespProtocolErrorEnum` and `RespProtocolErrorEventArgs` exactly as BUG_FROM_PEPPERX.md section 2.3.

**Behaviour and edge cases (beyond the BUG document).**

- `ValidateBulkTerminator` (default false, Redis's behaviour): when true, the two bytes after a bulk payload must be
  CRLF and header lines must end in CRLF, otherwise `Protocol error: invalid bulk length`. This is the stricter
  framing PepperX uses; it suits proxies that must not forward misframed bytes.
- Hosts that reply asynchronously must subscribe to `ProtocolError` and set `Handled`, then send `Reply` after their
  queued replies and call `DisconnectClientByGuid`; otherwise the library writes the reply itself (BUG section 4.4
  step 6). With TLS (item 10) the library writes through `ClientInfo.Stream`.
- `RequestsParsed` (item 3) for the earlier requests is raised before `ProtocolError`.

**Backward compatibility.** Behaviour change, by design: inputs that stalled forever now get a reply and a close.
Existing tests that assert a stall change as listed in BUG_FROM_PEPPERX.md section 9.6. `RespTelemetry.ErrorUnknownPrefix`
stays public with a note that it is no longer emitted.

**Tests to add.** BUG_FROM_PEPPERX.md sections 9.2 (RRS-INL-11, 12, 13), 9.3 (RRS-INL-17 to 24), 9.4 (RRS-TYP-03,
04, 06), 9.5. Ports from PepperX `RespWireSuite`: `ParseErrors` and `ReaderMalformed` (whole and split; expect Redis
results by default and PepperX's with `ValidateBulkTerminator = true` and `MaxMultibulkLength = 1048576`, per the
divergence table), `ProtocolErrorCloses` (`*1\r\n$4\r\nPING\r\n*1\r\n$x\r\n` gives
`+PONG\r\n-ERR Protocol error: invalid bulk length\r\n` and a close; other connections unaffected),
`LargeValueBadTerminator` (a 1 MiB `SET` whose last terminator byte is wrong: by default `+PONG\r\n+OK\r\n` and
open, as Redis; with `ValidateBulkTerminator = true`, `+PONG\r\n` then the error and a close, nothing stored).

**Acceptance criteria.** Every vector in BUG_FROM_PEPPERX.md section 4.6, 5.3 (except the one it marks unsuitable),
and 6 gives Redis's bytes and open or closed state, on both Redis and the library. No input stalls a connection.

**PepperX reference:** `ProtocolError(conn, message)` and the default reply in `RespConnectionListener.cs:264-281`;
error texts in `src/PepperX.Core/Resp/RespRequestParser.cs`.

### 5. Inline commands (medium)

**Problem.** `IsRespPrefix` (`RespParser.cs:37-59`) accepts only RESP type bytes, and any other first byte returns
`null` (`RespParser.cs:322`). `PING\r\n` from `telnet`, `nc`, health checks, or `redis-benchmark -t ping_inline`
therefore stalls the connection, and every later request on it.

**Specification.** BUG_FROM_PEPPERX.md section 3 (line finding with `strchr` semantics, `sdssplitargs` quoting, the
results table in 3.3, the 64 KiB rule in 3.6) and section 8 (delivery as `ArrayReceived` with `IsInline`).

**Proposed API.** None beyond items 2 and 4 (`IsInline`, `Framing`).

**Backward compatibility.** In `Typed` framing a non-prefix first byte now starts an inline command instead of
stalling. `RespNegativeSuite.invalid-prefix-no-event` changes as BUG section 9.6 says.

**Tests to add.** BUG_FROM_PEPPERX.md sections 9.2 (RRS-INL-01 to 10, 14, 15), 9.3 (RRS-INL-16 every split point,
RRS-INL-25), 9.4 (RRS-TYP-01, 02, 05). Ports from PepperX `RespWireSuite`: `ParseInline`, `InlineOverTheWire`.

**Acceptance criteria.** `redis-benchmark -t ping_inline` reports results comparable to `ping_mbulk` against a
sample host; every vector in BUG section 3.3 matches Redis.

**PepperX reference:** `RespRequestParser.SplitArgs` (`src/PepperX.Core/Resp/RespRequestParser.cs:217`).

### 6. Buffer and socket handling (medium)

**Problem.** The receive buffer is a fixed 4096-byte array per connection (`RespListener.cs:548`), with the byte
lists of item 1 behind it. Accepted sockets never set `TCP_NODELAY` (no `NoDelay` anywhere in the library), so a
reply written in two sends can wait for Nagle and delayed ACK. `TcpListener.Start()` uses the default backlog
(`RespListener.cs:283`). The listener always binds `IPAddress.Any` (`RespListener.cs:265`), so a server cannot
listen only on `127.0.0.1` or on IPv6.

**Proposed API.** `ListenAddress`, `ListenBacklog`, `NoDelay` on `RespListenerSettings` (item 4's class). Constants
`ReadChunkBytes = 16384` (BUG section 2.2) and an internal retained-buffer size of 64 KiB.

**Behaviour and edge cases.**

- Rent the receive buffer from `ArrayPool<byte>.Shared` (16 KiB). Slide unconsumed bytes to the front when space is
  needed; grow by doubling only when the buffer is full of unconsumed bytes (with item 1, only a header line or an
  inline line can be pending, each bounded by 64 KiB).
- When the buffer drains, return a buffer larger than 64 KiB to the pool and rent a 16 KiB one, so an idle
  connection does not hold a large request's buffer.
- Set `NoDelay` on every accepted socket before the PROXY header is read.
- `ListenAddress` accepts `IPAddress.IPv6Any` with dual mode where the OS supports it.

**Backward compatibility.** Defaults keep `IPAddress.Any`; `NoDelay = true` and backlog 512 change only latency and
burst acceptance.

**Tests to add.** A connection's `TcpClient.NoDelay` is true; a listener bound to `127.0.0.1` refuses a connection to
another local address where the machine has one (skip otherwise); 512 simultaneous connects all succeed; after one
4 MiB request and 100 ms idle, the connection's buffer is back to 16 KiB (internal counter or telemetry gauge).

**Acceptance criteria.** As the tests; no regression in RRS-PERF cases.

**PepperX reference:** `RespConnectionListener.cs:60-65` (buffer sizes), 102 (`Start(512)`), 187 (`NoDelay`),
286-299 and 318-333 (compaction, growth, and return when idle).

### 7. A write path for large replies (medium)

**Problem.** The library has no write path. Hosts write to `ClientInfo.TcpClient.GetStream()` (README "Sending
Responses to Clients"), usually by building a whole reply, so a large bulk reply is copied into a reply buffer before
it is sent. PepperX measured that sending bulk replies of 64 KiB and over straight from the stored bytes is worth
it: with 256 KiB values, 0.35x to 0.42x of Redis before; with 1 MiB values, 0.65x to 0.78x before. At 16 KiB the
extra send cost more than the copy, so the threshold is 64 KiB.

**Proposed API.** An optional helper, so hosts do not each write one:

```csharp
public sealed class RespReplyBuffer : IDisposable
{
    public const int DirectWriteThreshold = 65536;

    public RespReplyBuffer(int initialCapacity = 16384);

    public int Length { get; }
    public void AppendSimpleString(string value);
    public void AppendError(string message);
    public void AppendInteger(long value);
    public void AppendBulk(ReadOnlySpan<byte> value);
    public void AppendNullBulk();
    public void AppendArrayHeader(int count);
    public void AppendRaw(ReadOnlySpan<byte> bytes);
    public void Clear();

    public ValueTask FlushAsync(Stream stream, CancellationToken token = default);
    public ValueTask WriteBulkAsync(Stream stream, ReadOnlyMemory<byte> value, CancellationToken token = default);

    public void Dispose();
}
```

**Behaviour and edge cases.**

- The buffer is rented from `ArrayPool<byte>.Shared` and returned on `Dispose`; it shrinks back after a flush larger
  than 64 KiB, like item 6.
- `WriteBulkAsync` below the threshold appends. At or above it, it appends the `$<len>\r\n` header, flushes the
  buffer, writes `value` to the stream directly, and appends the CRLF for the next flush.
- The payload must not change until the returned `ValueTask` completes. A host whose stored value can be changed in
  place (`SETRANGE`, `APPEND`) by another thread during the send must pass a copy, or hold its lock across the call.
  A host that queues output instead of awaiting the send must copy, never queue a reference.
- Write to `ClientInfo.Stream` (item 8), not `TcpClient.GetStream()`, so TLS connections work (item 10).
- Not thread-safe; one per connection.

**Backward compatibility.** Additive; hosts may keep writing their own way.

**Tests to add.** Reply bytes for every `Append` method; `WriteBulkAsync` at 65535, 65536, and 1 MiB produces
byte-identical output to `AppendBulk` plus `FlushAsync`; a 1 MiB reply over a socket with a 4 KiB send buffer arrives
intact; allocation (Release): `WriteBulkAsync` of a 1 MiB value allocates no payload-sized array.

**Acceptance criteria.** A sample host using the helper serves 256 KiB and 1 MiB `GET`s with no payload copy.

**PepperX reference:** `src/PepperX.Server/Api/Resp/RespOutbound.cs` and `RespReplyWriter.cs`.

### 8. Connection API and lifecycle defects (medium, was low)

**Problem.** Partly present upstream: `RetrieveClients()` (`RespListener.cs:156-162`), `RetrieveClientByGuid`
(172-179), and `DisconnectClientByGuid` (191-228) exist. Missing or wrong:

- `ClientDisconnected` fires twice for a server-side close: from `DisconnectClientByGuid` (220-225) or `Stop`
  (313-318), and again from the read loop's `finally` (641-646). The `finally` always reports
  `Reason = "Client disconnected"` (645), even when the server closed it.
- `Stop` raises `ClientDisconnected` while holding `_ClientsLock` (308-321); a handler that waits on another thread
  that calls `RetrieveClients` deadlocks.
- `DataReceived` is never raised: `OnDataReceived` (`RespListener.cs:433`) has no caller, so
  `RespInterface.DataReceived`, `DataHandler`, and `DataEventHandler` never fire.
- `ClientInfo` (`ClientInfo.cs:15-73`) has no local endpoint, no completion signal, no way for a host to tag a
  connection, and only `TcpClient` to write to, which is wrong under TLS (item 10).
- A host that must drop every open connection of one principal or tenant when its credential is revoked has to keep
  its own index of connections with its own tags, and has no library call that sends a final error reply and then
  closes. PepperX's proxy keeps its own session table with the tenant of each session, rechecks every session of a
  tenant when its authorization version changes, and closes with an error reply flushed under a 2-second limit.

**Proposed API.**

```csharp
public class ClientInfo
{
    // existing members unchanged
    public IPEndPoint LocalEndPoint { get; set; }
    public Stream Stream { get; }
    public bool IsTls { get; }
    public Task Closed { get; }
    public ConcurrentDictionary<string, object> Metadata { get; }
}

public class RespListener
{
    public ClientInfo[] RetrieveClients(Func<ClientInfo, bool> predicate);
    public int DisconnectClients(Func<ClientInfo, bool> predicate, string reason = null);
    public Task<bool> DisconnectClientAsync(Guid clientGuid, ReadOnlyMemory<byte> finalReply, TimeSpan flushTimeout, string reason = null, CancellationToken token = default);
}
```

**Behaviour and edge cases.**

- `ClientDisconnected` is raised exactly once per connection, from the connection's own task after the socket is
  closed, with a `Reason` that says what happened: `Client disconnected`, `Disconnected by server` (or the `reason`
  given), `Server shutdown`, `Protocol error`, `Security warning`, `TLS handshake failed`. Telemetry close reasons
  follow BUG section 10.3 plus item 10's.
- `Stop` closes sockets outside the lock and lets each connection raise its own event.
- `DataReceived` is raised once per dispatched message after the typed event (BUG section 8).
- `LocalEndPoint` is the socket's local address, or the PROXY header's destination when one was received.
- `Stream` is the stream replies must be written to: the `NetworkStream`, or the `SslStream` under TLS.
- `Closed` completes (never faults) once the read loop has ended and the socket is closed.
- `Metadata` is for host tags (user, tenant, credential ID). The library never reads it.
- `DisconnectClients` evaluates the predicate on a snapshot taken under the lock and closes outside it; it returns
  the number closed.
- `DisconnectClientAsync` writes `finalReply` (if not empty) through `Stream`, waits at most `flushTimeout`, then
  `Shutdown(SocketShutdown.Send)` and `Close`. It cannot order the reply after replies the host still has queued: a
  host with its own output queue enqueues the error itself and calls `DisconnectClientByGuid` after its queue drains
  (document this).
- `DisconnectClientByGuid` gains the graceful shutdown of BUG section 4.4 step 7.

**Backward compatibility.** Additive API. Behaviour changes: one `ClientDisconnected` instead of two, real reasons,
and `DataReceived` starts firing; a host subscribed to both `DataReceived` and a typed event receives both. CHANGELOG
must say so.

**Tests to add.** BUG section 9.3 RRS-INL-21 and 25, 9.6's `ClientDisconnected` once assertion; `Stop` with 10
connections raises 10 events, none under the lock (a handler that calls `RetrieveClients` from another thread and
waits for it completes); `DisconnectClients(c => Equals(c.Metadata["tenant"], "a"))` closes only tenant a's
connections and returns the count; `DisconnectClientAsync` with `-ERR revoked\r\n` delivers exactly those bytes before
the close; `Closed` completes for client, server, and shutdown closes; `LocalEndPoint` equals the PROXY destination
when a header was sent.

**Acceptance criteria.** As the tests; revocation of 1,000 tagged connections completes in under one second on a
developer machine.

**PepperX reference:** `src/PepperX.Server/Api/Resp/RespConnection.cs` (`LocalEndPoint`, `Closed`),
`RespConnectionListener.cs:124-142` (`Find`, `Disconnect`) and 234 (disconnect raised once).

### 9. Keep (no change)

- PROXY protocol v2 support (`ProxyProtocolReader`, `ProxyProtocolSettings`). PepperX still uses both.
- The meter and activity source, with stable names, so hosts can subscribe. New telemetry is additive.

### 10. TLS on RESP listeners (medium, new)

**Problem.** The library cannot serve TLS. It takes the `NetworkStream` (`RespListener.cs:559`) and reads it itself
(577) before any host code sees the bytes, so a host has nowhere to put an `SslStream`, and hosts write replies to
`TcpClient.GetStream()` (README "Sending Responses to Clients"), which would be plaintext inside a TLS session. Redis
serves TLS on its own port (`tls-port`), and managed Redis services require it, so clients expect it. PepperX's RESP
proxy had to perform the TLS handshake inside its TCP session handlers because its TCP host relays bytes without
terminating TLS; that is the work this library should do for its hosts.

**Proposed API.**

```csharp
public class RespTlsSettings
{
    public bool Enabled { get; set; } = false;
    public X509Certificate2 Certificate { get; set; } = null;
    public int HandshakeTimeoutMs { get; set; } = 10000;          // minimum 100
    public bool ClientCertificateRequired { get; set; } = false;
    public RemoteCertificateValidationCallback ClientCertificateValidation { get; set; } = null;
    public SslProtocols EnabledProtocols { get; set; } = SslProtocols.None;  // operating system default
}
```

`RespListenerSettings.Tls` (item 4's class); `ClientInfo.Stream` and `ClientInfo.IsTls` (item 8). Optionally
`ClientInfo.RemoteCertificate` when client certificates are used.

**Behaviour and edge cases.**

- One listener serves one port, plain or TLS. A server that offers both runs two listeners, as Redis does with `port`
  and `tls-port`.
- `StartAsync` throws `InvalidOperationException` when `Enabled` is true and `Certificate` is null or has no private
  key.
- Order on a new connection: `NoDelay`, then the PROXY v2 header if enabled and the peer is trusted (the header is
  plaintext before the TLS ClientHello, per the PROXY protocol), then the handshake, then `ClientConnected`. Bytes the
  PROXY reader read past the header (`ProxyProtocolReadResult.Remaining`) are the start of the ClientHello: feed them
  to the `SslStream` through a small prefix stream that returns them before reading the socket.
- The handshake runs on the connection's task, never the accept loop, with `HandshakeTimeoutMs` from the first byte
  wait. A timeout or failure closes the socket, logs at `Debug`, and counts on a new counter; it raises neither
  `ClientConnected` nor `ClientDisconnected` and not `ErrorOccurred` (a client fault, not a server error).
- Nothing is written to the client before the handshake completes.
- The read loop reads through the `SslStream` with `ReadAsync(Memory<byte>)`. Item 1's direct receive into a pending
  bulk goes through the same stream.
- `ClientCertificateRequired` defaults to false. Redis's `tls-auth-clients` defaults to yes; document the difference.
- Telemetry: counter `redisresp.tls.handshake.errors` with `error_type` (`timeout`, `failed`), close reason
  `tls_handshake_failed`, and a `tls` attribute (`true`/`false`) on `redisresp.connections.accepted`.

**Backward compatibility.** Additive; off by default. Hosts that enable TLS must write replies to `ClientInfo.Stream`;
the README section on sending responses changes to that for every host.

**Tests to add.** Generate a self-signed certificate for `127.0.0.1` in the test with `CertificateRequest`. Cases:
`PING` over `SslStream` gets `+PONG`; a plaintext client on a TLS listener gets no reply and is closed within
`HandshakeTimeoutMs` (set 500 ms) with no `ClientConnected`; a client that never sends a ClientHello is closed after
the timeout; PROXY v2 header followed by a handshake in the same write works and `RemoteEndPoint` is the header's
source; `ClientCertificateRequired` with and without a client certificate; StackExchange.Redis with `ssl=true` and a
validation callback runs `SET` and `GET`; `StartAsync` throws for a missing certificate or a certificate without a
private key; a 4 MiB value over TLS arrives intact.

**Acceptance criteria.** The tests pass; TLS adds no allocation per waiting read beyond what `SslStream` itself
allocates (measure and record the number in the CHANGELOG).

**PepperX reference:** `src/PepperX.Warden.Server/DataPlane/TcpTls.cs` (handshake with timeout and cleanup),
`DataPlane/Resp/RespSessionHandler.cs` (writes go to `Stream.Null` until the handshake completes), test certificates
in `src/Test.Shared/Suites/Warden/WardenTestCertificate.cs`, cases in `WardenTlsSuite.cs`.

### 11. Allocation-free async waits (medium, new)

**Problem.** `HandleClientAsync` awaits `NetworkStream.ReadAsync(byte[], int, int, CancellationToken)`
(`RespListener.cs:577`). That overload returns `Task<int>`, so each read that has to wait allocates a task. The
rewrite in items 1, 3, 7, and 10 will add helper methods that are called per read or per flush (a direct bulk
receive, a flush of buffered replies, a TLS read); an `async ValueTask` helper that has to wait allocates its state
machine box every time unless it uses a pooling builder. `ProcessRespData` and `DispatchRespMessageWithBytes`
(650, 697) are `async Task` methods with nothing to await (the class disables CS1998 at line 25); they cost a state
machine per call and should be synchronous.

Evidence: Switchboard 7.2.2 measured 184 bytes per waiting socket read and 176 per waiting write in its TCP stream,
0 after adding `[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]`. PepperX's RESP proxy, which reads
through that stream, measured about 470 bytes per command (one command per round trip) on 7.2.1 and about 180 on
7.2.2.

**Proposed API.** None. Implementation rules:

- Read with `Socket.ReceiveAsync(Memory<byte>, SocketFlags, CancellationToken)` on plain TCP and
  `Stream.ReadAsync(Memory<byte>, CancellationToken)` under TLS; write with the `ReadOnlyMemory<byte>` overloads.
  These return `ValueTask` and reuse the socket's awaitable, so they do not allocate per wait.
- Keep one long-lived async method per connection. Any `async ValueTask` or `async ValueTask<T>` method called per
  read or per flush gets `[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]` or
  `[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]` (available since .NET 6; the library targets
  net8.0).
- Await each returned `ValueTask` exactly once and never store it; a pooled `ValueTask` awaited twice corrupts state
  silently.
- Make `ProcessRespData` and dispatch synchronous.

**Backward compatibility.** Internal only.

**Tests to add.** Release only, skipped in Debug: wrap one waiting read of the connection loop's read helper with
`GC.GetAllocatedBytesForCurrentThread()` (the box is allocated synchronously on the calling thread at the first await
that does not complete, so a current-thread measurement captures it exactly), count only iterations where the
returned `ValueTask` was not yet complete, and require 0 bytes; the same for a flush that waits (shrink both socket
buffers to 4 KiB and write 1 MiB with nobody reading). An end-to-end budget: 10,000 `PING` round trips on one
connection with a host that replies from a preallocated array, process-wide allocated bytes per command (best of 5
rounds, to discount timing noise) under 64 bytes once item 12 is in, under the argument-list size before it.

**Acceptance criteria.** 0 bytes per waiting read and per waiting write on plain TCP in Release.

**PepperX reference:** the method used to measure is in Switchboard's `V72Int_TcpStreamAllocation` suite;
PepperX's proxy budget test is `AllocationBudgetAsync` in `src/Test.Shared/Suites/Warden/WardenRespSuite.cs:590`.

### 12. Pooled request view: no per-command argument allocation (low, new)

**Problem.** Even after item 2, each request allocates a `List<byte[]>` and one array per argument: PepperX measured
about 150 bytes for `GET` and 210 for `SET` in its parser, and that list is the only per-command allocation left on
its proxy's hot path. Most commands read their arguments and discard them; only values that are stored need their own
array.

**Proposed API.**

```csharp
public sealed class RespRequest
{
    public int Count { get; }
    public ReadOnlySpan<byte> this[int index] { get; }
    public ReadOnlyMemory<byte> GetMemory(int index);
    public byte[] ToArray(int index);
    public bool TryTakeOwned(int index, out byte[] value);
    public ReadOnlyMemory<byte> Wire { get; }
    public long Size { get; }
    public bool IsInline { get; }
}

public class RespRequestEventArgs : EventArgs
{
    public Guid ClientGUID { get; }
    public ClientInfo Client { get; }
    public RespRequest Request { get; }
}

// RespListener, and RespInterface with the triple pattern
public event EventHandler<RespRequestEventArgs> RequestReceived;
```

**Behaviour and edge cases.**

- Arguments are slices of the receive buffer (offset and length pairs in a per-connection pooled array), except
  those item 1 received directly into their own array, which `TryTakeOwned` hands over without a copy (once; a
  second call returns false).
- Lifetime: a `RespRequest`, its spans and memories are valid until the `RequestsParsed` handler (item 3) for the
  same read returns. The library does not compact or reuse the buffer before then, and reuses the `RespRequest` and
  event args instances afterwards. To keep an argument, call `ToArray` or `TryTakeOwned`. Document this prominently.
- `Wire` is the request's wire bytes when they are contiguous in the receive buffer, for proxies that forward
  unchanged; empty when a direct-received argument split it. `Size` is always set.
- Inline arguments that needed unescaping (quotes, `\xHH`) are materialised into a per-connection scratch buffer.
- `RequestReceived` is raised only for requests (multibulk of bulk strings, or inline). When it has subscribers and
  no subscriber needs `RespDataReceivedEventArgs` for requests (`ArrayReceived`, `DataReceived`), the library skips
  building the legacy args, strings, and `List<byte[]>`.

**Backward compatibility.** Additive and opt-in by subscription.

**Tests to add.** Every RRS-INL vector that dispatches gives the same arguments through `RequestReceived` as through
`Arguments`; `TryTakeOwned` on a 1 MiB argument returns the same array the reader allocated; a span read after the
batch is flagged by a debug-only generation check (throws `InvalidOperationException` in Debug); allocation (Release):
pipelined `GET k` and `SET k v` allocate 0 bytes per command in the library with a host that does not keep
arguments.

**Acceptance criteria.** 0 library bytes per command for `GET` and `SET` under the stated host, down from about 150
and 210.

**PepperX reference:** `src/PepperX.Server/Api/Resp/ByteArrayMemoryList.cs` (a memory view over argument arrays, a step toward this) and PF3's ownership flag
(`TakeOwnedArguments` in `RespWireSuite.cs:238`).

### 13. Documentation: client compatibility and host tuning (low, new)

**Problem.** The README covers parsing but not what real clients send or how a host should be tuned, so each host
rediscovers the same issues. The README's "Sending Responses to Clients" also writes UTF-8 strings to
`TcpClient.GetStream()`, which is wrong for binary values and for TLS. `RespInterface`'s `Func<..., string>` handlers
document a return value that is ignored (BUG Appendix D item 4).

**Proposed change.** README sections, no code:

- **Sending responses**: write bytes to `ClientInfo.Stream`; use `RespReplyBuffer` (item 7); flush on
  `RequestsParsed` (item 3).
- **Client compatibility** (each point seen while testing PepperX and its proxy with these clients):
  - `redis-benchmark` opens 50 connections by default (`-c`), so a host or a gateway in front of it must not cap
    connections per backend below that. It takes its password from `-a` and its user from `--user`; it does not read
    `REDISCLI_AUTH` as `redis-cli` does. At start it sends `CONFIG GET save` and `CONFIG GET appendonly` and prints a
    `WARNING` line when the reply lacks them; answer both, or expect that line before CSV output. `-t ping_inline`
    needs item 5.
  - `redis-py` and `ioredis` send `AUTH <user> <password>` when a user name is configured, and `redis-py` with
    `protocol=3` sends `HELLO 3`. A server that authenticates should accept `AUTH <password>`,
    `AUTH <user> <password>`, and `HELLO 3 AUTH <user> <password>`, and treat the user `default` as "no user" for
    clients that always send one.
  - Clients probe the server when they connect (`HELLO`, `CLIENT SETNAME`, `CLIENT SETINFO lib-name` and `lib-ver`,
    `COMMAND`, `COMMAND DOCS`, `CONFIG GET`, `INFO`). Answer them with real values or Redis's exact errors.
  - StackExchange.Redis: see appendix B (it sends `SELECT` after commands it does not know). It also subscribes to
    `__Booksleeve_MasterChanged` on connect unless `configChannel=` is set empty; a server that restricts `SUBSCRIBE`
    must allow that channel or document the setting.
- **Host tuning for large values**: in .NET, arrays of 85,000 bytes and more go on the large object heap and each
  allocation there drives gen2 work. A host that stores values received as arrays (item 1) should consider
  `System.GC.LOHThreshold` in its project (`<RuntimeHostConfigurationOption Include="System.GC.LOHThreshold"
  Value="1114112" />`, overridable with `DOTNET_GCLOHThreshold`). PepperX measured `value-size-256k` from 0.43x to
  1.47x of Redis at a 1 MiB threshold, and `value-size-1m` from 1.55x (p99 42 ms) to 1.92x (p99 14 ms) at 1.0625 MiB,
  which keeps a 1 MiB value and its array header below it, for about 0.8 GB more working set under that load.
- **Request framing, protocol errors, limits, TLS**: BUG_FROM_PEPPERX.md section 10.4 plus item 10.
- **`RespInterface` handlers**: say that the `Func<..., string>` return value is ignored.

**Acceptance criteria.** The README sections exist; every example compiles in a scratch project; no example uses a
host name other than `127.0.0.1`.

**PepperX reference:** `docs/RESP_API.md` ("Protocol notes", "Through Warden"), `tests/RedisClientTest.sh:209-221`,
`tests/redis-py/interop.py`, `tests/ioredis/interop.mjs`, `src/PepperX.Server/PepperX.Server.csproj` (LOH threshold).

## Version note (needs the maintainer's approval)

The library is at 0.3.0. Proposed: **0.4.0** for the whole set. Items 4, 5, and 8 change observable behaviour
(stalls become replies and closes, `DataReceived` starts firing, `ClientDisconnected` fires once), which in a 0.x
package calls for a minor version, and every other item is additive. If the work ships in two releases, 0.4.0 for
steps 1 to 5 (correctness, TLS, connection API) and 0.5.0 for step 6 (items 7 and 12). BUG_FROM_PEPPERX.md's 0.2.3
target is superseded. Do not edit `<Version>` or `PackageReleaseNotes` until the maintainer approves; the CHANGELOG
entry can be drafted under an "Unreleased" heading meanwhile.

## Implementation record (0.4.0)

| Item | Status | Where | Departures from the brief |
|---|---|---|---|
| 1. Incremental byte parser | Done | `RespFrameParser`, `RespConnectionHandler`, `RespWire` | Bulk strings of 16 KiB or more get an array of their declared length allocated up front, as Redis does, rather than BUG 6.1's lazy growth (bounded by `MaxBulkLength`, 512 MiB by default, and by the unauthenticated 16 KiB limit). |
| 2. Arguments as bytes | Done | `RespDataReceivedEventArgs.Arguments`, `IsInline`, `MessageSize` | Typed `*0` and `*-N` keep raising an empty `Array` event and `*-1` `Null`, as before. |
| 3. Batch-end event | Done | `RequestsParsed`, `RespRequestsParsedEventArgs` | |
| 4. Protocol errors, limits, POST/Host: | Done | `ProtocolError`, `RespListenerSettings` | Unhandled errors: the listener writes the reply, shuts down sending, and closes once the client closes or after one second (not the 30-second `ProtocolErrorCloseTimeout`, which applies to `Handled`). |
| 5. Inline commands | Done | `RespFrameParser` | |
| 6. Buffers and sockets | Done | `RespConnectionHandler`, `ListenAddress`, `ListenBacklog`, `NoDelay` | Buffers above 64 KiB are returned once drained (the brief's 1 MiB threshold applied to BUG 6.1's design). |
| 7. Large replies | Done | `RespReplyBuffer` | |
| 8. Connection API and lifecycle | Done | `RespListener`, `ClientInfo` | `Stop` waits up to 5 seconds for connections to close. |
| 10. TLS | Done | `RespTlsSettings`, `ClientInfo.Stream` | A failed or timed-out handshake records only `redisresp.tls.handshake.errors` (no `connections.closed` reason and no events). |
| 11. Allocation-free waits | Done | `Socket.ReceiveAsync(Memory)`, pooled `ValueTask` builders | Measured end to end: 0 bytes per `PING` round trip (Release). |
| 12. Pooled request view | Done | `RespRequest`, `RequestReceived`, `RespRequestReader` | The validity check is on in all builds, not Debug only. Measured: 0 bytes per pipelined `GET`/`SET`. |
| 13. Documentation | Done | README | |
| Also | | | RESP3 null (`_`) added as a type prefix; doubles parse with the invariant culture (`inf`, `-inf`, `nan`). Work landed as one commit rather than one per item. |

Tests: 359 cases pass in Debug and Release under the console runner, xUnit, and NUnit, with the inline vectors
checked against `redis:8.12.1` (`docker/compose.test.yaml`).

## Log

| Date | Entry |
|---|---|
| 2026-12-08 | Fair S1 benchmark showed RedisRespServer 0.3.0 parsing as the bottleneck for large values and pipelines. PepperX replaced it with an in-repo parser and listener (items 1 to 6, 8). |
| 2026-12-08 | Replies run inline on the read loop with one flush per read (item 3). |
| 2026-12-08 | Large bulk replies are sent directly from the stored bytes from 64 KiB, after an A/B run (item 7). |
| 2026-12-09 | Added reply reader and command table findings (PepperX P3, P4) and a client note on connection-state commands (PepperX P1). |
| 2026-12-09 | Moved from the PepperX repository to this one. PepperX's plan (D15, PF17) keeps it current with findings that apply to any RESP server, not only PepperX. |
| 2026-12-09 | Added large bulk string receive findings (PepperX PF3), updating item 6, and proxy notes on subscribed mode and UNSUBSCRIBE replies (Warden W12). |
| 2026-12-10 | Implemented as 0.4.0 (see "Implementation record"). |
| 2026-12-10 | Restructured as an implementation brief: how to use it, order of work, and per item the API, behaviour, compatibility, tests, and acceptance criteria; version note (0.4.0, needs approval). Checked every item against HEAD `1c38078`: none fixed upstream; item 8 partly present; BUG_FROM_PEPPERX.md Appendix D item 6 fixed. Reconciled with BUG_FROM_PEPPERX.md by section reference, with PepperX's parser divergences from Redis listed. PF3 folded into item 1. New items from PepperX work since 2026-12-09: TLS on listeners (10, from W12 TLS), allocation-free async waits (11, from W12.8 and Switchboard 7.2.2), pooled request view (12, from W12.8), client compatibility and host tuning notes (13, from W12.9 and the LOH threshold run). Revocation needs (W12.7) and defects found while reading (double `ClientDisconnected`, `DataReceived` never raised, events under a lock, fixed bind address) folded into items 6 and 8. |

## Appendix A: Reply reader and command table findings (from PepperX P3 and P4, 2026-12-09)

Background, not scheduled work: the library has no reply reader or command table today. Use these if one is added
(for proxies, or for a host's `COMMAND` output). Each applies to any RESP server or proxy.

1. **Measure before building.** A non-allocating measure pass that finds a reply's length, followed by a separate
   build once the whole reply has arrived, lets a proxy split pipelined replies and relay their bytes without
   building a reply tree, and avoids creating garbage every time a partial buffer is parsed again.
2. **Do not pre-size lists from a declared count.** `*1000000000\r\n` must not allocate up front. Cap the starting
   capacity at what the remaining buffer can hold (each element needs at least 3 bytes). Do not put a fixed limit on
   the count either: `KEYS` and `LRANGE` replies can legitimately be huge.
3. **Cap nesting depth.** Without a cap, deeply nested aggregates overflow the stack. PepperX uses 512.
4. **Validate the CRLF after a bulk payload, and validate `#t` and `#f`.** A reader that trusts the declared length
   and accepts any boolean text misparses malformed or hostile input silently. (This is for reply readers. For
   requests, Redis skips the two bytes unchecked; see item 4's `ValidateBulkTerminator`.)
5. **Support RESP3 attributes (`|`) and bulk errors (`!`)** in reply readers.
6. **Allocation-free command lookup.** A `Dictionary` with `OrdinalIgnoreCase` and
   `GetAlternateLookup<ReadOnlySpan<char>>`, filled from the ASCII name bytes through a `stackalloc`, finds a command
   without allocating a string. `GetAlternateLookup` needs .NET 9; the library targets net8.0, so either multi-target
   or use a dictionary keyed by a custom ASCII case-insensitive byte comparer.
7. **No `foreach` over `IReadOnlyList<T>` on hot paths.** It boxes the enumerator (40 bytes per lookup, caught by an
   allocation test); use an indexed `for`.
8. **Build the command table from a captured `COMMAND INFO` and `COMMAND DOCS` of a pinned Redis**, embedded as RESP3
   wire bytes. That yields exact `COMMAND` output and key specs, and any server could reuse the pattern.

## Appendix B: Client note: custom connection-state commands and StackExchange.Redis (from PepperX P1, 2026-12-09)

A server that adds a command which changes per-connection state (PepperX's `PEPPERX.SELECT <name>`) should know that
StackExchange.Redis treats any command it does not recognize as possibly changing the database and sends
`SELECT <db>` before the next command, which undoes the change. Clients opt out with
`CommandMap.Create(new HashSet<string> { "SELECT" }, false)`. Document this next to any such command. Registering
custom commands with complete `COMMAND INFO` and `COMMAND DOCS` entries (arity, flags, ACL categories, docs text)
keeps `COMMAND LIST FILTERBY ACLCAT` and client discovery consistent; a small extension-command table that the
command table builder merges in (PepperX's `RespExtensionCommand`) is an easy pattern to offer in the library.
Item 13 links here from the README.

## Appendix C: Large bulk strings: keep parse state, receive into the final array (from PepperX PF3, 2026-12-09)

Folded into item 1 (behaviour) and item 4 (the limits that bound the allocation). Kept for the evidence.

**Problem.** A stateless parser re-parses a partial request on every read, grows the receive buffer to each bulk
string's declared length, and then copies the payload out of it. Every large value is received into a buffer as
large as the value and copied once more before the host sees it.

**Fix PepperX used.** Keep a request's parse state between reads. When a bulk string's length line arrives,
allocate its array once at the declared length with `GC.AllocateUninitializedArray`, copy in whatever is already
buffered, and when 8 KiB or more remains, receive the rest straight into that array with
`Socket.ReceiveAsync(Memory<byte>)`. Read the trailing CRLF and the next requests through the normal buffer. Hand
the host the arrays themselves (with an explicit ownership flag) so it can store them without another copy.

**Evidence.** On 1 MiB values (50 connections, local A/B/C runs, medians): the stateful reader alone took allocation
from 2.0 MB to 1.5 MB per operation; letting the host keep the received array took it to 0.5 MB, cut gen0
collections from 359 to 10 per run, and moved throughput from 0.58x to 1.91x of Redis 8.12.1 with p99 from 51.6 ms
to 19.5 ms. In Docker S1 on 2026-12-10, with the host's LOH threshold at 1.0625 MiB (item 13): 1.92x, p99 14.2 ms.

**Caveat.** Allocating at the declared length lets a client make the server allocate up to the maximum bulk size
before sending any payload; the grow-to-needed buffer had the same exposure. Redis limits bulk sizes for
unauthenticated clients (`proto-max-bulk-len`, and a much smaller limit before AUTH). Item 4 adopts both
(BUG_FROM_PEPPERX.md section 6).

## Appendix D: Proxy notes: subscribed mode, UNSUBSCRIBE, connection caps (from PepperX Warden W12, 2026-12-09)

These matter to anyone building a RESP proxy or gateway on the library.

1. In RESP2 subscribed mode, a pushed message array looks the same as a command reply. A proxy that matches replies
   to requests must track the live subscription count from the third element of each subscribe and unsubscribe
   confirmation, not from what the client asked for.
2. `UNSUBSCRIBE` (and `PUNSUBSCRIBE`) with no arguments returns one confirmation per current subscription, or exactly
   one confirmation when there are none. Reply matching has to predict that count.
3. A proxy that handles `SELECT` itself (mapping it to its own container selection) lets StackExchange.Redis work
   without a `CommandMap`; see appendix B for servers that do not.
4. A proxy that opens one backend connection per client connection must allow at least as many backend connections
   as its clients open. PepperX's proxy inherited a cap of 10 connections per backend from its TCP host, and the
   21st client of a two-node stack (and `redis-benchmark`'s default 50) was refused (2026-12-10, W12.9).
5. A proxy that frames requests itself can reuse item 1's reader (if made public) and forward item 12's `Wire` slice
   unchanged instead of re-serializing arguments.
