# RedisRespServer: improvements found while adopting 0.4.0

This plan comes from moving a production RESP server back onto RedisRespServer 0.4.0, as a replacement for its own
listener. The migration worked, the package was as fast or faster on almost every workload, and the code it replaced
went away. Six gaps remain. Each one is written for any server, proxy, gateway or tool built on this package, not for
one host. File and line references are to `src/RedisRespServer/` at 0.4.0.

The items are independent and can ship in any order. Suggested order: 4, 3, 1, 2, 5, 6 (smallest and most widely
useful first). Nothing here changes existing public behavior unless the item says so; every change is additive.

---

## 1. A reply writer for hosts that build their own replies

### Today

`RespReplyBuffer` (`RespReplyBuffer.cs`) appends simple strings, errors, integers, bulks, nulls and array headers, and
flushes to a `Stream`. That covers simple servers. A host with a richer command layer cannot use it as its only writer
because:

- It does not implement `IBufferWriter<byte>`, so serializers (System.Text.Json's `Utf8JsonWriter`, protobuf,
  MessagePack, custom formatters) cannot write a bulk payload straight into it. A host has to serialize into a
  temporary array and copy.
- The written bytes are not exposed (no `WrittenMemory` or `WrittenSpan`), so a host cannot inspect, log, hash,
  compress or forward a reply it built without flushing it first.
- `AppendSimpleString` takes only `string`. A host holding UTF-8 bytes must decode and re-encode.
- There is no synchronous flush and no `Span`-based write to a caller's buffer, so a host that batches replies across
  connections, or writes through its own transport, cannot use it.
- RESP3 reply types are missing: map, set, double, boolean, big number, null, verbatim string, attribute and push. A
  server that answers `HELLO 3` has to write those frames by hand.

### Proposal

Add a writer type (for example `RespReplyWriter`), or extend `RespReplyBuffer`, with:

1. `IBufferWriter<byte>` implementation (`GetSpan`, `GetMemory`, `Advance`), backed by `ArrayPool<byte>`.
2. A way to write a bulk whose length is not known up front:
   `BeginBulk()` returns a scope that is itself an `IBufferWriter<byte>`; disposing it writes the `$<len>\r\n` header
   and the trailing `\r\n`. Implementation: reserve room for the longest length header, write the payload, then move
   it if the real header is shorter, or write payloads past a size threshold to a separate pooled segment.
3. `ReadOnlyMemory<byte> WrittenMemory` and `ReadOnlySpan<byte> WrittenSpan`, plus `int Length` (exists).
4. Overloads that take `ReadOnlySpan<byte>` for simple strings and errors, validated for no `\r` or `\n`.
5. `void CopyTo(Span<byte>)` / `bool TryCopyTo(Span<byte>)`, and `void Flush(Stream)` alongside `FlushAsync`.
6. RESP3 writers: `AppendMapHeader(int)`, `AppendSetHeader(int)`, `AppendPushHeader(int)`,
   `AppendAttributeHeader(int)`, `AppendDouble(double)` (with `inf`, `-inf`, `nan` spelled as Redis does),
   `AppendBoolean(bool)`, `AppendNull()` (RESP3 `_`), `AppendBigNumber(ReadOnlySpan<byte>)`,
   `AppendVerbatim(ReadOnlySpan<byte> format, ReadOnlySpan<byte> value)`.
7. A `RespVersionEnum` mode on the writer, so a host can write a logical "null" or "map" once and get the RESP2 or RESP3
   encoding for the connection's negotiated protocol (map becomes a flat array in RESP2, boolean becomes an integer,
   double becomes a bulk string), matching what Redis does.

### Acceptance

- A JSON reply can be serialized with `Utf8JsonWriter` directly into a bulk with no intermediate array.
- Byte-for-byte tests against frames captured from Redis 7 and 8 for every type, both protocols.
- No allocation per reply after warm-up (measure with `GC.GetAllocatedBytesForCurrentThread`).

---

## 2. Keep a whole request after the batch ends

### Today

