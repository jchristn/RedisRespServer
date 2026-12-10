# Redish: authentication, SQLite storage, and a bounded cache

Status: planned. Target: **Redish 0.2.0** (Redish.Server and the dashboard; images `jchristn77/redish:v0.2.0` and
`jchristn77/redish-ui:v0.2.0`, up from v0.1.1). The `RedisRespServer` library is not expected to change; if it
must, it gets its own minor version and CHANGELOG entry.

Depends on Caching 5.1.6 (`~/Code/Caching/FIXES_FROM_REDISH.md`): O(1) eviction, exact memory accounting for
values changed in place, and an expiration sweep that skips non-expiring entries.

## Goals

1. **Optional authentication** that behaves like Redis. Users, passwords, and permissions live in `redish.json`.
   With the default settings nothing changes: connections are authenticated as `default` automatically.
2. **SQLite storage**, selected in `redish.json`, where SQLite holds the data and RAM is a size-limited cache in
   front of it. Capacity is bounded by disk space, not RAM. RAM mode stays the default and is unchanged apart from
   the fixes below.
3. **Real logical databases**: `SELECT n` gets its own keyspace (today all 16 share one).
4. **Commands are atomic per key**, as in Redis. Today two connections running `INCR` on the same key at once can
   lose an increment.
5. **The dashboard** logs in with a username and password, keeps credentials on the server in a session, and only
   connects to allowed servers.

Out of scope: a Disk (file per key) backend; replication; `ACL SETUSER`/`DELUSER`/`SAVE` at runtime (the file is the
source of truth); storing hash fields or list elements individually (one value must still fit in RAM); `MaxMemory`
for RAM mode.

## 1. Command table

A `CommandTable` (Redish.Server/Commands) describing each of the 75 commands plus the new ones (`FLUSHALL`):

- **ACL categories** (`@read`, `@write`, `@keyspace`, `@string`, `@hash`, `@list`, `@set`, `@sortedset`,
  `@stream`, `@connection`, `@server`, `@admin`, `@dangerous`, `@fast`, `@slow`, `@pubsub`, ...).
- **Key positions**: first key, last key (negative counts from the end), and step, as in Redis's `COMMAND INFO`.
  `MSET` is 1, -1, 2; `RENAME` is 1, 2, 1; `PING` has none.
- **Flags**: `write`, `readonly`, `noauth` (AUTH, HELLO), `keyspace-wide` (FLUSHDB, FLUSHALL).

The categories and key positions are copied from Redis 8.12.1 (`COMMAND INFO`). A test compares the table with the
pinned Redis so it cannot drift. Used by permission checks (section 2), key locks (section 4), and saving (section 5).

## 2. Authentication and permissions

### Settings (`redish.json`)

```json
"Authentication": {
  "Users": [
    { "Name": "default", "Enabled": true, "NoPass": true, "Commands": [ "+@all" ], "KeyPatterns": [ "*" ] },
    { "Name": "app", "Enabled": true, "PasswordHashes": [ "<sha256 hex>" ], "Commands": [ "+@all", "-@dangerous" ], "KeyPatterns": [ "app:*" ] },
    { "Name": "viewer", "Enabled": true, "Passwords": [ "changeme" ], "Commands": [ "+@read", "+@connection", "+info" ], "KeyPatterns": [ "*" ] }
  ]
}
```

Redis semantics, so configurations translate directly:

- A connection starts authenticated as `default` when `default` exists, is enabled, and has `NoPass`. That is the
  default configuration, so authentication is off unless the file says otherwise.
- `AUTH <password>` authenticates as `default`; `AUTH <user> <password>` and `HELLO <proto> AUTH <user> <password>`
  as the named user.
