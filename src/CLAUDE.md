# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

### Build the solution
```bash
dotnet build
```

### Run the test suite
Tests are defined once as framework-agnostic Touchstone descriptors in **Test.Shared** and can be run through any of three hosts:
```bash
# Console runner (tabular output, non-zero exit on failure) - optionally pass a JSON results path
dotnet run --project Test.Automated

# xUnit adapter
dotnet test Test.Xunit

# NUnit adapter
dotnet test Test.Nunit
```

### Dashboard backend tests
```bash
cd ../dashboard && npm test   # node --test over server/*.test.js (never point it at server/, which would start index.js)
```

### Clean build artifacts
```bash
dotnet clean
```

### Build in Release mode
```bash
dotnet build --configuration Release
```

## Project Architecture

This is a .NET 8.0 solution implementing a Redis RESP (Redis Serialization Protocol) server listener with event-driven architecture:

### Core Components

**RedisRespServer project** - Main library containing:
- `RespListener.cs` - TCP server: accept loop, PROXY header, TLS handshake, client registry and connection API,
  and dispatch of parsed messages to events (typed events, `RequestReceived`, `RequestsParsed`, `ProtocolError`)
- `RespConnectionHandler.cs` (internal) - one connection's read loop: pooled receive buffer, direct receive into
  large bulk strings, batches, the 64 KiB line limit, and protocol error replies and closes
- `RespFrameParser.cs` (internal) - the incremental byte parser for both framings (`RespFramingEnum`): inline
  commands with Redis's sdssplitargs rules, multibulk requests into pooled `RespRequest` views, and typed RESP2/RESP3
  values. `RespWire.cs` holds Redis's integer parsing, error texts, and constants. `RespRequestReader.cs` is its
  public copy-out wrapper
- `RespListenerSettings.cs` / `RespTlsSettings.cs` - framing, limits, socket, and TLS settings (validated in setters)
- `RespReplyBuffer.cs` - pooled reply builder for hosts
- `RespDataType.cs` and the `...EventArgs.cs` files - data types and event arguments (one type per file)

The framing rules are normative in `../archive/BUG_FROM_PEPPERX.md` (Redis 8.12.1 behavior). When changing the parser, run
the `RespInlineProtocol` suite with the pinned Redis up (`docker compose -f ../docker/compose.test.yaml up -d --wait`)
so each vector is checked against Redis too.

**Redish.Server project** - the Redis-compatible server built on the library:
- `RedishServer.cs` - dispatch: for each request, resolve its `Commands/CommandTable` entry, check the argument count,
  authentication, and permissions (`CheckAccess`, in Redis's order), select the connection's logical database
  (`Storage/KeyspaceRouter`), lock the keys the command names (`Storage/KeyLockTable`, 4,096 stripes), run the handler,
  and mark written keys. `OnRequestsParsed` commits storage, then writes the batch's replies.
- `Commands/CommandTable.cs` - generated from Redis 8.12.1's `COMMAND INFO` (arity, flags, key positions, ACL
  categories). **Every command added to the dispatch switch needs an entry here** (copy it from `COMMAND INFO` on the
  pinned Redis); a command without one is answered as unknown. `RedishCommandTable` checks the table against Redis.
