<img src="https://github.com/jchristn/redisrespserver/blob/main/assets/logo.png?raw=true" width="256" height="256">

# RedisRespServer

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE.md)
[![.NET 8.0](https://img.shields.io/badge/.NET-8.0-purple.svg)](https://dotnet.microsoft.com/download/dotnet/8.0)

A .NET library for building Redis-compatible servers on RESP (the Redis Serialization Protocol). It targets .NET 8.0 and runs on .NET 8 and later. It accepts connections (optionally over TLS or behind a PROXY protocol load balancer), parses requests exactly as Redis does, and raises events; your code supplies the commands, the storage, and the replies.

## Motivation

This library gives C# developers the RESP plumbing of a Redis-compatible service, so they can spend their time on
what the service does rather than on the protocol. It supports three uses:

- **Exploration**: prototype data path ideas, integrations, and new commands without needing a deep understanding
  of Redis's internals or C.
- **Testing**: stand up servers that speak RESP exactly as Redis does, to test clients, proxies, and tools.
- **Production**: build production servers and gateways. The request framing matches Redis 8.12.1 byte for byte,
  parsing is linear-time with no library allocation per request, and the listener supports TLS, PROXY protocol v2,
  connection management, and OpenTelemetry-compatible telemetry.

It is not a replacement for Redis: it implements the protocol, and leaves commands and storage to the server you build
on it.

## Features

- 🚀 **RESP Protocol Support** - RESP2 and RESP3 protocol parsing, linear-time and incremental, with arguments as bytes
- 🧭 **Redis Request Framing** - Redis request framing, inline commands, and Redis's protocol errors, byte for byte as Redis 8.12.1
- 🔒 **TLS** - Optional TLS on the listener, with client certificates
- 📦 **Zero-Copy Requests** - Pooled request views, batch-end events, and a pooled reply buffer: no library allocation per request
- 🔧 **Event-Driven Architecture** - Subscribe to specific RESP data types (arrays, bulk strings, etc.)
- 🏗️ **Modular Design** - Build custom Redis servers with `RespListener` and `RespInterface`
- ⚡ **Async/Await Support** - Non-blocking TCP server with proper async patterns
- 🧵 **Multi-Client Support** - Handle multiple concurrent client connections
- 📊 **Value Model** - A `RedisValue` base class with expiration and a `RedisValueType` enum (String, Hash, List, Set, SortedSet, Json, Stream); Redish.Server implements each type
- 🔐 **Authentication Hooks** - An `Authenticate` callback on `RespInterface` for your AUTH handler, and Redis's limits for unauthenticated connections
- 🔀 **PROXY Protocol v2** - Optional: behind a TCP load balancer, see each client's real address (off by default, trusted proxies only)
- 📈 **Built-in Observability** - OpenTelemetry-compatible metrics and traces from the library (`RedisRespServer` meter and activity source), full metrics, traces, and logs from Redish.Server, and a ready-made Prometheus, Tempo, Loki, and Grafana stack. See [TELEMETRY.md](TELEMETRY.md)

## Testing and Validation

This library and the Redish.Server project specifically have been tested with [redis-cli](https://redis.io/docs/latest/develop/tools/cli/), [redis-benchmark](https://redis.io/docs/latest/operate/oss_and_stack/management/optimization/benchmarks/) (including `PING_INLINE`), [StackExchange.Redis](https://github.com/StackExchange/StackExchange.Redis), [Redis Insight](https://redis.io/insight/), `telnet`, and `nc`.  The request framing is checked byte for byte against Redis 8.12.1 in the test suite.  Please file an issue if you encounter any incompatibilities.

Performance against Redis 8.12.1 (Redish v0.6.0 in RAM mode: 1.17x to 2.24x of Redis's throughput on every workload measured) is documented in [docs/REDIS_PERFORMANCE_COMPARISON.md](docs/REDIS_PERFORMANCE_COMPARISON.md).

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

The server listens on port 6379 and supports 81 commands across strings, hashes, lists, sets, sorted sets, JSON, and
streams, in 16 logical databases. `redish.json` (read from the working directory, and written with defaults when
missing) sets the port, `MaxBulkLength`, `Tls` (a .pfx certificate file and password), users, storage (RAM or
SQLite), logging, and telemetry. See [Redish.Server: users and storage](#redishserver-users-and-storage).

### 2. Using Sample.RedisInterface (Basic Example)

```bash
cd ../Sample.RedisInterface
dotnet run
```

This starts a simple Redis server on port 6379 with basic command support (pass another port as the first
argument).

## Redish.Server: users and storage

### Users and permissions

Users are declared in the `Authentication` section of `redish.json`, and behave as Redis ACL users. The default
settings have one user, `default`, with no password, so every connection starts authenticated, as in Redis.

```json
"Authentication": {
  "Users": [
    { "Name": "default", "Passwords": [ "admin-secret" ] },
    { "Name": "app", "Passwords": [ "app-secret" ], "Commands": [ "+@all", "-@dangerous" ], "KeyPatterns": [ "app:*" ] },
    { "Name": "viewer", "PasswordHashes": [ "<sha-256 hex>" ], "Commands": [ "-@all", "+@read", "+@connection", "+info" ] }
  ]
}
```

| Field | Default | Meaning |
|---|---|---|
| `Name` | `default` | User name (case-sensitive, no spaces). |
| `Enabled` | `true` | A disabled user cannot log in. |
| `NoPass` | `false` | Any password, or none, logs in. When `default` has `NoPass`, connections start authenticated. |
| `Passwords` | `[]` | Plain-text passwords. Prefer `PasswordHashes` in files others can read. |
| `PasswordHashes` | `[]` | SHA-256 of a password as hex, as in Redis's `#<hash>` (`printf %s 'secret' \| shasum -a 256`). |
| `Commands` | `[ "+@all" ]` | Rules applied in order: `+@category`, `-@category`, `+command`, `-command`, and `+container\|subcommand` (for example `+client\|list`). `ACL CAT` lists the categories. |
| `KeyPatterns` | `[ "*" ]` | Glob patterns (Redis rules) for the keys the user may read or write. |

An enabled user needs a password or `NoPass`, and the server refuses to start on an invalid rule, an unknown
command or category, or a duplicate user. Clients authenticate with `AUTH <password>` (as `default`),
`AUTH <user> <password>`, or `HELLO 3 AUTH <user> <password>`. Replies match Redis 8.12.1 byte for byte, and the
order of checks is Redis's: an unknown command or wrong argument count first, then `-NOAUTH Authentication
required.`, then `-NOPERM` for the command, then for each key. Until a connection authenticates, Redis's limits for
unauthenticated clients apply (arrays of up to 10 elements and bulk strings of up to 16 KiB). `ACL WHOAMI`,
`ACL USERS`, `ACL LIST`, and `ACL CAT` work; `ACL SETUSER`, `DELUSER`, `SAVE`, and `LOAD` are refused, because the
settings file is the source of truth. `RESET` returns a connection to the state it had when it connected, and
`CLIENT LIST` shows each connection's `user=`.

### Storage

`Storage.Mode` is `Ram` (the default: every key in memory, lost on restart) or `Sqlite`: every key in a SQLite
database file, with RAM as a bounded cache, so the data set can be larger than memory and survives restarts.

```json
"Storage": {
  "Mode": "Sqlite",
  "Sqlite": {
    "DatabaseFile": "./data/redish.db",
    "CacheMaxBytes": 268435456,
    "CacheShards": 16,
    "Synchronous": "Normal"
  }
}
```

- **Durability.** Changes made by a batch of requests are committed in one SQLite transaction before the batch's
  replies are written, so a client is never told a write succeeded that is not in the file. If a commit fails, the
  batch's replies are discarded and the client is disconnected. With `Synchronous` `Normal` (WAL mode) a committed
  write survives a crash of the process; `Full` also survives an operating system crash or power loss, at the cost of
  a disk sync per commit.
- **Cache.** Values read or written are cached in RAM by the [Caching](https://www.nuget.org/packages/Caching)
  library's LRU cache, split into `CacheShards` shards that together hold at most `CacheMaxBytes` (at least 1 MiB)
  of estimated value size. Evicted values stay in SQLite and are read back on the next access.
- **One server per file.** The server holds `<DatabaseFile>.lock` open while it runs; a second server on the same
  file fails to start. A leftover lock file after a crash is harmless.
- **Expiry.** TTLs are stored with the values and survive restarts; an index finds expired keys without a scan.

In both modes, each command holds locks on the keys it names while it runs, so concurrent commands on one key
(`INCR`, `HSET`, `RPUSH`, ...) never lose an update. `SELECT` switches among `DatabaseCount` logical databases (16 by
default); `FLUSHDB` clears the selected one and `FLUSHALL` clears all. `SCAN` pages through the keys with a real
cursor, `MATCH`, `COUNT`, and `TYPE`: a key present for the whole walk is returned at least once, and exactly once
when nothing changes.

`INFO persistence` reports the mode (`redish_storage_mode:ram` or `sqlite`) and, in SQLite mode, the database path,
file and write-ahead-log sizes, stored rows, pending writes, and the value cache's usage, entries, hits, misses,
evictions, and hit ratio. The dashboard's Overview page shows the same figures.

### Values are bytes

Every value is binary safe and stays a byte array from the request to the reply. String values, hash field values,
list elements, set and sorted-set members, stream field values, and JSON documents are stored as `byte[]`. A handler
takes a value with `RespRequest.TakeArgument`, which hands over the array the library received a value of 16 KiB or
more into, so a large `SET` stores that array with no copy; `GET` appends the stored array to the reply buffer, which
writes a value of 64 KiB or more straight from it. Stored arrays are therefore never changed in place: `APPEND`,
`SETRANGE`, the counters, and every other update store a new array.

Keys stay strings, decoded as Latin-1 (one character per byte, so any key round-trips exactly): they are small, and
are used as dictionary keys, for glob matching, ACL key patterns, lock striping, and the SQLite key column. Hash and
stream field names and stream ids are Latin-1 strings for the same reasons. Set and sorted-set members are bytes,
compared by content; members with equal scores sort by their bytes, as in Redis. Counters and scores are parsed from
the bytes with Redis's rules and error texts (no plus sign, spaces, or leading zeros in an integer; overflow is an
error).

The SQLite value format is unchanged: v0.5.0 wrote values whose characters were bytes as those bytes, which is what
v0.6.0 writes, so existing database files are read as they are.

### Embedding Redish

`RedishServer` can run inside another process. Besides `StartAsync`, `Stop`, and `Dispose`, it offers direct access to
the selected database for string values:

```csharp
using (RedishServer server = new RedishServer(settings, logging))
{
    await server.StartAsync();

    server.Set("image", pngBytes);              // stored as given: do not change the array afterwards
    byte[]? image = server.Get("image");        // the stored array, not a copy: do not change it
    server.Set("greeting", "héllo");              // text is stored as UTF-8
    string? greeting = server.GetString("greeting");

    bool exists = server.Exists("image");
    bool removed = server.Delete("image");
    string[] keys = server.Keys("user:*");
}
```

`Set`, `Delete`, and `FlushDatabase` commit at once. Keys are Latin-1 strings, as clients see them: a key a client
sends as the UTF-8 bytes of `café` is the string `"caf\u00C3\u00A9"` here.

### Dashboard login

The web dashboard (`dashboard/`, image `jchristn77/redish-ui`) logs in with a server address, user name, and
password; the user name and password are optional, for servers that require them. When `REDISH_DASHBOARD_TARGETS`
lists servers, the login page offers them as a list. The backend opens a connection for that browser session only, authenticated as that user, and keeps it in
a server-side session identified by an `HttpOnly`, `SameSite=Strict` cookie; the password is never stored in the
browser. A session closes on logout or after 30 idle minutes.

| Environment variable | Default | Meaning |
|---|---|---|
| `REDISH_DASHBOARD_TARGETS` | `localhost:6379,127.0.0.1:6379` | Servers a login may connect to: comma-separated `host:port`, or `*` for any. `docker/compose.yaml` sets `redish:6379`. |
| `REDISH_DASHBOARD_IDLE_MINUTES` | `30` | Idle time before a session closes. |
| `REDISH_DASHBOARD_SECURE_COOKIES` | `false` | Set to `true` when the dashboard is served over HTTPS. |

The dashboard is available in English, Spanish, Portuguese, French, Italian, German, Chinese, Arabic, Russian, Malay,
Hindi, and Japanese; pick the language from the globe menu on the login page or in the top bar. The Clients page can
disconnect a client (`CLIENT KILL ID`), which needs `@admin` permission on the server. See
[dashboard/I18N.md](dashboard/I18N.md) for how translations are organized and checked.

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

The library provides the first two components; the third is yours:

### 1. RespListener (Low-level TCP + Protocol Parser)
- TCP server listening on a configurable address and port, with optional TLS and PROXY protocol v2
- Parses RESP2/RESP3 messages and inline commands incrementally, in linear time
- Raises events for each RESP data type, for each request (`RequestReceived`), and per batch (`RequestsParsed`)
- Handles client connections, disconnections, and protocol errors

### 2. RespInterface (High-level API)
- Wraps RespListener with additional functionality
- Provides both event handlers and functional handlers
- Holds an `Authenticate` callback (`Func<string, string, bool>`) for your AUTH handler to call
- The `Func<..., string>` handlers' return values are ignored: write replies to `ClientInfo.Stream`

### 3. Storage Layer (Application-specific)
- You implement your own storage logic
- The library provides the `RedisValue` base class with expiration support
- The samples keep keys in memory; Redish.Server keeps them in memory or in SQLite with a RAM cache

## Building Your Own Redis Server

### Basic Server with RespListener

```csharp
using System.Text;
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

// Or functional approach: an Action. Write replies to ClientInfo.Stream (or a RespReplyBuffer).
respInterface.ArrayHandler = (e) => HandleRedisCommand(respInterface, e);

await respInterface.StartAsync();
```

### Implementing Redis Commands

A small key-value server. Commands run on the connection's read loop, in order; replies go into a per-connection
`RespReplyBuffer` that is written once per batch of pipelined requests. Values are stored as bytes, so any value
round-trips exactly:

```csharp
using System.Collections.Concurrent;
using System.Text;
using RedisResp;

public sealed class KeyValueServer
{
    private readonly RespListener _Listener;
    private readonly ConcurrentDictionary<string, byte[]> _Store = new ConcurrentDictionary<string, byte[]>();
    private readonly ConcurrentDictionary<Guid, RespReplyBuffer> _Replies = new ConcurrentDictionary<Guid, RespReplyBuffer>();

    public KeyValueServer(int port)
    {
        _Listener = new RespListener(port, new RespListenerSettings { Framing = RespFramingEnum.Redis, DecodeValues = false });
        _Listener.ClientConnected += (s, e) => _Replies[e.GUID] = new RespReplyBuffer();
        _Listener.ClientDisconnected += (s, e) => { if (_Replies.TryRemove(e.GUID, out RespReplyBuffer b)) b.Dispose(); };
        _Listener.ArrayReceived += (s, e) => Execute(e.Arguments, _Replies[e.ClientGUID]);
        _Listener.RequestsParsed += (s, e) =>
        {
            RespReplyBuffer buffer = _Replies[e.ClientGUID];
            if (buffer.Length > 0) buffer.FlushAsync(e.Client.Stream).AsTask().GetAwaiter().GetResult();
        };
    }

    public Task StartAsync() => _Listener.StartAsync();

    private void Execute(IReadOnlyList<byte[]> args, RespReplyBuffer reply)
    {
        string command = Encoding.ASCII.GetString(args[0]).ToUpperInvariant();
        string key = args.Count > 1 ? Encoding.UTF8.GetString(args[1]) : null;
        switch (command)
        {
            case "PING":
                reply.AppendSimpleString("PONG");
                break;
            case "SET" when args.Count == 3:
                _Store[key] = args[2];
                reply.AppendSimpleString("OK");
                break;
            case "GET" when args.Count == 2:
                if (_Store.TryGetValue(key, out byte[] value)) reply.AppendBulk(value);
                else reply.AppendNullBulk();
                break;
            case "DEL" when args.Count >= 2:
                long removed = 0;
                for (int i = 1; i < args.Count; i++) if (_Store.TryRemove(Encoding.UTF8.GetString(args[i]), out _)) removed++;
                reply.AppendInteger(removed);
                break;
            default:
                reply.AppendError("ERR unknown command '" + command + "'");
                break;
        }
    }
}
```

## Custom Storage Backends

Redish.Server defines a `StorageBase` abstract class (in `Redish.Server.Storage`) for plugging in other storage:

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
    
    public override bool TryRemove(string key, out RedisValue value)
    {
        // Implement key removal
    }
    
    // Also: TryGetValue, TryUpdate, GetAllKeys, Count, Clear, and ContainsKeyInternal
    // Optional: Scan (cursor pages), MarkWritten (a value changed in place), and Commit (save a batch's changes)
}
```

Redish's own drivers are `DictionaryStorage` (RAM) and `SqliteKeyspace` (one logical database in a shared
`SqliteStore`); `KeyspaceRouter` routes each command to its connection's database.

## Supported RESP Data Types

With the default `Typed` framing, `RespListener` parses and raises events for every RESP2 and RESP3 value
(with `Redis` framing, clients send only requests, which raise `ArrayReceived`):

### RESP2 Types
- **Simple Strings** (`+OK\r\n`) - `SimpleStringReceived` event
- **Errors** (`-ERR message\r\n`) - `ErrorReceived` event  
- **Integers** (`:100\r\n`) - `IntegerReceived` event
- **Bulk Strings** (`$5\r\nhello\r\n`) - `BulkStringReceived` event
- **Arrays** (`*2\r\n$3\r\nSET\r\n$3\r\nkey\r\n`) - `ArrayReceived` event
- **Null** (`$-1\r\n`, `*-1\r\n`) - `NullReceived` event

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
- **Null** (`_\r\n`) - `NullReceived` event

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
arrays. A request's `Value` is null unless `DecodeValues` is true, which adds a Latin-1 string (one character per
byte) per argument; read `Arguments` instead.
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
| `DecodeValues` | false | Also give requests a `Value` of Latin-1 strings. Off by default: read `Arguments`, or `RequestReceived` with no copies. |
| `OwnedBulkThreshold` | 16384 | Bulk strings of at least this many bytes (minimum 1024) are received into their own array, which `TakeArgument` hands over without a copy. |
| `RetainMessageBytes` | true | Keep `MessageBytes`, the wire bytes of each message. |
| `ListenAddress` | `IPAddress.Any` | The address to bind. `IPAddress.IPv6Any` accepts IPv4 too. |
| `ListenBacklog` | 512 | Pending connections the operating system queues. |
| `NoDelay` | true | Set `TCP_NODELAY` on accepted connections. |

A bulk string of `OwnedBulkThreshold` bytes or more (16 KiB by default) is received into an array of its declared length, straight from the socket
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

`AppendBulk(byte[])` and `AppendBulk(ReadOnlyMemory<byte>)` copy a value shorter than
`RespReplyBuffer.DirectWriteThreshold` (64 KiB). A longer value is not copied: the buffer holds a reference and
the flush writes it from your memory, in order with the other replies. It must not change until the next flush or
`Clear`, so store values immutably (replace an array instead of changing it in place). `AppendBulk(ReadOnlySpan<byte>)`
always copies. With a value held by reference the written bytes are not contiguous: `HasReferences` is true, and
`WrittenSequence` or `CopyTo` read them.

### Reply writer: RESP3 types and serializers

`RespReplyBuffer` is an `IBufferWriter<byte>`. `BeginBulk()` opens a bulk whose length is written when the scope
is disposed, so a serializer writes straight into the reply. The RESP3 writers follow `Protocol`: in RESP2 they write
what Redis writes (a map as a flat array, a boolean as `:1`/`:0`, a double or big number as a bulk string, null as
`$-1`, no attributes). Doubles are formatted exactly as Redis formats them. After warm-up, replies allocate nothing.

```csharp
RespReplyBuffer reply = new RespReplyBuffer();
reply.Protocol = RespVersionEnum.RESP3;          // after HELLO 3; RESP2 is the default
reply.AppendMapHeader(2);                         // %2 in RESP3, *4 in RESP2
reply.AppendBulk("score"u8);
reply.AppendDouble(1.5);                          // ,1.5 in RESP3, $3 1.5 in RESP2
reply.AppendBulk("doc"u8);
using (RespBulkScope bulk = reply.BeginBulk())    // $<len> written on dispose
using (Utf8JsonWriter json = new Utf8JsonWriter(bulk))
{
    JsonSerializer.Serialize(json, document);
}
reply.Flush(client.Stream);                       // or FlushAsync; WrittenSpan / CopyTo to inspect or forward
```

Also: `AppendSetHeader`, `AppendPushHeader`, `AppendAttributeHeader`, `AppendBoolean`, `AppendNull`,
`AppendNullArray`, `AppendBigNumber`, `AppendVerbatim`, and `ReadOnlySpan<byte>` overloads of `AppendSimpleString`
and `AppendError` (CR and LF rejected).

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
        store[key] = request.TakeArgument(2);   // its own array when large, one exact copy otherwise
    }
};
```

A `RespRequest` is valid until `RequestsParsed` for its batch; reading it later throws
`InvalidOperationException`. `TakeArgument(i)` is the one way to keep an argument: an argument received into its
own array (`OwnedBulkThreshold`, 16 KiB by default) is handed over without a copy, and a shorter one is copied once.
Each argument can be taken once. With only `RequestReceived` subscribed (no `ArrayReceived` or
`DataReceived`), the library allocates nothing per request. `RespInterface` subscribes to the listener's
`ArrayReceived` and `DataReceived` only while one of its own array or data events or handlers is set, so a
`RespInterface` host that reads `RequestReceived` alone gets the same.

### Keeping a request after its batch

`Detach()` turns the view into an `OwnedRespRequest` with the same read API, for a command queue, a worker pool,
`MULTI`, or replication. Small arguments and the wire bytes are copied once into one pooled buffer; arguments of
`OwnedBulkThreshold` bytes or more are moved in without a copy. Dispose it to return the buffer.

```csharp
listener.RequestReceived += (s, e) =>
{
    if (!e.Request.TryDetach(64 * 1024 * 1024, out OwnedRespRequest owned)) return;   // refuse oversized requests
    queue.Add(owned);
};

foreach (OwnedRespRequest request in queue.GetConsumingEnumerable())
{
    using (request)
    {
        ReadOnlySpan<byte> command = request[0];
        // ... execute; request.TakeArgument(2) keeps a value (a large one without a copy)
    }
}
```

### Proxies: parsing caller-owned bytes

`RespRequestReader.TryParse` parses a `ReadOnlySpan<byte>` or `ReadOnlySequence<byte>` the host owns, with the
listener's framing, limits, and errors, and allocates nothing. On `Complete`, `buffer[..consumed]` is the client's
exact bytes, ready to forward, and each `Range` locates an argument in them. On `Incomplete` nothing is consumed and
`BytesNeeded` hints how much more a bulk needs; `NeedMoreRanges` reports how many ranges the request needs.
`TryRead`, which returns copied arguments, is unchanged.

```csharp
RespRequestReader reader = new RespRequestReader(new RespListenerSettings());
Range[] ranges = new Range[16];
RespParseStatusEnum status = reader.TryParse(buffer, out int consumed, out RespProtocolErrorEnum error, ranges, out int count);
if (status == RespParseStatusEnum.NeedMoreRanges) ranges = new Range[count];          // and parse again
else if (status == RespParseStatusEnum.Complete)
{
    ReadOnlySpan<byte> command = buffer[ranges[0]];
    await backend.WriteAsync(memory[..consumed]);                                     // the client's own framing
}
```

Quoted inline arguments (`SET k "a b"`) have no raw bytes of their own: their range covers the token as written,
and `TryGetUnescaped(i, out value)` returns the unescaped value.

### Reading replies (proxies and client tools)

`RespReplyReader` reads RESP2 and RESP3 replies, streamed forms included, incrementally from a span or a
`ReadOnlySequence<byte>`. `consumed` covers one whole reply, so it can be forwarded unchanged. It offers a
zero-allocation token walk (`Tokens`) or a tree (`RespReplyValue`), limits on depth, elements, bulk size, and line
length (each with its own `Error`), and flags push replies. It never throws on malformed input.

```csharp
RespReplyReader reader = new RespReplyReader { MaxBulkLength = 64 * 1024 * 1024 };
while (reader.TryRead(received, out int consumed) == RespReplyStatusEnum.Complete)
{
    ReadOnlySpan<byte> frame = received.Slice(0, consumed);
    if (reader.IsPush) RoutePush(frame); else Forward(frame);
    received = received.Slice(consumed);
}

if (reader.TryRead(buffer, out RespReplyValue value, out int used) == RespReplyStatusEnum.Complete)
    Console.WriteLine(value.Type + " " + value);   // Incomplete: call again with the same bytes plus more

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

- The client registry is lock-free. `RetrieveClientByGuid` and `TryRetrieveClient(guid, out client)` take no
  lock, `ConnectedClientsCount` is a counter, and `RetrieveClients()` and `RetrieveClients(predicate)` return a
  weakly consistent snapshot.
- `ClientConnected` carries the connection: `Client` (the same `ClientInfo` the registry holds, so state can go
  into `Metadata` at connect), `LocalEndPoint` (the socket's own address, so a host with several listeners can
  tell them apart), `IsTls`, `TlsProtocol`, and `ClientCertificate`. `ClientDisconnected` has `LocalEndPoint` too.
  With PROXY protocol, `LocalEndPoint` is still the socket's; the original destination is the header's
  `DestinationEndPoint` (and `ClientInfo.LocalEndPoint`).
- `ClientInfo.Metadata` is a per-connection dictionary for the host (a tenant, a user name).
- `DisconnectClients(predicate, reason)` closes every matching connection and returns the count, for example
  `listener.DisconnectClients(c => Equals(c.Metadata["tenant"], "a"), "revoked")`.
- `DisconnectClientAsync(guid, finalReply, flushTimeout)` sends a last reply (such as `-ERR revoked\r\n`) and
  then closes the connection.
- `ClientInfo.Closed` is a task that completes when the connection is closed, by either side or by `Stop`.
- `ClientInfo.LocalEndPoint` is the address the client connected to (the PROXY header's destination when one
  was sent).
- `ClientDisconnected` is raised exactly once per connection, never under the listener's lock, and `Stop` waits
  up to 5 seconds for the connections to close.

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

Each `RedisValue` carries its expiration: `ExpiresAt`, `IsExpired`, `GetTtl()`, `SetExpiration(seconds)`, and
`RemoveExpiration()`. The concrete types (`StringValue`, `HashValue`, and so on) are in `Redish.Server.Models`; they
hold their values as byte arrays (see [Values are bytes](#values-are-bytes)).

## Sample Projects

The repository includes several working examples:

- **Redish.Server** - Redis-compatible server with 81 commands, users and permissions (Redis ACL semantics),
  RAM or SQLite storage, 16 logical databases, TLS, and telemetry, built on `RespInterface` with Redis framing and
  batched replies
- **Sample.RedisInterface** - Basic Redis server using `RespInterface`
- **Sample.RedisServer** - Basic Redis server using `RespListener` directly
- **Sample.RedisClient** - Interactive RESP client
- **Test.StackExchangeRedis** - Interactive client built on StackExchange.Redis, for checking compatibility by hand

## Testing Your Server

Test with redis-cli:

```bash
redis-cli -h 127.0.0.1 -p 6379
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

Or try the interactive StackExchange.Redis client (from `src`):

```bash
dotnet run --project Test.StackExchangeRedis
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

- .NET 8.0 SDK or later
- Core library depends only on Microsoft BCL packages (System.Diagnostics.DiagnosticSource, System.Text.Encoding.CodePages)
- Redish.Server uses the RedisRespServer package (0.6.0), SerializationHelper (2.1.0), SyslogLogging (2.3.1), and Radiant (0.1.2)
- Tests use Touchstone 0.2.0 (console runner, xUnit 2.9.3 and NUnit 5 adapters) and StackExchange.Redis 3.3.1
- Optional: Docker, for the pinned Redis the protocol tests compare against

## Project Structure

```
src/
├── RedisRespServer/          # Core library (RespListener, RespInterface, RespReplyBuffer, RespTelemetry)
├── Redish.Server/            # Redis-compatible server (Commands/, Security/, Storage/Sqlite/, Telemetry/)
├── Sample.RedisInterface/    # Basic example server on RespInterface
├── Sample.RedisServer/       # Basic example server on RespListener
├── Sample.RedisClient/       # Interactive RESP client
├── Test.Shared/              # Touchstone test suites
├── Test.Automated/           # Console test runner
├── Test.Xunit/               # xUnit adapter
├── Test.Nunit/               # NUnit adapter
└── Test.StackExchangeRedis/  # Interactive StackExchange.Redis client
dashboard/                    # Web dashboard (React) and its Node.js backend
docker/                       # compose.yaml (Redish + observability stack), compose.test.yaml (pinned Redis for tests), Prometheus, Tempo, Grafana provisioning
assets/grafana/               # Grafana dashboard JSON
archive/                      # Completed design documents (Redis framing, the 0.4.0 plan, Redish authentication and persistence)
build-all.sh / build-all.bat  # Build and push the Redish.Server and dashboard images: ./build-all.sh v0.2.0
```

## License

This project is licensed under the MIT License - see the [LICENSE.md](LICENSE.md) file for details.

---

**Build your own Redis-compatible server in minutes!** ⚡