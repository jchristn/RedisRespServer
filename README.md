<img src="https://github.com/jchristn/redisrespserver/blob/main/assets/logo.png?raw=true" width="256" height="256">

# RedisRespServer

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE.md)
[![.NET 8.0](https://img.shields.io/badge/.NET-8.0-purple.svg)](https://dotnet.microsoft.com/download/dotnet/8.0)

A .NET 8.0 library for building Redis-compatible servers using the RESP (Redis Serialization Protocol). Provides low-level protocol parsing and event-driven architecture for implementing custom Redis servers.

## Motivation

The motivation behind building this library is to 1) expose an interface for C# developers to build their own Redis-compatible backend services and 2) have a platform on which to rapidly prototype data path improvements, enhancements, integrations, or anything else they can dream without requiring a thorough understand of Redis and C.  The intent of the library is to inspire exploration, and in no uncertain terms, NOT to try and rebuild the wheel or otherwise create an alternative to a beloved, mature platform like Redis.

## Features

- 🚀 **RESP Protocol Support** - RESP2 and RESP3 protocol parsing, linear-time and incremental, with arguments as bytes
- 🧭 **Redis Request Framing** - Redis request framing, inline commands, and Redis's protocol errors, byte for byte as Redis 8.12.1
- 🔒 **TLS** - Optional TLS on the listener, with client certificates
- 📦 **Zero-Copy Requests** - Pooled request views, batch-end events, and a pooled reply buffer: no library allocation per request
- 🔧 **Event-Driven Architecture** - Subscribe to specific RESP data types (arrays, bulk strings, etc.)
- 🏗️ **Modular Design** - Build custom Redis servers with `RespListener` and `RespInterface`
- ⚡ **Async/Await Support** - Non-blocking TCP server with proper async patterns
- 🧵 **Multi-Client Support** - Handle multiple concurrent client connections
- 📊 **Data Type Support** - String, Hash, List, Set, SortedSet, JSON, Stream value types
- 🔐 **Authentication Framework** - Built-in authentication event handling
- 🔀 **PROXY Protocol v2** - Optional: behind a TCP load balancer, see each client's real address (off by default, trusted proxies only)
- 📈 **Built-in Observability** - OpenTelemetry-compatible metrics and traces from the library (`RedisRespServer` meter and activity source), full metrics, traces, and logs from Redish.Server, and a ready-made Prometheus, Tempo, Loki, and Grafana stack. See [TELEMETRY.md](TELEMETRY.md)

## Testing and Validation

This library and the Redish.Server project specifically have been tested with [redis-cli](https://redis.io/docs/latest/develop/tools/cli/), [redis-benchmark](https://redis.io/docs/latest/operate/oss_and_stack/management/optimization/benchmarks/) (including `PING_INLINE`), [StackExchange.Redis](https://github.com/StackExchange/StackExchange.Redis), [Redis Insight](https://redis.io/insight/), `telnet`, and `nc`.  The request framing is checked byte for byte against Redis 8.12.1 in the test suite.  Please file an issue if you encounter any incompatibilities.

## Quick Start

### 1. Using Redish.Server (Pre-built Redis Server)

The fastest way to get a Redis-compatible server running:

```bash
# Clone and build
git clone https://github.com/jchristn/RedisRespServer.git
cd RedisRespServer/src
dotnet build

# Run the server
cd Redish.Server
dotnet run
```

Server starts on port 6379 and supports Redis commands like SET, GET, DEL, MSET, MGET, INCR, INCRBY, DECR, HMSET, and more.

### 2. Using Sample.RedisInterface (Basic Example)

```bash
cd Sample.RedisInterface
dotnet run
```

This starts a simple Redis server on port 6379 with basic command support.

## Observability

Every component emits telemetry, and `docker/compose.yaml` brings up Redish, the web dashboard, Prometheus,
Tempo, Loki, and Grafana, all wired together:

```bash
docker compose -f docker/compose.yaml up -d --build
```

Then open Grafana at http://localhost:3000 (`admin` / `admin` for local development) and browse the **Redish**
folder. Its six dashboards cover Overview, Commands, Connections and Protocol, Expiration and Storage, Runtime,
and Dashboard Backend.

- **Library users:** `RedisRespServer` emits through the .NET base class library only (`Meter` and
  `ActivitySource` named `RedisRespServer`, constants in `RespTelemetry`). Nothing is exported, and almost nothing
  is spent, until your host subscribes, for example with Radiant's `settings.Sources.AddMeter(RespTelemetry.MeterName)`.
- **Redish.Server:** configure the `Telemetry` section of `redish.json` (OTLP endpoint, Prometheus endpoint on port
  9464, Loki, sampling). It is on by default with loopback addresses, and best-effort: if it cannot start, the server
  still runs.

[TELEMETRY.md](TELEMETRY.md) lists every metric, span, attribute, configuration key, dashboard, and recommended alert.

## PROXY Protocol v2

Behind a TCP load balancer, every connection comes from the load balancer's address. A load balancer that
supports the [PROXY protocol](https://www.haproxy.org/download/3.0/doc/proxy-protocol.txt) can send a binary v2
header before the client's first byte, carrying the client's real address. `RespListener` accepts that header
when you turn it on:

```csharp
RespListener listener = new RespListener(6379);
listener.ProxyProtocol = new ProxyProtocolSettings
{
    Enabled = true,                                       // off by default
    TrustedProxies = new List<string> { "172.16.0.0/12" }, // addresses or CIDR ranges of your load balancers
    HeaderTimeoutMs = 5000                                // time allowed to finish a header once it starts
};
await listener.StartAsync();
```

- The header is honoured only from a peer in `TrustedProxies`. Bytes from any other peer are never inspected,
  so a client cannot claim another address. An empty list trusts no one.
- A trusted peer may connect without a header (a health check, for example); its socket address is used.
- A `PROXY` header sets `ClientInfo.RemoteEndPoint` and `ClientConnectedEventArgs.RemoteEndPoint` to the client's
  address. The parsed header, with the destination address and any TLVs (for example a custom `0xE0` TLV), is in
  `ClientInfo.ProxyHeader` and `ClientConnectedEventArgs.ProxyHeader`.
- A `LOCAL` header (the load balancer's own connection) keeps the socket address.
- A malformed header, or one that does not finish within `HeaderTimeoutMs`, closes the connection and raises
  `ErrorOccurred` with a `ProxyProtocolException`. Version 1 (text) headers are not accepted.
- `ProxyProtocolReader.Parse` and `ProxyProtocolReader.ReadAsync` are public, for hosts that read their own sockets.

## Core Architecture

The library has three main components:

### 1. RespListener (Low-level TCP + Protocol Parser)
- TCP server listening on a configurable address and port, with optional TLS and PROXY protocol v2
- Parses RESP2/RESP3 messages and inline commands incrementally, in linear time
- Raises events for each RESP data type, for each request (`RequestReceived`), and per batch (`RequestsParsed`)
- Handles client connections, disconnections, and protocol errors

### 2. RespInterface (High-level API)
- Wraps RespListener with additional functionality
- Provides both event handlers and functional handlers
- Includes authentication support
- The `Func<..., string>` handlers' return values are ignored: write replies to `ClientInfo.Stream`

### 3. Storage Layer (Application-specific)
- You implement your own storage logic
- Built-in `RedisValue` base class with expiration support
- Sample implementations show in-memory storage

## Building Your Own Redis Server

### Basic Server with RespListener

```csharp
using RedisResp;

RespListener listener = new RespListener(6379, new RespListenerSettings { Framing = RespFramingEnum.Redis });

// Handle commands (multibulk or inline, like SET key value)
listener.ArrayReceived += (sender, e) =>
{
    if (e.Arguments != null && e.Arguments.Count >= 1)
    {
        string command = Encoding.ASCII.GetString(e.Arguments[0]).ToUpperInvariant();
        Console.WriteLine($"Received command: {command}");
        // Implement your command handling here; see "Sending Responses to Clients"
    }
};

// Handle client connections
listener.ClientConnected += (sender, e) => 
    Console.WriteLine($"Client connected: {e.GUID}");

await listener.StartAsync();
Console.WriteLine("Server running on port 6379");
Console.ReadKey();
```

### Using RespInterface for Enhanced Features

```csharp
using RedisResp;

RespListener listener = new RespListener(6379);
RespInterface respInterface = new RespInterface(listener);

// Traditional event-driven approach
respInterface.ArrayReceived += HandleRedisCommand;

// Or functional approach. The returned string is ignored: write replies to ClientInfo.Stream.
respInterface.ArrayHandler = (e) =>
{
    HandleRedisCommand(respInterface, e);
    return null;
};

await respInterface.StartAsync();
```

### Implementing Redis Commands

Based on the Sample.RedisInterface project, here's how to handle basic commands:

```csharp
private static readonly ConcurrentDictionary<string, RedisValue> _storage = new();

private async void HandleRedisCommand(object sender, RespDataReceivedEventArgs e)
{
    if (e.Value is not object[] args || args.Length == 0) return;
    
    string command = args[0].ToString().ToUpper();
    string response = command switch
    {
        "GET" when args.Length >= 2 => HandleGet(args[1].ToString()),
        "SET" when args.Length >= 3 => HandleSet(args[1].ToString(), args[2].ToString()),
        "DEL" when args.Length >= 2 => HandleDel(args[1].ToString()),
        "EXISTS" when args.Length >= 2 => HandleExists(args[1].ToString()),
        "KEYS" when args.Length >= 2 => HandleKeys(args[1].ToString()),
        "MSET" when args.Length >= 3 => HandleMset(args),
        "MGET" when args.Length >= 2 => HandleMget(args),
        "INCR" when args.Length >= 2 => HandleIncr(args[1].ToString()),
        "INCRBY" when args.Length >= 3 => HandleIncrBy(args[1].ToString(), args[2].ToString()),
        "DECR" when args.Length >= 2 => HandleDecr(args[1].ToString()),
        "HMSET" when args.Length >= 4 => HandleHmset(args),
        "PING" => "+PONG\r\n",
        "FLUSHDB" => HandleFlushDB(),
        _ => "-ERR unknown command\r\n"
    };
    
    // Send response back to client
    await SendResponseAsync(e.ClientGUID, response);
}

private async Task SendResponseAsync(Guid clientGuid, string response)
{
    ClientInfo client = _listener.RetrieveClientByGuid(clientGuid);
    if (client == null) return;
    byte[] data = Encoding.UTF8.GetBytes(response);
    await client.Stream.WriteAsync(data, 0, data.Length);   // the TLS stream on a TLS listener
}

private string HandleGet(string key)
{
    if (_storage.TryGetValue(key, out var value) && !value.IsExpired && value is StringValue stringVal)
    {
        return $"${stringVal.Value.Length}\r\n{stringVal.Value}\r\n";
    }
    return "$-1\r\n"; // null
}

private string HandleSet(string key, string value)
{
    _storage[key] = new StringValue(value);
    return "+OK\r\n";
}
```

## Custom Storage Backends

The library includes a `StorageBase` abstract class in Redish.Server for implementing custom storage:

```csharp
using Redish.Server.Storage;

public class CustomStorageDriver : StorageBase
{
    public override RedisValue this[string key] 
    { 
        get => GetFromYourStorage(key);
        set => SaveToYourStorage(key, value);
    }
    
    public override bool TryAdd(string key, RedisValue value)
    {
        // Implement atomic add operation
    }
    
    public override bool Remove(string key)
    {
        // Implement key removal
    }
    
    // Implement other abstract methods...
}
```

## Supported RESP Data Types

The `RespListener` can parse and raise events for:

### RESP2 Types
- **Simple Strings** (`+OK\r\n`) - `SimpleStringReceived` event
- **Errors** (`-ERR message\r\n`) - `ErrorReceived` event  
- **Integers** (`:100\r\n`) - `IntegerReceived` event
- **Bulk Strings** (`$5\r\nhello\r\n`) - `BulkStringReceived` event
- **Arrays** (`*2\r\n$3\r\nSET\r\n$3\r\nkey\r\n`) - `ArrayReceived` event
- **Null** (`$-1\r\n`) - `NullReceived` event

### RESP3 Types  
- **Doubles** (`,1.23\r\n`) - `DoubleReceived` event
- **Booleans** (`#t\r\n`, `#f\r\n`) - `BooleanReceived` event
- **Big Numbers** (`(123456789\r\n`) - `BigNumberReceived` event
- **Blob Errors** (`!5\r\nerror\r\n`) - `BlobErrorReceived` event
- **Verbatim Strings** (`=15\r\ntxt:hello world\r\n`) - `VerbatimStringReceived` event
- **Maps** (`%1\r\n+key\r\n+value\r\n`) - `MapReceived` event
- **Sets** (`~2\r\n+a\r\n+b\r\n`) - `SetReceived` event
- **Attributes** (`|1\r\n+attr\r\n+val\r\n`) - `AttributeReceived` event
- **Push** (`>2\r\n+pubsub\r\n+message\r\n`) - `PushReceived` event

## Request Framing and Inline Commands

`RespListenerSettings` configures how requests are read. Pass it to the constructor:

```csharp
RespListenerSettings settings = new RespListenerSettings
{
    Framing = RespFramingEnum.Redis,   // frame requests exactly as Redis 8 does
    MaxBulkLength = 64 * 1024 * 1024   // refuse bulk strings above 64 MiB (default 512 MiB, as Redis)
};
RespListener listener = new RespListener(6379, settings);
await listener.StartAsync();
```

There are two framing modes:

- **`Typed`** (the default): every RESP2 and RESP3 value raises its typed event, as in earlier versions. A
  connection that starts a message with a byte that is not a RESP type prefix sends an inline command.
- **`Redis`**: requests are framed as Redis frames them: a multibulk (`*`) of bulk strings, or an inline command.
  Use it for a server that clients talk to.

**Inline commands** (what `telnet`, `nc`, and `redis-benchmark -t ping_inline` send, such as `PING\r\n` or
`SET k "a b"\n`) are parsed with Redis 8.12.1's rules: arguments are split on whitespace; double quotes take
`\n`, `\r`, `\t`, `\b`, `\a`, `\\`, `\"`, and `\xHH` escapes; single quotes take only `\'`; a line ends at LF
with an optional CR before it; empty lines are ignored. An inline command raises `ArrayReceived` like a multibulk
request, with `IsInline = true`.

Every request also carries its arguments as exact bytes:

```csharp
listener.ArrayReceived += (sender, e) =>
{
    if (e.Arguments == null) return;                  // a typed array that is not all bulk strings
    string command = Encoding.ASCII.GetString(e.Arguments[0]);
    byte[] value = e.Arguments.Count > 2 ? e.Arguments[2] : null;   // binary-safe
};
```

`Arguments` is set for requests (a multibulk of bulk strings, or an inline command), and null for other typed
arrays. `Value` still holds strings (Latin-1, one character per byte) unless `DecodeValues` is false.
`DataReceived` is raised once for every dispatched message, after its typed event.

## Protocol Errors

A malformed request gets Redis's exact error reply after the replies to every earlier request, and the
connection is closed. Nothing the client sent after the bad bytes is read.

| Input | Reply |
|---|---|
| Unbalanced quotes in an inline command | `-ERR Protocol error: unbalanced quotes in request` |
| An inline line over 64 KiB | `-ERR Protocol error: too big inline request` |
| A multibulk count that is not a number, or above `MaxMultibulkLength` | `-ERR Protocol error: invalid multibulk length` |
| A multibulk element that is not a bulk string | `-ERR Protocol error: expected '$', got 'X'` |
| A bulk length that is not a number, is negative, or is above `MaxBulkLength` | `-ERR Protocol error: invalid bulk length` |
| A count or length line over 64 KiB | `-ERR Protocol error: too big mbulk count string` / `too big bulk count string` |
| Before authentication: more than 10 elements, or a bulk over 16 KiB | `-ERR Protocol error: unauthenticated multibulk length` / `unauthenticated bulk length` |

Every protocol error raises `ProtocolError` (on `RespListener` and `RespInterface`). If no subscriber sets
`Handled`, the listener writes `e.Reply` and closes the connection. A host that answers requests asynchronously
(for example from a queue) must set `Handled` and send the reply itself, after its replies to the earlier
requests, or the error could overtake them:

```csharp
listener.ProtocolError += (sender, e) =>
{
    e.Handled = true;
    Guid client = e.ClientGUID;
    byte[] reply = e.Reply;
    outbound.Enqueue(client, async stream =>
    {
        await stream.WriteAsync(reply);              // after the replies already queued for this client
        listener.DisconnectClientByGuid(client);
    });
};
```

If a host that set `Handled` does not close the connection within `ProtocolErrorCloseTimeout` (default 30
seconds), the listener closes it and logs a warning.

**`POST` and `Host:`**: a request whose command is `POST` or `Host:` (any case) closes the connection with no
reply, as Redis does to stop cross-protocol attacks from web browsers. `ProtocolError` is raised with
`Kind = SecurityWarning`, and Redis's warning is logged at most once a minute per listener. Set
`CloseOnCrossProtocolCommands = false` to dispatch them instead.

### Limits

| Setting | Default | Meaning |
|---|---|---|
| `MaxBulkLength` | 536,870,912 (512 MiB) | Largest bulk string accepted. Read on every header, so it can change at runtime. |
| `MaxBulkLengthProvider` | null | A function that returns the limit, for a host that follows its own configuration (Redis's `proto-max-bulk-len`). |
| `MaxMultibulkLength` | 2,147,483,647 | Most elements in one request. |
| `AuthenticationRequired` | null | `Func<Guid, bool>`: when it returns true for a connection, the unauthenticated limits apply (10 elements, 16 KiB bulk strings). |
| `ValidateBulkTerminator` | false | Require CRLF after every bulk payload. Redis skips those two bytes without checking them. |
| `DecodeValues` | true | Build `Value` strings for requests. Turn off when you read `Arguments` or `RequestReceived` only. |
| `RetainMessageBytes` | true | Keep `MessageBytes`, the wire bytes of each message. |
| `ListenAddress` | `IPAddress.Any` | The address to bind. `IPAddress.IPv6Any` accepts IPv4 too. |
| `ListenBacklog` | 512 | Pending connections the operating system queues. |
| `NoDelay` | true | Set `TCP_NODELAY` on accepted connections. |

A bulk string of 16 KiB or more is received into an array of its declared length, straight from the socket
when nothing else is buffered, and handed to `Arguments` without another copy. Parsing is linear in the request
size: 100,000 arguments parse in about 7 ms.

## Sending Responses to Clients

Write bytes to `ClientInfo.Stream`: it is the `SslStream` on a TLS listener and the socket's stream otherwise.
Do not encode binary values as strings. `RespReplyBuffer` builds replies in a pooled buffer; flush it once per
batch from `RequestsParsed`, which is raised after the last message parsed from one read:

```csharp
ConcurrentDictionary<Guid, RespReplyBuffer> buffers = new ConcurrentDictionary<Guid, RespReplyBuffer>();

listener.ArrayReceived += (sender, e) =>
{
    RespReplyBuffer buffer = buffers.GetOrAdd(e.ClientGUID, _ => new RespReplyBuffer());
    string command = Encoding.ASCII.GetString(e.Arguments[0]).ToUpperInvariant();
    if (command == "PING") buffer.AppendSimpleString("PONG");
    else if (command == "ECHO" && e.Arguments.Count == 2) buffer.AppendBulk(e.Arguments[1]);
    else buffer.AppendError("ERR unknown command '" + command + "'");
};

listener.RequestsParsed += (sender, e) =>
{
    if (buffers.TryGetValue(e.ClientGUID, out RespReplyBuffer buffer) && buffer.Length > 0)
        buffer.FlushAsync(e.Client.Stream).AsTask().GetAwaiter().GetResult();   // one write per batch
};

listener.ClientDisconnected += (sender, e) =>
{
    if (buffers.TryRemove(e.GUID, out RespReplyBuffer buffer)) buffer.Dispose();
};
```

`WriteBulkAsync(stream, value)` writes a bulk reply of 64 KiB or more straight from your array, with no copy
into the buffer. The array must not change until the returned task completes.

### Requests without copies

`RequestReceived` is raised for every request before `ArrayReceived`, with a `RespRequest` that reads the
arguments where they lie in the receive buffer:

```csharp
listener.RequestReceived += (sender, e) =>
{
    RespRequest request = e.Request;
    ReadOnlySpan<byte> command = request[0];
    if (request.Count == 3 && command.SequenceEqual("SET"u8))
    {
        string key = Encoding.UTF8.GetString(request[1]);
        byte[] value = request.TryTakeOwned(2, out byte[] owned) ? owned : request.ToArray(2);
        store[key] = value;
    }
};
```

A `RespRequest` is valid until `RequestsParsed` for its batch; reading it later throws
`InvalidOperationException`. `TryTakeOwned` hands over an argument that was received into its own array (bulk
strings of 16 KiB or more) without copying. With only `RequestReceived` subscribed (no `ArrayReceived` or
`DataReceived`), the library allocates nothing per request. `RespRequestReader` is the same parser for hosts
that read their own sockets.

## TLS

```csharp
RespListenerSettings settings = new RespListenerSettings();
settings.Tls.Enabled = true;
settings.Tls.Certificate = new X509Certificate2("server.pfx", "password");
settings.Tls.HandshakeTimeoutMs = 10000;            // default
RespListener listener = new RespListener(6380, settings);
await listener.StartAsync();                         // throws if the certificate is missing or has no private key
```

- The handshake runs before `ClientConnected`. A connection whose handshake fails or times out raises no
  events; it is counted in `redisresp.tls.handshake.errors`.
- A PROXY v2 header, when enabled, comes before the handshake.
- `ClientCertificateRequired` and `ClientCertificateValidation` turn on client certificates;
  `ClientInfo.RemoteCertificate` holds the client's. `ClientInfo.IsTls` says whether a connection uses TLS.
- `EnabledProtocols` defaults to `SslProtocols.None`, which lets the operating system choose.

## Managing Connections

- `RetrieveClients()` and `RetrieveClients(predicate)` return a snapshot of the connections.
- `ClientInfo.Metadata` is a per-connection dictionary for the host (a tenant, a user name).
- `DisconnectClients(predicate, reason)` closes every matching connection and returns the count, for example
  `listener.DisconnectClients(c => Equals(c.Metadata["tenant"], "a"), "revoked")`.
- `DisconnectClientAsync(guid, finalReply, flushTimeout)` sends a last reply (such as `-ERR revoked\r\n`) and
  then closes the connection.
- `ClientInfo.Closed` is a task that completes when the connection is closed, by either side or by `Stop`.
- `ClientInfo.LocalEndPoint` is the address the client connected to (the PROXY header's destination when one
  was sent).
- `ClientDisconnected` is raised exactly once per connection, never under the listener's lock, and `Stop` waits
  for every connection to close.

## Client Compatibility

Notes from testing real clients against servers built on this library:

- **redis-benchmark** opens 50 connections by default (`-c`), so do not cap connections below that. It takes its
  password from `-a` and its user from `--user`, not from `REDISCLI_AUTH`. At start it sends
  `CONFIG GET save` and `CONFIG GET appendonly` and prints a `WARNING` line when the reply lacks them; answer
  both. `-t ping_inline` sends inline commands.
- **redis-py** and **ioredis** send `AUTH <user> <password>` when a user name is configured, and redis-py with
  `protocol=3` sends `HELLO 3`. A server that authenticates should accept `AUTH <password>`,
  `AUTH <user> <password>`, and `HELLO 3 AUTH <user> <password>`, and treat the user `default` as no user.
- Clients probe the server when they connect (`HELLO`, `CLIENT SETNAME`, `CLIENT SETINFO lib-name` and
  `lib-ver`, `COMMAND`, `COMMAND DOCS`, `CONFIG GET`, `INFO`). Answer with real values or Redis's exact errors.
- **StackExchange.Redis** subscribes to `__Booksleeve_MasterChanged` on a second connection when it connects,
  unless `configChannel=` is set empty; a server without `SUBSCRIBE` makes it wait out its connect timeout. It
  sends `SELECT <db>` after any command it does not know, which undoes a custom command that changes
  per-connection state; clients opt out with `CommandMap.Create(new HashSet<string> { "SELECT" }, false)`.

## Host Tuning for Large Values

In .NET, arrays of 85,000 bytes or more go on the large object heap, and allocating there drives gen2
collections. A host that stores values received as arrays should consider raising the threshold in its
project file:

```xml
<ItemGroup>
  <RuntimeHostConfigurationOption Include="System.GC.LOHThreshold" Value="1114112" />
</ItemGroup>
```

It can be overridden with `DOTNET_GCLOHThreshold`. In PepperX's benchmarks, 1,114,112 bytes (1.0625 MiB, which
keeps a 1 MiB value and its array header below it) took 1 MiB `GET`s from 1.55x to 1.92x of Redis's throughput and
p99 latency from 42 ms to 14 ms, for about 0.8 GB more working set under that load.

## RedisValue Types

The library defines these value types in `RedisValueType` enum:

```csharp
public enum RedisValueType
{
    String,     // Basic string values
    Hash,       // Hash maps  
    List,       // Ordered lists
    Set,        // Unordered sets
    SortedSet,  // Scored sorted sets
    Json,       // JSON documents
    Stream      // Redis streams
}
```

Each `RedisValue` has automatic expiration support with `ExpiresAt`, `IsExpired`, and `SetExpiration()` methods.

## Sample Projects

The repository includes several working examples:

- **Redish.Server** - Full-featured Redis server with authentication and advanced data types
- **Sample.RedisInterface** - Basic Redis server using `RespInterface` 
- **Sample.RedisServer** - Alternative implementation example
- **Test.StackExchangeRedis** - Compatibility testing with StackExchange.Redis client

## Testing Your Server

Test with redis-cli:

```bash
redis-cli -h localhost -p 6379
127.0.0.1:6379> SET mykey "Hello"
OK
127.0.0.1:6379> GET mykey
"Hello"
127.0.0.1:6379> MSET key1 "value1" key2 "value2"
OK
127.0.0.1:6379> MGET key1 key2
1) "value1"
2) "value2"
127.0.0.1:6379> SET counter 10
OK  
127.0.0.1:6379> INCR counter
(integer) 11
127.0.0.1:6379> INCRBY counter 5
(integer) 16
127.0.0.1:6379> DECR counter
(integer) 15
127.0.0.1:6379> HMSET user name "John" age "30"
OK
127.0.0.1:6379> PING
PONG
```

Or run the test projects:

```bash
cd Test.StackExchangeRedis
dotnet run
```

Inline commands work too:

```bash
printf 'PING\r\nECHO "hello world"\r\n' | nc 127.0.0.1 6379
redis-benchmark -h 127.0.0.1 -p 6379 -t ping_inline,ping_mbulk,set,get -q
```

### The library's test suite

```bash
docker compose -f docker/compose.test.yaml up -d --wait   # optional: redis:8.12.1 on 127.0.0.1:6391
cd src
dotnet run --project Test.Automated                       # or: dotnet test Test.Xunit / Test.Nunit
```

The request framing vectors run against the pinned Redis first, when it is reachable (set `REDISRESP_TEST_REDIS`
to use another endpoint), and then against the library. Set `REDISRESP_TEST_SUITES` to a comma-separated list of
suite ids to run only those. Time and allocation limits apply to Release builds.

## Build Requirements

- .NET 8.0 SDK
- Core library depends only on Microsoft BCL packages (System.Diagnostics.DiagnosticSource, System.Text.Encoding.CodePages)
- Redish.Server uses SerializationHelper (2.1.0), SyslogLogging (2.3.1), and Radiant (0.1.2)
- Tests use Touchstone 0.2.0 with xUnit and NUnit 5 adapters

## Project Structure

```
src/
├── RedisRespServer/           # Core library (RespListener, RespInterface, RespTelemetry)
├── Redish.Server/            # Full Redis server implementation (Telemetry/ holds its instrumentation)
├── Sample.RedisInterface/    # Basic example server
├── Sample.RedisServer/       # Alternative example
├── Test.Shared/              # Touchstone test suites (run by Test.Automated, Test.Xunit, Test.Nunit)
└── Test.StackExchangeRedis/  # Compatibility tests
dashboard/                    # Web dashboard (React) and its Node.js backend
docker/                       # compose.yaml (Redish + observability stack), compose.test.yaml (pinned Redis for tests), Prometheus, Tempo, Grafana provisioning
assets/grafana/               # Grafana dashboard JSON
```

## License

This project is licensed under the MIT License - see the [LICENSE.md](../LICENSE.md) file for details.

---

**Build your own Redis-compatible server in minutes!** ⚡