- `Passwords` (plain text, for development) and `PasswordHashes` (SHA-256 hex, as Redis's `#<hash>`) may both be
  given. Plain-text passwords are hashed when settings load. Candidates are hashed and compared in constant time.
- Rules in `Commands` apply in order: `+@all`, `-@all`, `+@category`, `-@category`, `+command`, `-command`.
- `KeyPatterns` are Redis glob patterns (`~pattern` in Redis ACL syntax; `*` is `allkeys`). Every key a command
  names (from the command table) must match one pattern.
- Settings are validated at startup: unknown categories or commands, duplicate users, a user with no password
  and no `NoPass`. Errors stop the server with a clear message.

### Behavior (byte-for-byte as Redis 8.12.1)

- Before authentication only `AUTH`, `HELLO`, and `QUIT` run. Anything else: `-NOAUTH Authentication required.`
- `HELLO` with a protocol version and no `AUTH` while unauthenticated gets Redis's `-NOAUTH HELLO must be called ...`.
- Wrong password, unknown user, or disabled user: `-WRONGPASS invalid username-password pair or user is disabled.`
- `AUTH <password>` when `default` has `NoPass`: Redis's `-ERR AUTH <password> called without any password
  configured for the default user. Are you sure your configuration is correct?`
- A command the user may not run: `-NOPERM User <name> has no permissions to run the '<command>' command`.
  A key outside the user's patterns: `-NOPERM No permissions to access a key`.
- Successful `AUTH` keeps the connection's database and protocol; failure leaves the previous user in place.
- `ACL WHOAMI`, `ACL USERS`, `ACL LIST` (rules rendered in Redis syntax, passwords as `#<hash>`), and
  `ACL CAT [category]` report from the settings. `ACL SETUSER`, `DELUSER`, `SAVE`, and `LOAD` return
  `-ERR ... users are configured in redish.json`.
- `CLIENT LIST` and `CLIENT INFO` show `user=<name>`.
- Until a connection authenticates, `RespListenerSettings.AuthenticationRequired` returns true, so Redis's
  unauthenticated limits apply (arrays over 10 elements, bulk strings over 16,384 bytes). A test checks that a
  pipelined `AUTH` followed by a large command in the same write behaves as Redis.

### Telemetry

- `redish.auth.attempts` (exists) gains `outcome="disabled"`.
- New `redish.auth.rejections` counter with `reason` = `noauth` or `noperm`.
- No user names or keys on metrics. User names may go on spans.

## 3. Logical databases

- `ServerSettings.DatabaseCount` (default 16) becomes real: one keyspace per database.
- Every storage operation carries the connection's selected database. Handlers get the current keyspace from a
  `KeyspaceContext` set by `RedishServer` for the command being run (commands run synchronously on the connection's
  read loop, so the context is per-thread for the duration of the command).
- `FLUSHDB` clears the selected database; new `FLUSHALL` clears all; `DBSIZE`, `KEYS`, `SCAN`, `RANDOMKEY` cover
  the selected database; `INFO keyspace` lists each non-empty database.

## 4. Atomic commands: key locks

- A fixed table of lock stripes (for example 4,096), chosen by a hash of database and key.
- Before a command runs, `RedishServer` takes the stripes for every key the command names, in ascending stripe
  order (no deadlocks). `FLUSHDB` and `FLUSHALL` take every stripe. Commands with no keys take none.
- Locks are held only while the command runs (in memory, plus a SQLite read on a cache miss), never across network
  writes.
- This gives Redis's per-command atomicity in both storage modes, and is what makes the cache safe (section 5).

## 5. SQLite storage

### Settings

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

`Synchronous`: `Normal` (survives a process crash; WAL with `synchronous=NORMAL`) or `Full` (also survives power
loss).

### Schema

```sql
CREATE TABLE meta (name TEXT PRIMARY KEY, value TEXT NOT NULL);           -- schema_version = 1
CREATE TABLE keyspace (
  db         INTEGER NOT NULL,
  key        BLOB    NOT NULL,     -- key bytes (Latin-1 of the key string: byte-exact)
  key_hash   INTEGER NOT NULL,     -- 63-bit FNV-1a of the key bytes, for SCAN cursors
  type       INTEGER NOT NULL,     -- RedisValueType
  expires_at INTEGER NULL,         -- Unix milliseconds
  value      BLOB    NOT NULL,     -- RedisValueCodec encoding
  PRIMARY KEY (db, key)
) WITHOUT ROWID;
CREATE INDEX keyspace_scan    ON keyspace (db, key_hash);
CREATE INDEX keyspace_expires ON keyspace (expires_at) WHERE expires_at IS NOT NULL;
```

- WAL mode, `busy_timeout`, one writer connection (behind a lock), pooled reader connections.
- `RedisValueCodec`: a versioned, length-prefixed binary encoding for each value type. Binary-safe; round-trip
  tested for every type, including empty values, NUL and 0xFF bytes, and large collections.
- A lock file next to the database (`<file>.lock`, opened exclusively) stops two Redish processes from using the
  same database.

### Read and write path

`SqliteStorage : StorageBase` combines three layers, checked in this order:

1. **Pending writes**: values changed by commands whose batch has not been saved yet, including deletions
   (tombstones). Never evicted.
2. **Cache**: Caching `LRUCache`, split into `CacheShards` caches by key hash, each with
   `MaxMemoryBytes = CacheMaxBytes / CacheShards` and a `SizeEstimator` that walks the value. No persistence driver
   (the Caching driver deletes stored data on eviction).
3. **SQLite**: on a miss, the key is read and added to the cache. Expired rows are treated as missing.

Writes:

- Adds, replaces, and deletes through `StorageBase` go to pending writes and the cache.
- Handlers also change values in place (for example `HSET` calls `SetField` on a cached `HashValue`). After a write
  command (command table flag), `RedishServer` marks every key the command names as pending, while still holding its
  key locks. Re-adding the value to the cache updates its size.
- When a batch of requests from a connection is parsed (`RequestsParsed`), its pending keys are written in one SQLite
  transaction **before** the replies are written. A write that has been acknowledged is in the database.
- After the commit, a pending entry is dropped only if it still holds the same value (another connection may have
  changed the key since).
- If the commit fails, the batch's replies are discarded and the connection is closed, the failure is logged and
  counted, and the pending entries stay so the next commit retries them. Clients see a dropped connection, never an
  acknowledgment for a write that was not saved.

Keyspace-wide commands query SQLite and merge pending writes:

- `DBSIZE`: SQLite count, adjusted for pending adds and deletes.
- `KEYS pattern`: rows of the database (narrowed by the pattern's literal prefix), matched with Redish's glob
  matcher, plus pending adds, minus pending deletes.
- `SCAN cursor [MATCH] [COUNT] [TYPE]`: replaces today's single-reply SCAN (which returns every key with cursor 0, in
  both modes). The cursor is a key hash: each page returns keys with `key_hash >= cursor` in hash order, never
  splitting keys that share a hash, and the next cursor is the last hash + 1 (`0` when done). Keys present for the
  whole scan are returned at least once, as Redis guarantees. RAM mode uses the same cursor with an O(n) pass per
  page.
- `RANDOMKEY`: a random hash, then the first key at or after it.
- `FLUSHDB` and `FLUSHALL`: `DELETE` in a transaction, cache and pending entries for the database cleared.

Expiration:

- Lazy: an expired value is treated as missing on access and deleted.
- Active: the existing sweep, in SQLite mode, reads up to 1,000 rows from the `keyspace_expires` index per pass and
  deletes each one that is still expired under its key lock.

### Telemetry

- `redish.storage.commit.duration` (histogram) and `redish.storage.commit.keys` (histogram) per batch commit;
  `redish.storage.errors` (counter, `operation`).
- The Caching meter (`Caching`: hits, misses, evictions, memory) is added to Radiant, so cache behavior shows in
  Prometheus and Grafana.
- The Grafana "Expiration and Storage" dashboard gets commit latency, commit size, cache hit ratio, and cache memory
  panels.

## 6. Dashboard

Today the backend opens a Redis connection for whatever `X-Redis-Connection` header a browser sends, shares one
connection per connection string between all browser sessions, and stores the connection string in localStorage.

- **Login** (`POST /api/session`): connection string, optional username, and password. The backend connects
  (with `AUTH`/`HELLO` through `ioredis` options), and on success creates a session with a random 256-bit ID in an
  `HttpOnly`, `SameSite=Strict` cookie. Errors show Redis's `NOAUTH`/`WRONGPASS` text.
- **Every API call** uses the session's own connection. No credentials in localStorage or request headers;
  localStorage keeps only the last connection string, for convenience.
- **Logout** (`DELETE /api/session`) and an idle timeout (default 30 minutes) close the connection.
- **Allowed targets**: `REDISH_DASHBOARD_TARGETS` (comma-separated `host:port`; `*` allows any). Default
  `localhost:6379,127.0.0.1:6379`; compose sets `redish:6379`.
- **Redaction**: spans, logs, and errors never contain passwords or URLs with credentials.
- **UI**: username and password fields on the login page; the header shows the authenticated user; a session that
  expires returns to login.
- **Tests** (`node --test`): sessions, cookie flags, target allow list, redaction, idle expiry.
- Version 0.2.0 in `package.json`.

## 7. Tests (Touchstone, `src/Test.Shared`)

- **RedishCommandTable**: categories and key positions match the pinned Redis `COMMAND INFO`.
- **RedishAuth**: vectors run against Redish and the pinned Redis (users created there with `ACL SETUSER` for the
  test and removed after), replies compared byte for byte: NOAUTH, WRONGPASS, disabled user, AUTH forms, HELLO AUTH,
  default `NoPass` AUTH error, NOPERM for commands and keys, ACL WHOAMI/USERS/CAT, unauthenticated limits including
  the pipelined AUTH case.
- **RedishAuthSettings**: validation errors, password hashes, plain-text passwords.
- **RedishDatabases**: SELECT isolation, FLUSHDB scope, FLUSHALL, DBSIZE per database.
- **RedishAtomicity**: 8 connections x 1,000 `INCR` on one key gives exactly 8,000; concurrent `HSET` of distinct
  fields loses none; in both storage modes.
- **RedishSqlite**: every type survives a restart byte for byte (including binary values); TTL survives a restart and
  then expires; a `CacheMaxBytes` far below the dataset size still reads every key correctly; an acknowledged write is
  in the database file before the reply arrives; FLUSHDB/FLUSHALL; KEYS/DBSIZE with pending writes; the lock file
  rejects a second server; codec round-trips.
- **RedishScan**: SCAN returns every key exactly once across pages when nothing changes, at least once with concurrent
  changes, MATCH/COUNT/TYPE, cursor 0 at the end; both modes.
- **The existing ServerCommand and ServerCommandExtended suites run in both storage modes** (the fixture takes the
  mode).
- Full suite in Debug and Release, and through xUnit and NUnit; dashboard `npm test`.

## 8. Documentation and release

- README: Redish authentication (settings, Redis-compatible behavior, hashing passwords), storage modes (RAM, SQLite,
  how the cache works, durability), logical databases, dashboard login and allowed targets; corrected claims about
  AUTH.
- CHANGELOG: Redish 0.2.0 entry. TELEMETRY.md: new metrics, Caching meter, dashboard changes.
- `redish.json`, `docker/redish.json`, `docker/redish.compose.json`: new sections. Compose runs Redish with SQLite on
  a named volume, sets `REDISH_DASHBOARD_TARGETS`, and uses the v0.2.0 images.
- `src/CLAUDE.md`: command table, key locks, storage layers.
- New `build-all.sh` (and `build-all.bat`) at the repo root: runs `src/Dockerbuild.sh` and `dashboard/dockerbuild.sh`
  with the given tag.
- Commit and push to main; run `./build-all.sh v0.2.0`; move this file to `archive/`.

## Order of work

1. Caching 5.1.6 (separate repo; published first).
2. Command table and its Redis comparison test.
3. Key locks and logical databases (RAM mode), with the atomicity and database tests.
4. Authentication and permissions.
5. SCAN cursor (both modes).
6. Codec, SQLite storage, cache, batch commits, sweep; the SQLite tests and both-mode command suites.
7. Telemetry and Grafana.
8. Dashboard.
9. Documentation, versions, build-all, release.