`RespRequest` (`RespRequest.cs`) is a pooled view over the receive buffer and is valid only until `RequestsParsed`.
`TryTakeOwned(index, out byte[])` (line 193) hands over an argument only when it already has its own array, which is
true only for bulks of 16 KiB or more. Any host that queues work beyond the batch (a command queue, a worker pool, a
transaction buffer for `MULTI`, a replication log, deferred or blocking commands) has to copy every smaller argument.
That makes the zero-copy view worth nothing to those hosts: measured allocation per command was identical to a
listener that copies everything.

### Proposal

Add a way to detach a complete request into one owned object:

1. `RespRequest.Detach()` returns an `OwnedRespRequest` (or similar) that implements `IDisposable` and exposes the same
   read API (`Count`, indexer returning `ReadOnlySpan<byte>`, `GetMemory(int)`, `Wire`, `IsInline`, `Size`).
2. Storage: one pooled array holding all small arguments back to back, plus an offsets table; arguments that already
   own an array (16 KiB or more) are moved in, not copied. Total copies: the small arguments' bytes, once, into one
   rented buffer.
3. `Dispose()` returns the rented buffer to the pool. Document that use after dispose is invalid, and give the owned
   request an `IsValid` check like the view's (line 102).
4. Optional: `bool TryDetach(int maxBytes, out OwnedRespRequest)` so a host can refuse to hold oversized requests.

### Acceptance

- A host that queues every request allocates zero arrays per command for small arguments after warm-up (the rented
  buffer is pooled).
- Arguments are byte-identical to the view's; `Wire` of a detached request equals the original wire bytes.
- Tests: detach then let the batch end and the receive buffer be reused; detached contents must not change.

---

## 3. Local endpoint and client info in the connect event

### Today

`ClientConnectedEventArgs` (`ClientConnectedEventArgs.cs`) carries `GUID`, `RemoteEndPoint`, `ConnectedUtc` and
`ProxyHeader`. A host that listens on several addresses or ports (one listener bound to `0.0.0.0` serving tenants by
port, a TLS and a plain port, an admin and a data interface) must call `RetrieveClientByGuid` from inside the event to
learn which local endpoint the client hit, and that takes the client table lock (item 4).

### Proposal

Add to `ClientConnectedEventArgs`:

- `IPEndPoint LocalEndPoint`.
- `ClientInfo Client`, the same object `RetrieveClientByGuid` returns, so the host can attach state to
  `ClientInfo.Metadata` at connect time without a lookup.
- `bool IsTls` and, when TLS is on, the negotiated `SslProtocols` and the client certificate if one was presented.