- `Security/` - `AclUserStore` and `AclUser` (users from `redish.json` `Authentication`, Redis ACL rules),
  `GlobMatcher` (Redis's glob rules). `Handlers/AclHandler.cs` serves `ACL`.
- `Storage/` - `StorageBase`, `DictionaryStorage` (RAM), and `Sqlite/` (`SqliteStore`: one file, a writer
  connection, pooled readers, LRU cache shards from the Caching library, pending writes committed per batch;
  `SqliteKeyspace`: one logical database). Lock order is the store's writer lock, then key stripes: never call
  `Clear` (FLUSHDB/FLUSHALL) while holding key stripes. Storage `Dispose` never clears SQLite data
  (`ReleaseContents` is a no-op there).

**Touchstone test projects** - Runner-agnostic test infrastructure:
- `Test.Shared` - The single source of truth. Defines every test case as a Touchstone `TestSuiteDescriptor`/`TestCaseDescriptor` (no test-framework dependency). Covers the RedisRespServer library (RESP2/RESP3 parsing, negative/malformed input, listener lifecycle, client connections, RespInterface, stress) and the Redish.Server platform (model types, storage engine, and end-to-end command dispatch against an in-process server).
- `Test.Automated` - Touchstone CLI/console runner over `Test.Shared`.
- `Test.Xunit` - Touchstone xUnit adapter (one xUnit test per descriptor).
- `Test.Nunit` - Touchstone NUnit adapter (one NUnit test per descriptor).

**Interactive console apps** (kept for manual use, not automated tests): `Sample.RedisServer`, `Sample.RedisClient`, `Sample.RedisInterface`, and `Test.StackExchangeRedis` (interactive REPL against a running server).

### Key Architecture Details

- **Event-driven design**: RespListener raises specific events for each RESP data type received
- **Multi-client support**: Server handles multiple concurrent TCP connections with unique client IDs
- **Asynchronous processing**: All network operations use async/await patterns
- **Thread-safe**: Client collection and message logging use proper locking
- **Runner-agnostic tests**: Test logic lives once in `Test.Shared` (Touchstone descriptors) and runs unchanged via the console runner, xUnit, or NUnit

### RESP Protocol Support

The server parses and handles all standard RESP data types:
- Simple Strings (`+OK\r\n`)
- Errors (`-Error message\r\n`) 
- Integers (`:1000\r\n`)
- Bulk Strings (`$6\r\nfoobar\r\n`)
- Arrays (`*2\r\n$3\r\nfoo\r\n$3\r\nbar\r\n`)
- Null values (`$-1\r\n` or `*-1\r\n`)

### Development Notes

- Default listening port is 6379 (Redis standard); integration tests bind to OS-assigned ephemeral ports to avoid collisions
- Server uses event handlers for different RESP message types - subscribe to specific events based on needs
- Nullable reference types are disabled in the library and tests
- `Test.Automated` honours `REDISRESP_TEST_SUITES` (comma-separated suite ids) to run selected suites, and
  `REDISRESP_TEST_REDIS` (`host:port`) to point the Redis-compared suites at a reference Redis other than 127.0.0.1:6391
- Redish command suites run in both storage modes: `ServerFixture.StartAsync(StorageModeEnum.Sqlite)` uses a temporary
  database file deleted on dispose, and the SQLite copies of a suite have a `.Sqlite` id suffix
- Timing and allocation limits in tests apply in Release builds only (`#if DEBUG`); run `dotnet run -c Release --project Test.Automated` before a release
- Test.Shared sees the library's internals (`InternalsVisibleTo`), for example `ClientInfo.ReceiveBufferBytes`
- The Touchstone console runner (`Test.Automated`) provides tabular output with per-test timing and a pass/fail summary

## Telemetry

See `../TELEMETRY.md` for the full catalog. Key rules when changing code:

- Library (`RedisRespServer`): emit only through the BCL. Names live in `RespTelemetry` (public, stable); instruments and
  best-effort recording helpers live in the internal `RespInstrumentation`. Never add an OpenTelemetry SDK or Radiant reference.
- Redish.Server: names in `Telemetry/RedishTelemetry.cs`, instruments in `Telemetry/RedishInstrumentation.cs`, and the single
  Radiant host in `Telemetry/RedishTelemetryHost.cs` (created in `Program.cs`, disposed on shutdown). New commands must be added
  to the bounded operation list in `RedishInstrumentation`; otherwise they report as `UNKNOWN`.
- Labels must be bounded. Ids, keys, values, and free-form text go on spans only, or nowhere. Recording must never throw.
- Grafana dashboards in `../assets/grafana/` query Prometheus series names (`redish_commands_total`, and so on). Keep them
  in sync when renaming anything, and keep `metric_name_validation_scheme: legacy` in `../docker/prometheus.yaml`.
- Telemetry tests live in `Test.Shared/Suites/RespTelemetrySuite.cs` and `RedishTelemetrySuite.cs` (BCL listeners via
  `Infrastructure/TelemetryCapture.cs`).

## Code Style and Implementation Rules

These rules must be followed STRICTLY for all code files to maximize consistency and maintainability:

### File Organization

1. **Namespace and Using Statements**:
   - The namespace declaration should always be at the top
   - Using statements should be contained INSIDE the namespace block
   - All Microsoft and standard system library usings should be first, in alphabetical order
   - Other using statements should follow, in alphabetical order

2. **Class Region Organization**:
   - Code files containing classes should always be organized with these five regions in order:
     - `#region Public-Members`
     - `#region Private-Members` 
     - `#region Constructors-and-Factories`
     - `#region Public-Methods`
     - `#region Private-Methods`
   - There should always be an extra line break before and after each region

### Code Structure Example

```csharp
namespace ProjectName
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Threading.Tasks;

    public class ExampleClass
    {

        #region Public-Members

        public int PublicProperty { get; set; }

        public event EventHandler<EventArgs> PublicEvent;

        #endregion


        #region Private-Members

        private readonly object _lockObject = new object();
        private Dictionary<string, object> _privateField;

        #endregion


        #region Constructors-and-Factories

        public ExampleClass()
        {
            _privateField = new Dictionary<string, object>();
        }

        public static ExampleClass CreateInstance()
        {
            return new ExampleClass();
        }

        #endregion


        #region Public-Methods

        public void PublicMethod()
        {
            // Implementation
        }

        #endregion


        #region Private-Methods

        private void PrivateMethod()
        {
            // Implementation
        }

        #endregion

    }
}
```

### Documentation Requirements

1. **XML Documentation**:
   - All classes must have XML documentation (`/// <summary>`)
   - All public members (properties, fields, events) must have XML documentation
   - All public methods must have XML documentation
   - All constructors must have XML documentation
   - Include `<param>` tags for all parameters
   - Include `<returns>` tags for methods with return values
   - Include `<exception>` tags for methods that can throw exceptions

2. **File Organization**:
   - Each code file must contain exactly ONE entity (class, enum, interface, struct, etc.)
   - Files containing multiple entities must be split into separate files
   - File names should match the entity name (e.g., `MyClass.cs` contains `class MyClass`)

### Documentation Example

```csharp
namespace ProjectName
{
    using System;

    /// <summary>
    /// Represents a sample class that demonstrates proper documentation.
    /// </summary>
    /// <remarks>
    /// This class provides example functionality and serves as a template
    /// for documenting other classes in the codebase.
    /// </remarks>
    public class ExampleClass
    {

        #region Public-Members

        /// <summary>
        /// Gets or sets the example property value.
        /// </summary>
        /// <value>An integer representing the example value.</value>
        public int ExampleProperty { get; set; }

        /// <summary>
        /// Occurs when an example event is raised.
        /// </summary>
        public event EventHandler<EventArgs> ExampleEvent;

        #endregion


        #region Constructors-and-Factories

        /// <summary>
        /// Initializes a new instance of the <see cref="ExampleClass"/> class.
        /// </summary>
        /// <param name="initialValue">The initial value for the example property.</param>
        /// <exception cref="ArgumentException">Thrown when initialValue is negative.</exception>
        public ExampleClass(int initialValue)
        {
            if (initialValue < 0)
                throw new ArgumentException("Initial value cannot be negative.", nameof(initialValue));
            
            ExampleProperty = initialValue;
        }

        #endregion


        #region Public-Methods

        /// <summary>
        /// Performs an example operation on the provided input.
        /// </summary>
        /// <param name="input">The input string to process.</param>
        /// <returns>The processed result as a string.</returns>
        /// <exception cref="ArgumentNullException">Thrown when input is null.</exception>
        public string ProcessInput(string input)
        {
            if (input == null)
                throw new ArgumentNullException(nameof(input));
            
            return input.ToUpper();
        }

        #endregion

    }
}
```

### Enforcement

- ALL new code files must follow this structure and documentation requirements
- When editing existing files, refactor them to match this organization if they don't already
- Split any existing files that contain multiple entities into separate files
- Ensure all public APIs are properly documented
- This ensures consistency across the entire codebase and improves maintainability