Add `LocalEndPoint` to `ClientDisconnectedEventArgs` as well, for symmetric accounting. When PROXY protocol is in use,
document which address is which (the PROXY header's destination is the original local address; `LocalEndPoint` is the
socket's).

### Acceptance

- Unit test with two listeners on different ports: each connect event reports its own port without any lookup.
- No change to existing properties.

---

## 4. Lock-free client lookup

### Today

`RespListener` keeps clients in `Dictionary<Guid, ClientInfo>` guarded by `_ClientsLock` (`RespListener.cs` 257-258).
`RetrieveClientByGuid` (line 334), `DisconnectClientByGuid` (around line 370), the client count (line 208) and the
client list (lines 308, 525) all take that lock. Hosts that look up a client on every request (per-connection state,
authentication context, rate limits, `CLIENT` commands, pub/sub fan-out) serialize on it, and a slow enumeration
blocks lookups.

### Proposal

- Replace the dictionary and lock with `ConcurrentDictionary<Guid, ClientInfo>`.
- `RetrieveClientByGuid` becomes `TryGetValue` with no lock.
- Add `bool TryRetrieveClient(Guid, out ClientInfo)` (non-null pattern; the current method returns null on a miss).
- Client count from an `Interlocked` counter maintained on add and remove, not from the dictionary.
- Enumeration: return a snapshot from `ConcurrentDictionary.Values` (no lock, weakly consistent) and document it.
- Keep "ClientDisconnected fires exactly once" by using `TryRemove` as the single gate for the disconnect path.

### Acceptance

- A contention benchmark: 64 threads calling `RetrieveClientByGuid` while connections open and close; report
  throughput before and after.
- Existing lifecycle tests pass unchanged; add a race test that disconnects the same client from two threads and sees
  one event.

---

## 5. A non-copying request reader for proxies and inspectors

### Today

The listener's `RespRequest` exposes `Wire`, the original bytes, which is what a proxy needs. But a proxy, gateway,
sidecar, firewall, recorder or load balancer usually owns its sockets (or runs inside another framework's connection
pipeline) and so cannot use `RespListener`. The standalone `RespRequestReader` (`RespRequestReader.cs`) is the only
parser it can call, and `TryRead` (line 135) returns `List<byte[]>`: every argument copied, the original framing lost.
Such a host has to re-serialize the command to forward it, which costs a copy and can change the bytes (inline commands
become arrays; a client's exact framing is not preserved).

### Proposal

A stateless or resumable parse API over caller-owned bytes:

```csharp
public RespParseStatusEnum TryParse(
    ReadOnlySpan<byte> buffer,
    out int consumed,
    out RespProtocolErrorEnum error,
    Span<Range> argumentRanges,
    out int argumentCount);
```

- On `Complete`, `buffer[..consumed]` is the request's original bytes, ready to forward unchanged, and each range
  locates one argument inside it. No allocation.
- If `argumentRanges` is too small, return a distinct status (for example `NeedMoreRanges`) with the required count, so
  the caller can rent a larger span and retry.
- On `Incomplete`, nothing is consumed; the caller appends more bytes and calls again. Optionally return a hint of how
  many more bytes are needed when a bulk header has been read, so a proxy can size its next read.
- Same limits, framing rules and errors as the listener (bulk size, argument count, line length, inline commands,
  POST/Host guard), from the same `RespListenerSettings`.
- Also accept `ReadOnlySequence<byte>` so `System.IO.Pipelines` hosts can parse across segments without copying.

The existing `TryRead` stays for hosts that want owned arguments.

### Acceptance

- Fuzz test: for random valid request streams, concatenating every `buffer[..consumed]` reproduces the input exactly,
  and arguments from ranges equal those from `TryRead`.
- Same rejection results as the listener for a shared corpus of malformed input.
- Zero allocations per request.

---

## 6. A RESP reply reader

### Today

The package parses requests only. Any host that talks to a Redis-compatible server as a client, rather than serving
one, has to write its own reply parser: proxies that inspect or rewrite replies, replication and migration tools,
health checkers, test harnesses that compare a server against Redis, and benchmarks.

### Proposal

A `RespReplyReader` that is the mirror image of item 5:

- Incremental, over caller-owned `ReadOnlySpan<byte>` or `ReadOnlySequence<byte>`, returning `Complete`,
  `Incomplete` or an error, with `consumed` covering one whole reply so it can be forwarded unchanged.
- Handles RESP2 and RESP3: simple string, error, integer, bulk, null bulk, array, null array, map, set, push, attribute,
  double, boolean, big number, verbatim string, blob error, RESP3 null, and streamed aggregates and strings
  (`$?` / `*?` with `;` chunks and `.` end) if the server uses them.
- Two output styles:
  1. A zero-allocation token walk (type, length, value range per element) for proxies.
  2. A materialized tree (reuse or extend `RedisValue` / `RespValueFrame`) for tools and tests.
- Configurable limits (max depth, max element count, max bulk size) with distinct errors, because a client reading an
  untrusted server needs them as much as a server reading untrusted clients.
- Push frames (`>`) surfaced separately, so a client using RESP3 client-side caching or pub/sub can route them.

### Acceptance

- Round-trip with item 1's writer: every frame the writer produces is read back identically.
- Conformance corpus captured from Redis 7 and 8 (`redis-cli --no-raw` and raw socket captures) for every type.
- Fuzz test for incomplete and malformed input: never throws, never reads past `buffer`, never allocates in token mode.

---

## Cross-cutting

- Keep the 0.4.0 behavior and defaults; all six are additions. Item 4 changes internals only.
- Document each new type in the README with a short example for a server, a proxy and a client tool.
- Add each item to the CHANGELOG under Unreleased. The version number is the maintainer's call.
