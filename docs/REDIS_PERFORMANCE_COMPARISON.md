# Redish vs Redis: Performance and Capability Comparison

**Status:** Round 2, 2026-12-11: Redish v0.6.0 (values as bytes, RedisRespServer 0.6.0) against Redis 8.12.1, compared
with Round 1.5 (v0.5.0) in [Round 2 results](#round-2-results-redish-v060-against-v050). Round 1 (v0.2.1, 2026-12-10)
follows unchanged below as the record of where Redish started. Every round uses the methodology of PepperX's
`REDIS_PERFORMANCE_COMPARISON.md` (its round R1, scenario S1): PepperX's own `Test.Performance` harness, unmodified, in
the same container and cpuset layout. [Plan to improve Redish performance](#plan-to-improve-redish-performance) marks
which items have shipped.

**Headline (v0.6.0):** in RAM mode Redish now **outperforms Redis on every workload measured**, from **1.17x**
(pipelined) and **1.5x to 1.9x** (small values) to **1.9x to 2.2x** on 64 KiB to 1 MiB values, at about **2.3x Redis's
CPU per operation** (Redis runs one thread here; Redish uses its 4 cores). Storing values as bytes took the 64 KiB
`SET` from 0.83x to **2.24x** of Redis, with p99.9 from 12.0 to 6.2 ms. SQLite mode completes every workload (the
v0.2.1 deadlock is fixed) at **0.06x to 0.45x** of a non-persistent Redis, because each batch commits before its
replies; group commit (P7) is the next item.

**Round 1 headline (v0.2.1):** as built and configured on 2026-12-10, Redish did **1% to 19% of Redis's throughput**
in RAM mode at about **10x the CPU per operation**, and **Sqlite mode deadlocked** as soon as two connections sent
`SET` at the same time (A1). The largest cause was one: every command sent a Debug syslog datagram, because
`Program.cs` never applied `Logging.MinimumSeverity` (A2).

**Versions under test:** Redish.Server 0.2.1 at commit `b361133`, built in Release from a clean `git archive` of that
commit (not the working tree, which another change was editing), and Redis 8.12.1, the version
`docker/compose.test.yaml` pins. Harness: PepperX `src/Test.Performance` at PepperX commit `7cdc8e9`.

---

## Contents

1. [Goals and non-goals](#1-goals-and-non-goals)
2. [What people use Redish for](#2-what-people-use-redish-for)
3. [Comparison matrix](#3-comparison-matrix)
4. [Fairness rules and test environment](#4-fairness-rules-and-test-environment)
5. [Tools](#5-tools)
6. [Workloads](#6-workloads)
7. [Test dimensions and sweeps](#7-test-dimensions-and-sweeps)
8. [Correctness gates](#8-correctness-gates)
9. [Procedure (how to reproduce)](#9-procedure-how-to-reproduce)
10. [Round 1 results](#round-1-results-v021)
11. [Analysis](#analysis)
12. [Plan to improve Redish performance](#plan-to-improve-redish-performance)

---

## 1. Goals and non-goals

**Goals**

- Answer, with numbers we can defend, the question a user asks before choosing Redish: *for the things I use Redis
  for, how much throughput and latency do I give up with Redish, in each storage mode?*
- Measure Redish against the same Redis baseline PepperX used (Redis 8.12.1, no persistence), with the same client,
  workloads, parameters, and layout, so the two projects' numbers can be read side by side.
- Measure what the new SQLite storage costs relative to RAM storage on the same workloads.
- Find where the time goes in Redish's hot path and turn it into a prioritized plan.
- Make the comparison repeatable: one script per tool, results as JSON.

**Non-goals**

- Benchmarking commands Redish does not implement (section 6.2). They appear in the capability table, with no
  numbers.
- Comparing with PepperX, Valkey, Dragonfly, or Garnet.
- A durable-to-durable comparison (Redish Sqlite against Redis with AOF). Sqlite mode is compared with the same
  no-persistence Redis as RAM mode, so its numbers include the full cost of durability; section 3.1 notes the
  fairer pair for a later round.

---

## 2. What people use Redish for

Redish is a Redis-compatible server built on the RedisRespServer library: a development and test stand-in for
Redis, a small cache or session store, and (with `Sqlite`) a single-node store whose data survives restarts. The use
cases below are the subset of PepperX's section 2 that Redish's command set covers.

| # | Use case | Mode | Redis features it relies on | Workloads |
|---|---|---|---|---|
| U1 | **Cache** (look-aside) | Ram, Sqlite | `GET`/`SET`, pipelining, values of every size | `get-set-small`, `pipeline-16`, `cache-aside-realistic`, `set-large`, value-size sweep, `get-hot-key` |
| U2 | **Session store** | Ram, Sqlite | Hashes | `hash-session` |
| U3 | **Counters** | Ram, Sqlite | `INCR` | `incr-hot-key` |
| U7 | **Document store** | Ram, Sqlite | `JSON.GET`/`JSON.SET` | `json-get-set` |
| U12 | **Durable single-node state** | Sqlite | Every write committed before the reply | Every workload above, in Sqlite mode |

Not covered, because Redish lacks the commands: rate limiting with `EXPIRE ... NX`, job queues (`BRPOP`, consumer
groups), leaderboards (`ZREVRANGE`, `ZREVRANK`), real-time fan-out (Redish's `PUBLISH` delivers to nobody), search,
time series, probabilistic structures, vectors, and geo. See section 6.2.

---

## 3. Comparison matrix

### 3.1 Head-to-head scenarios

| ID | Redish | Redis baseline | Why it is a fair pair | Main questions | This round |
|---|---|---|---|---|---|
| **S1-RAM** | `Storage.Mode` `Ram`, 1 node | Redis 8.12.1, `save ""`, `appendonly no` | Both in memory, single node, neither persists. PepperX's S1 | Throughput ratio, latency, CPU and memory per operation | Run |
| **S1-SQLite** | `Storage.Mode` `Sqlite` (`Synchronous` `Normal`, WAL) | The same Redis | The cost of SQLite against the in-memory baseline a user starts from | Cost of durability and of the cache | Run (see A1: needs a one-line fix to run at all) |
| S2 | Ram | Redis with `io-threads 4` | As PepperX's S2 | Does the gap change when Redis uses more cores? | Not run: the gap is too large for this to matter yet |
| S3/S4 | Sqlite, `Synchronous` `Normal` / `Full` | Redis AOF `everysec` / `always` | Same durability promise | Durable-to-durable cost | Not run (next round) |

PepperX's S5 and S6 (HA and scale-out) and S7 to S10 (REST, S3, MCP) have no Redish equivalent.

### 3.2 Capability comparison (no benchmark)

| Capability | Redis 8.12.1 | Redish Ram | Redish Sqlite | Notes |
|---|:---:|:---:|:---:|---|
| Strings (`GET`, `SET`, `MGET`, `MSET`, `INCR`...) | yes | partial | partial | `SET` ignores `EX`, `PX`, `NX`, `XX`, `GET`; no `SETEX`, `GETDEL`, `UNLINK` |
| Hashes, lists, sets, sorted sets | yes | partial | partial | No `ZREVRANGE`, `ZREVRANK`, `ZPOPMIN`, `HEXPIRE`, blocking pops |
| Streams | yes | partial | partial | `XADD`, `XRANGE`, `XLEN`, `XDEL`, `XINFO`; no consumer groups |
| JSON | module | `JSON.SET`, `JSON.GET`, `JSON.DEL` | same | |
| Search, time series, Bloom, Top-K, vectors, geo | yes | no | no | |
| Transactions (`MULTI`/`EXEC`/`WATCH`) | yes | no | no | |
| Pub/sub | yes | stub | stub | `SUBSCRIBE` acknowledges, `PUBLISH` returns 0 and delivers nothing |
| `EXPIRE` options (`NX`, `XX`, `GT`, `LT`) | yes | no | no | Rejected as a wrong argument count |
| ACLs and `AUTH` | yes | yes | yes | From `redish.json`; `ACL SETUSER` refused |
| Persistence | RDB, AOF | no | yes, every write committed before its reply | |
| Logical databases | 16 | 16 | 16 | |
| Replication, Cluster | yes | no | no | |

---

## 4. Fairness rules and test environment

### 4.1 Rules (PepperX section 4.2) and how this round applied them

| PepperX rule | Applied here |
|---|---|
| 1. Same network path | Yes: Redis, Redish, and the client in containers on one Docker bridge network (`redish-perf_bench`) |
| 2. Load generator on a separate host | No (same host, dev profile, as PepperX's R1): the client has its own cpuset |
| 3. Equal CPU and memory budgets | Yes: Redis on cpus 0-3, Redish on 4-7, harness on 8-17, 3 GiB memory limit per server. Only one core count (4), as PepperX's R1 |
| 4. Equal durability | Not for S1-SQLite, by design (section 3.1) |
| 5. Equal client | Yes, one client stack: PepperX's harness. The second client (`redis-benchmark`, script ported) and memtier were not run this round |
| 6. Warm state, repeated runs, median | 5 s warm-up, 15 s measured, **3 runs per workload and server, median reported with min and max** (PepperX R1 settings). Redis and Redish runs are interleaved |
| 7. Closed and open loop | Closed loop only. Latency figures are closed-loop and are indicative |
| 8. Record everything | Below, and in the JSON files |

### 4.2 Test environment (dev profile)

| Item | Value |
|---|---|
| Machine | Apple M5 Max, 18 cores (6 performance, 12 efficiency), 128 GiB RAM, macOS 26.6 (25G72) |
| Docker | Docker Desktop, engine 29.9.3, LinuxKit VM 7.0.14 (aarch64), 18 vCPUs, 7.7 GiB memory |
| Redis | `redis:8.12.1` (arm64, image `0bcd6f821eb9`), started through the image's entrypoint (modules loaded, as PepperX's bench), `--save '' --appendonly no --protected-mode no`; jemalloc 5.3.0, `io-threads 1` |
| Redish | Image `redish-server:perf` (arm64) built from `src/Redish.Server/Dockerfile` on a `git archive` of `b361133`: Release, .NET 8.0.34 runtime, workstation GC (the project default). Settings: the shipped `redish.json` with `Telemetry.Enabled` false (PepperX's bench turns its telemetry off too), `Storage.Mode` `Ram` or `Sqlite` (`CacheMaxBytes` 256 MiB, 16 shards, `Synchronous` `Normal`), the `default` user with no password |
| Harness | PepperX `Test.Performance` (`7cdc8e9`), .NET 10.0.16, server GC, in `mcr.microsoft.com/dotnet/sdk:10.0` |
| redis-benchmark | From `redis:8.12.1`, in a container on the bench network, cpus 8-17 |
| Placement | Every container native arm64; no emulation. Fresh servers (new containers) for every workload; `FLUSHALL` before each run on these dedicated instances only |

**Contention caveat.** The host was shared. A PepperX benchmark (its `bench/run.sh s1`) used the same Docker VM
until about 23:45 UTC on 2026-12-10; this round started after it finished, at 23:51 UTC. During the runs, other agents compiled .NET and
Vite projects on the host and an iOS simulator was running, outside the Docker VM but on the same CPUs. Redis's
`get-set-small` moved between 142k and 189k operations per second across scenarios (PepperX measured 230k to 245k
on this machine on a quieter day), and single runs moved by up to 30%. Medians of 3 are reported with the range; the
Redish-to-Redis ratios are far outside that noise, but treat absolute numbers as indicative.

---

## 5. Tools

| Tool | Role | State |
|---|---|---|
| PepperX `src/Test.Performance` | PepperX's harness, unmodified: workloads, HDR percentiles, server CPU and memory from cgroup accounting, JSON results | Used as is, built in a container from PepperX's source (`PEPPERX_ROOT`) |
| `tests/RedishPerfComparison.sh` | The equivalent of PepperX's `bench/run.sh s1`: builds the Redish image and the harness, starts Redis and Redish in their cpusets, runs each workload with interleaved runs, and summarizes | New |
| `tests/RedisBenchmark.sh`, `tests/RedisBenchmark.bat` | Port of PepperX's `tests/RedisBenchmark.sh` / `.bat`: `redis-benchmark`'s default suite with `--compare` and ratios | New; not run this round (R3) |
| `dotnet-stack` | Managed stacks of the Redish process, installed inside its container | Used for A1. `dotnet-counters` and `dotnet-trace` were installed but not run this round |
| `tcpdump` (`nicolaka/netshoot`) | Shows what Redish sends to syslog | Used for A2 |
| memtier_benchmark | PepperX's independent client cross-check | Not run this round |

**Two deviations from PepperX's procedure, both forced by Redish:**

1. PepperX's harness runs PepperX and Redis in one process (`--mode memory --resp ... --compare-redis ...`). Here
   each run is a separate harness process in `--mode redis` against one server (Redis or Redish) with
   `--flush-reference`, and the script interleaves them (run 1 Redis, run 1 Redish, run 2 Redis, ...). The reason:
   the harness cleans an external PepperX target with `SCAN` and `UNLINK`, Redish has no `UNLINK`, so keys from every
   run would pile up in Redish (1 MiB values included) and skew later runs; as a "Redis" target the harness uses
   `FLUSHALL`, which Redish supports. Workloads, parameters, timing, percentiles, and CPU accounting are the same.
2. PepperX's `bench/run.sh` restarts the stack once per scenario. Here Redis and Redish are restarted for every
   workload (each gets new containers), so no data, cache, or SQLite file is carried between workloads.

---

## 6. Workloads

### 6.1 PepperX workloads run against Redish

Parameters are PepperX R1's: 50 connections (200 for `incr-hot-key`), no pipelining except `pipeline-16`, `--scale
0.1` for dataset sizes.

| Workload | Use case | What it does | Correctness check |
|---|---|---|---|
| `get-set-small` | U1 | 50/50 SET and GET, 64 B values, 10k keys | Errors = 0 |
| `pipeline-16` | U1 | 8 SET + 8 GET per pipeline | Errors = 0 |
| `cache-aside-realistic` | U1 | 90% GET / 10% SET, skewed over 20k keys, values 100 B to 4 KiB | Errors = 0 |
| `set-large` | U1 | SET of 64 KiB values over 1k keys | Errors = 0 |
| `value-size-1k`, `-16k`, `-256k`, `-1m` | U1 | SET and GET alternating over 256 keys | Errors = 0 |
| `get-hot-key` | U1 | GET of one 64 B key from every connection | Errors = 0 |
| `incr-hot-key` | U3 | INCR on one key from 200 connections | Final value = acknowledged INCRs |
| `hash-session` | U2 | 1k hashes of 10 fields: 70% HGET, 20% HSET, 10% HGETALL | Errors = 0 |
| `json-get-set` | U7 | 1k small JSON documents: 50% `JSON.GET $.name`, 50% `JSON.SET $.age` | Errors = 0 |

### 6.2 PepperX workloads that cannot run against Redish

| Workload | Missing in Redish |
|---|---|
| `rate-limit-window` | `EXPIRE key 60 NX` (Redish's `EXPIRE` takes exactly two arguments) |
| `hash-field-ttl` | `HEXPIRE` |
| `list-queue` | `BRPOP` |
| `zset-leaderboard` | `ZREVRANGE`, `ZREVRANK` |
| `stream-consumer-group` | `XREADGROUP`, `XACK` |
| `pubsub-fanout` | Message delivery (`PUBLISH` is a stub) |
| `multi-exec` | `MULTI`/`EXEC` |
| `cache-eviction` | `maxmemory` and eviction policies |
| `json-numincrby` | `JSON.NUMINCRBY` |
| `geo-search`, `pfadd-pfcount`, `bf-add-exists`, `topk-add`, `ts-add-range`, `ts-mrange`, `vsim-knn`, `ft-*` | The data types |
| `rest-command`, `rest-envelope-read`, `mixed-protocol` | PepperX-only (REST) |
| PepperX section 6.2 new workloads (`expire-churn`, `large-dataset`, `keyspace-notify`, S3, MCP, restart) | Not part of PepperX's R1 either |

From `redis-benchmark`'s default suite, `ZPOPMIN` is missing in Redish; the script runs the suite without it
(section 9).

---

## 7. Test dimensions and sweeps

Only the baseline point was run (PepperX section 7: 50 connections, no pipelining, 4 cores), plus `pipeline-16`. The concurrency, core, open-loop, and soak sweeps of PepperX sections
7.1 to 7.5 were not run: at 1% to 19% of Redis's throughput the baseline gap dominates any sweep. They become worth
running once the Phase 1 items of the plan land.

---

## 8. Correctness gates

| Gate | Check | Result |
|---|---|---|
| G1 | Parity: replies match Redis | Not rerun this round (the repository's Touchstone suites cover it) |
| G2 | Zero errors in each run | Passed for every reported run |
| G3 | `incr-hot-key` final counter = acknowledged INCRs | Passed in every run, both modes |
| G-SQL | The server completes the workload | **Failed** for Sqlite mode on `b361133`: any workload with concurrent `SET` deadlocks (A1) |

---

## 9. Procedure (how to reproduce)

Prerequisites: Docker, a checkout of PepperX at `~/Code/PepperX` (or set `PEPPERX_ROOT`), and Python 3 for the
summary. Nothing publishes on the default Redis port: the bench uses host ports 26379 (Redis), 26380 (Redish RAM),
and 26381 (Redish SQLite), and container names beginning with `redish-perf-`.

```bash
export WORK=/tmp/redish-perf                     # scratch directory: exported source, configs, results

# Images: Redish from a clean export of HEAD (REDISH_REF=<ref> or worktree to change), the harness from PepperX
tests/RedishPerfComparison.sh build
tests/RedishPerfComparison.sh build-experiments  # only for the patched experiment variants (logfix, setfix)

# R1: Redis vs Redish RAM, every workload, 3 interleaved runs each (about 30 minutes)
tests/RedishPerfComparison.sh run ram

# R2: Redis vs Redish SQLite. On b361133 only workloads without SET complete; setfix is the one-line patch of A1
tests/RedishPerfComparison.sh run sqlite --workload hash-session,incr-hot-key,json-get-set
tests/RedishPerfComparison.sh run sqlite --variant setfix

# R4 experiments (Redish only), each variant in turn
for v in bench logfix servergc tuned defaults; do
  tests/RedishPerfComparison.sh run ram --no-redis --variant $v --workload get-set-small,pipeline-16,set-large
done

# Median table of every result in $WORK/results (or a directory given as argument)
tests/RedishPerfComparison.sh summary

# R3 (not run this round): redis-benchmark default suite without ZPOPMIN, client on the bench network and its own
# cores. On b361133 run Sqlite with the setfix image (up sqlite setfix), or SET deadlocks
tests/RedishPerfComparison.sh up ram             # or: up sqlite setfix
export REDIS_BENCH_DOCKER_ARGS="--network redish-perf_bench --cpuset-cpus 8-17"
T=ping_inline,ping_mbulk,set,get,incr,lpush,rpush,lpop,rpop,sadd,hset,spop,zadd,lrange,mset,xadd
tests/RedisBenchmark.sh -h redish-perf-redish -p 6379 -t $T --compare redish-perf-redis:6379 --out /tmp/rb-p1
tests/RedisBenchmark.sh -h redish-perf-redish -p 6379 -t $T -P 16 --compare redish-perf-redis:6379 --out /tmp/rb-p16

# Remove containers, network, and volumes
tests/RedishPerfComparison.sh down
```

Run one bench at a time, on a quiet machine. `tests/RedisBenchmark.sh` without `-t` runs the full default suite,
including `ZPOPMIN`, and fails on Redish because of it (redis-benchmark stops at the first error).

---

## Round 2 results: Redish v0.6.0 against v0.5.0

Same harness, layout, workloads, and settings as Round 1 (section 4); `tests/RedishPerfComparison.sh build` from a
clean export of each commit. Redis 8.12.1 (`io-threads 1`, no persistence) is re-measured in every window, and the
ratio is against the Redis run of the same window.

| | Round 1.5 | Round 2 |
|---|---|---|
| Redish | v0.5.0, commit `bc59b86` (RedisRespServer 0.5.0) | v0.6.0, commit `c01e73c` (RedisRespServer 0.6.0 package) |
| What changed | Logging settings applied (default Info), SQLite `SET` deadlock fixed, Server GC, zero-copy request view, replies encoded into the pooled buffer, lock-free RAM storage and client registry, fewer per-command allocations | Values stored as `byte[]` end to end; `SET` keeps the array the library received (`TakeArgument`); `GET` of a value of 64 KiB or more is written from the stored array with no copy (`AppendBulk` by reference); numbers parsed from bytes; handlers write straight into the reply buffer |
| Run | 2026-12-10/11; RAM complete; SQLite stopped after 8 of 12 workloads | 2026-12-11; RAM and SQLite complete |

No run had an error, and `incr-hot-key`'s counter check passed in every run. Medians of 3 runs.

### RAM mode

| Workload | Redis ops/s | Redish v0.6.0 ops/s | v0.6.0 / Redis | v0.5.0 / Redis | Redish p99.9 ms (v0.5.0 → v0.6.0) | Redish CPU s/Mop (v0.5.0 → v0.6.0) | Redish memory MiB (v0.5.0 → v0.6.0) |
|---|---:|---:|---:|---:|---|---|---|
| get-set-small | 236,826 | 362,357 | 1.53x | 1.56x | 1.15 → 1.25 | 10 → 10.1 | 163 → 106 |
| pipeline-16 | 2,293,505 | 2,675,294 | 1.17x | 1.20x | 3.35 → 3.25 | 1.4 → 1.5 | 115 → 90 |
| cache-aside-realistic | 227,909 | 357,227 | 1.57x | 1.63x | 0.66 → 0.94 | 10.3 → 10.4 | 877 → 613 |
| set-large | 80,332 | 180,239 | 2.24x | 0.83x | 11.96 → 6.2 | 39.8 → 21.9 | 335 → 962 |
| value-size-1k | 235,146 | 370,006 | 1.57x | 1.50x | 0.83 → 0.63 | 10.2 → 10.1 | 67 → 55 |
| value-size-16k | 170,474 | 280,513 | 1.65x | 1.54x | 1.21 → 0.74 | 14.7 → 13.4 | 375 → 208 |
| value-size-256k | 26,716 | 51,044 | 1.91x | 1.22x | 18.9 → 17.28 | 81 → 61.2 | 430 → 311 |
| value-size-1m | 8,247 | 17,602 | 2.13x | 1.28x | 33.32 → 21.94 | 282.1 → 179 | 1186 → 745 |
| incr-hot-key | 250,358 | 412,982 | 1.65x | 1.58x | 1.73 → 2.32 | 9.4 → 9.3 | 113 → 69 |
| get-hot-key | 239,829 | 374,970 | 1.56x | 1.52x | 0.64 → 0.67 | 9.9 → 9.8 | 49 → 45 |
| hash-session | 231,372 | 371,908 | 1.61x | 1.56x | 0.97 → 0.9 | 10.2 → 10.1 | 77 → 92 |
| json-get-set | 203,737 | 379,891 | 1.86x | 1.84x | 0.68 → 0.66 | 9.9 → 9.8 | 55 → 40 |

### SQLite mode (`Synchronous` `Normal`, WAL, 256 MiB cache) against the same non-persistent Redis

| Workload | Redis ops/s | Redish v0.6.0 ops/s | v0.6.0 / Redis | v0.5.0 / Redis | Redish p99.9 ms (v0.5.0 → v0.6.0) | Redish CPU s/Mop (v0.5.0 → v0.6.0) | Redish memory MiB (v0.5.0 → v0.6.0) |
|---|---:|---:|---:|---:|---|---|---|
| get-set-small | 236,401 | 39,269 | 0.17x | 0.23x | 9.51 → 10.51 | 28 → 43.6 | 239 → 219 |
| pipeline-16 | 2,293,700 | 179,535 | 0.08x | 0.08x | 13.74 → 12.32 | 7.2 → 7.5 | 252 → 221 |
| cache-aside-realistic | 226,502 | 101,432 | 0.45x | 0.49x | 10 → 8.36 | 19.5 → 15.4 | 858 → 762 |
| set-large | 80,222 | 5,126 | 0.06x | 0.06x | 25.22 → 20.06 | 251.6 → 225.2 | 534 → 992 |
| value-size-1k | 236,778 | 61,367 | 0.26x | 0.26x | 7.64 → 10.4 | 24.9 → 26 | 86 → 116 |
| value-size-16k | 169,320 | 35,975 | 0.21x | 0.18x | 16.44 → 9.9 | 60.6 → 46.6 | 419 → 248 |
| value-size-256k | 26,636 | 3,197 | 0.12x | 0.11x | 40.26 → 39.46 | 464.8 → 384.3 | 474 → 290 |
| value-size-1m | 8,119 | 635 | 0.08x | 0.07x | 186.34 → 182.67 | 3076 → 2034.9 | 1022 → 887 |
| incr-hot-key | 249,679 | 49,371 | 0.20x | not run | 13.74 | 31.4 | 128 |
| get-hot-key | 241,181 | 337,473 | 1.40x | not run | 0.74 | 10.9 | 52 |
| hash-session | 233,215 | 99,623 | 0.43x | not run | 8.11 | 18.1 | 76 |
| json-get-set | 205,277 | 56,903 | 0.28x | not run | 6.71 | 25.6 | 60 |

### What changed, and why

- **Large values (the goal of v0.6.0).** v0.5.0 decoded every value to a Latin-1 string: a 64 KiB `SET` allocated the
  64 KiB receive array plus a 128 KiB string on the large object heap, which forced full collections. v0.6.0 stores
  the received array itself, so a 64 KiB `SET` allocates 1.01x the value (the RedishBinary allocation test), and a large
  `GET` is sent from the stored array. `set-large` went from 0.83x to 2.24x of Redis, CPU per operation from 39.8 to
  21.9 s/Mop, and p99.9 from 12.0 to 6.2 ms; 256 KiB and 1 MiB values gained 1.6x to 1.7x.
- **Small values** are unchanged within noise (1.5x to 1.9x of Redis in both versions): their cost was never the
  strings. Redish's lead over Redis here comes from using 4 cores against Redis's one thread (`io-threads 1`); Redis
  with `io-threads 4` (scenario S2) is the fairer comparison and has not been run.
- **Memory.** Lower in v0.6.0 on 9 of 12 RAM workloads. `set-large` rose (335 to 962 MiB of container memory): without
  the large-object allocations that forced frequent full collections, Server GC lets the heap grow further before
  collecting. The live data is smaller (64 KiB arrays instead of 128 KiB strings).
- **SQLite** is bound by the commit each batch makes before its replies go out, in both versions; byte storage moved it
  little (value sizes 16 KiB to 1 MiB gained 1.1x to 1.4x, `get-set-small` measured 0.17x against 0.23x, within the
  run-to-run spread SQLite showed in both rounds). Reads that hit the cache (`get-hot-key`, 1.40x of Redis) run at RAM
  speed. Group commit (P7) is the item that addresses the rest.

## Round 1 results (v0.2.1)

All tables: median of 3 runs (min to max in brackets), 50 connections (200 for `incr-hot-key`), 5 s warm-up, 15 s
measured, scale 0.1, Redis and Redish each on 4 cores (section 4.2). Ratio is Redish throughput divided by Redis
throughput in the same scenario window. Latency is the median run's p50 / p99 / p99.9 in milliseconds (closed loop).
CPU is server CPU-seconds per million operations, and memory the server container's cgroup memory at the end of the
run. No run had an error; `incr-hot-key`'s counter check passed in every run. Raw JSON: `$WORK/results`.

### R1. S1-RAM: Redish `Ram` vs Redis (no persistence)

Redish as built (`b361133`, shipped settings with telemetry off). Runs 2026-12-10 23:51 to 2026-12-11 00:15 UTC.

| Workload | Redis ops/s | Redish ops/s | Ratio | Redis p50 / p99 / p99.9 | Redish p50 / p99 / p99.9 | CPU-s per 1M ops (Redish / Redis) | Memory MiB (Redish / Redis) |
|---|---:|---:|---:|---:|---:|---:|---:|
| get-set-small | 143,006 (141,704 to 143,619) | 24,167 (22,466 to 31,455) | 0.17 | 0.34 / 0.72 / 1.10 | 1.92 / 5.39 / 8.19 | 66.9 / 6.9 | 54 / 10 |
| pipeline-16 | 1,340,480 (1,329,324 to 1,593,486) | 21,368 (18,991 to 40,786) | **0.016** | 0.56 / 1.31 / 2.10 | 39.5 / 65.6 / 109 | 61.6 / 0.7 | 82 / 44 |
| cache-aside-realistic | 144,584 (104,428 to 152,820) | 19,106 (16,582 to 19,335) | 0.13 | 0.33 / 0.72 / 1.05 | 2.46 / 6.14 / 8.87 | 82.2 / 6.9 | 116 / 25 |
| set-large (64 KiB) | 73,342 (65,315 to 74,276) | 957 (893 to 959) | **0.013** | 0.69 / 1.13 / 1.52 | 58.2 / 104 / 114 | 1,440 / 13.6 | 230 / 86 |
| value-size-1k | 187,718 (175,382 to 189,829) | 18,069 (15,169 to 20,755) | 0.096 | 0.25 / 0.55 / 0.81 | 2.56 / 6.71 / 9.42 | 86.4 / 5.3 | 46 / 13 |
| value-size-16k | 117,477 (111,900 to 132,838) | 3,024 (2,889 to 3,342) | **0.026** | 0.41 / 0.83 / 1.18 | 16.3 / 29.3 / 35.7 | 472 / 8.5 | 78 / 18 |
| value-size-256k | 23,270 (23,183 to 23,362) | 215 (203 to 217) | **0.009** | 2.10 / 3.85 / 4.55 | 216 / 557 / 609 | 6,205 / 43.0 | 309 / 104 |
| value-size-1m | 6,626 (6,483 to 7,728) | 40 (37 to 49) | **0.006** | 7.42 / 13.2 / 15.0 | 1,174 / 6,311 / 9,415 | 30,041 / 151 | 1,162 / 356 |
| get-hot-key | 167,792 (167,654 to 192,753) | 31,192 (25,857 to 34,621) | 0.19 | 0.27 / 0.90 / 1.90 | 1.52 / 3.41 / 6.14 | 52.3 / 5.6 | 43 / 12 |
| incr-hot-key | 186,265 (164,899 to 197,058) | 31,327 (31,065 to 32,192) | 0.17 | 1.02 / 1.99 / 2.85 | 6.26 / 10.7 / 12.8 | 51.2 / 5.4 | 61 / 40 |
| hash-session | 156,583 (151,256 to 179,847) | 24,514 (23,394 to 25,618) | 0.16 | 0.30 / 0.66 / 1.35 | 1.90 / 5.29 / 7.87 | 65.9 / 6.3 | 56 / 13 |
| json-get-set | 131,486 (126,740 to 133,557) | 23,268 (23,136 to 24,925) | 0.18 | 0.37 / 0.77 / 1.10 | 1.97 / 5.45 / 8.03 | 68.4 / 7.6 | 46 / 12 |

Redis used one core (0.86 to 1.00) in every run; Redish used 1.3 to 1.7 of its 4.

### R2. S1-SQLite: Redish `Sqlite` vs Redis (no persistence)

**As built (`b361133`):** every workload that sends `SET` from several connections deadlocks the server (A1): the
first run of `get-set-small` hung with 0% CPU and was stopped after 5 minutes. Only the three workloads without
`SET` ran (runs 00:27 to 00:33 UTC):

| Workload | Redis ops/s | Redish ops/s | Ratio | Redish p50 / p99 / p99.9 | CPU-s per 1M ops (Redish / Redis) | Memory MiB (Redish / Redis) | Sqlite / Ram (R1) |
|---|---:|---:|---:|---:|---:|---:|---:|
| hash-session | 177,272 (170,691 to 184,547) | 22,734 (22,117 to 23,357) | 0.13 | 2.01 / 5.84 / 8.36 | 75.7 / 5.6 | 88 / 32 | 0.93 |
| incr-hot-key | 186,376 (184,652 to 190,437) | 14,854 (14,466 to 15,090) | 0.080 | 13.3 / 23.3 / 28.4 | 103.5 / 5.4 | 70 / 11 | 0.47 |
| json-get-set | 154,285 (154,197 to 158,663) | 19,061 (18,535 to 22,615) | 0.12 | 1.41 / 12.8 / 19.9 | 103.8 / 6.4 | 62 / 23 | 0.82 |

**With `setfix`** (the one-line patch in A1; an experiment image, not the product), every workload (runs 00:33 to
00:56 UTC). The host was noisier in this window: Redis's `hash-session` and `json-get-set` each had one run at a
third of the others.

| Workload | Redis ops/s | Redish ops/s | Ratio | Redish p50 / p99 / p99.9 | CPU-s per 1M ops (Redish / Redis) | Memory MiB (Redish / Redis) | Sqlite / Ram (R1) |
|---|---:|---:|---:|---:|---:|---:|---:|
| get-set-small | 195,141 (168,961 to 208,854) | 16,690 (14,898 to 17,771) | 0.086 | 2.71 / 9.14 / 12.9 | 99.1 / 5.1 | 100 / 9 | 0.69 |
| pipeline-16 | 1,846,148 (1,728,776 to 1,986,331) | 28,890 (28,328 to 30,889) | 0.016 | 29.9 / 48.6 / 68.2 | 53.5 / 0.5 | 92 / 8 | 1.35 (R1 Ram was 19k to 41k) |
| cache-aside-realistic | 187,454 (174,099 to 197,770) | 17,744 (16,225 to 23,532) | 0.095 | 2.20 / 9.32 / 13.9 | 97.7 / 5.3 | 198 / 25 | 0.93 |
| set-large (64 KiB) | 69,971 (68,920 to 75,329) | 776 (762 to 787) | 0.011 | 61.8 / 137 / 147 | 1,819 / 14.3 | 314 / 104 | 0.81 |
| value-size-1k | 194,590 (161,029 to 215,651) | 14,210 (13,725 to 14,470) | 0.073 | 3.45 / 7.34 / 9.90 | 113.5 / 5.1 | 60 / 11 | 0.79 |
| value-size-16k | 144,910 (143,501 to 153,517) | 3,235 (3,154 to 3,411) | 0.022 | 15.8 / 26.8 / 34.7 | 461 / 6.9 | 103 / 14 | 1.07 |
| value-size-256k | 25,887 (23,668 to 27,381) | 186 (171 to 192) | 0.007 | 272 / 509 / 585 | 7,279 / 38.6 | 480 / 122 | 0.87 |
| value-size-1m | 7,547 (5,555 to 8,024) | 36 (32 to 45) | 0.005 | 1,272 / 6,502 / 7,693 | 40,913 / 132 | 1,349 / 380 | 0.90 |
| get-hot-key | 221,556 (201,202 to 230,655) | 30,739 (16,538 to 37,933) | 0.14 | 0.91 / 7.95 / 13.1 | 50.4 / 4.5 | 43 / 12 | 0.99 |
| incr-hot-key | 239,298 (203,836 to 252,542) | 16,748 (9,658 to 19,556) | 0.070 | 11.6 / 29.9 / 35.4 | 95.0 / 4.2 | 70 / 41 | 0.53 |
| hash-session | 155,495 (59,422 to 197,742) | 15,462 (11,360 to 26,473) | 0.10 | 1.88 / 25.5 / 51.1 | 79.5 / 5.9 | 88 / 11 | 0.63 (0.93 as built) |
| json-get-set | 180,021 (52,842 to 181,440) | 22,523 (13,995 to 25,689) | 0.13 | 1.30 / 10.1 / 15.6 | 86.8 / 5.5 | 61 / 13 | 0.97 |

Because the syslog bottleneck (A2) caps both modes near the same rate, these runs show SQLite's cost only where it
exceeds that cap: about 2x on hot-key `INCR` and 1.3x to 1.4x on small `SET`s. Its true cost will show once A2 is
fixed; re-run R2 then.

### R3. redis-benchmark default suite

*Not run this round* (the round was cut short to hand over to the fix). The ported script is ready:
`tests/RedisBenchmark.sh`, section 9. `ZPOPMIN` must be left out for Redish.

### R4. Experiments: where the RAM-mode time goes

Redish only, RAM mode, 3 runs each, every variant in one window (00:56 to 01:16 UTC) so they compare with each
other. `bench` is R1's configuration. The patched images are built by `tests/RedishPerfComparison.sh
build-experiments` from the same exported commit; they are experiments, not product changes.

| Variant | What changes | get-set-small ops/s | p50 / p99 / p99.9 | CPU-s/1M | pipeline-16 ops/s | p99 | CPU-s/1M | set-large ops/s | p99 | CPU-s/1M | Memory MiB (gss / p16 / large) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| bench | As built, telemetry off | 27,902 (27,519 to 30,935) | 0.76 / 10.2 / 17.5 | 61.7 | 37,130 (27,253 to 45,963) | 45.4 | 36.8 | 894 (801 to 917) | 85.8 | 1,524 | 59 / 54 / 226 |
| defaults | Telemetry on, as shipped (traces at 1.0, metrics, OTLP to an absent collector) | 26,774 (20,170 to 30,057) | 1.33 / 8.27 / 13.7 | 64.9 | 36,695 (34,599 to 38,273) | 44.5 | 41.3 | 720 (709 to 732) | 107 | 1,900 | 130 / 76 / 246 |
| servergc | `DOTNET_gcServer=1` | 45,421 (38,253 to 50,569) | 0.91 / 4.33 / 8.44 | 45.0 | 53,773 (47,980 to 56,826) | 28.4 | 35.4 | 1,205 (1,154 to 1,233) | 57.6 | 1,339 | 56 / 68 / 490 |
| **logfix** | `Logging.MinimumSeverity` applied (set to Info): no syslog datagram per command | **233,481** (229,716 to 234,429) | 0.16 / 1.02 / 2.16 | 14.2 | **751,184** (730,443 to 761,747) | 6.02 | 4.0 | **10,816** (9,850 to 18,582) | 48.6 | 349 | 51 / 53 / 446 |
| **tuned** | logfix and servergc | **332,413** (322,773 to 336,457) | 0.13 / 0.45 / 1.70 | 10.9 | **1,742,355** (1,698,312 to 1,747,428) | 2.91 | 2.2 | **47,681** (41,485 to 48,674) | 11.0 | 74.1 | 105 / 111 / 797 |

Against the Redis medians of R1 and R2 (143k to 209k for `get-set-small`, 1.34M to 1.85M for `pipeline-16`, 70k to
73k for `set-large`), `tuned` is at about **1.6x to 2.3x**, **0.9x to 1.3x**, and **0.65x**: by throughput, the
same place PepperX reached after its R1 fixes. It still uses about 2x Redis's CPU per small operation (10.9 against
5 to 7 CPU-s per million) and 3x to 9x its memory.

---

## Analysis

### A1. Sqlite mode deadlocks on concurrent `SET`

`RedishServer.Set(string, string)` (`src/Redish.Server/RedishServer.cs`, lines 228 to 232 at `b361133`) calls
`_StringHandler.Set` and then `_Storage.Commit()`. The `SET` case of `HandleRedisCommand` calls `Set(...)` while it
holds the key's stripe lock (taken at line 471 by `_Locks.Acquire`). In Sqlite mode `Commit` is
`SqliteStore.Commit()`, which takes `_WriterLock` and then `_Locks.AcquireOne` for every pending key: the reverse of
the documented order ("the store's writer lock, then key stripes"). Two connections setting two keys deadlock: A
holds stripe(a) and the writer lock and waits for stripe(b); B holds stripe(b) and waits for the writer lock.

Evidence (`dotnet-stack report` of the hung server, first `get-set-small` run): thread `0x10` in
`KeyLockTable.Enter <- KeyLockTable.AcquireOne <- SqliteStore.Commit <- KeyspaceRouter.Commit <- RedishServer.Set <-
HandleRedisCommand`, and seven more threads in `SqliteStore.Commit <- KeyspaceRouter.Commit <- RedishServer.Set`
blocked on the writer lock; CPU 0%. The Touchstone suites did not catch it: the concurrent test uses `INCR`, which
does not go through `Set`. RAM mode is unaffected (its `Commit` is a no-op). Beyond the deadlock, the call commits a
SQLite transaction per `SET`, not per batch as the README promises.

The experiment patch (`setfix`):

```diff
-                            Set(commandArgs[1], commandArgs[2]);
+                            _StringHandler.Set(commandArgs[1], commandArgs[2]);
```

The batch commit in `OnRequestsParsed` still runs before replies are written, so the durability promise holds.

### A2. One syslog datagram per command: the main throughput limit

`Program.InitializeGlobals` creates `new LoggingModule(syslogServers)` and never applies `Logging.MinimumSeverity`
or `Logging.ConsoleLogging` from `redish.json` (nothing outside `Settings/` reads them). The module's default sends
every severity, and every handler logs each command at Debug with its arguments and result, for example
`_Logging.Debug(_Header + $"executed: SET {commandArgs[1]} {commandArgs[2]} -> OK")`. `tcpdump` inside the Redish
container shows one UDP datagram to `127.0.0.1:514` per command (`executed: SET foo bar -> OK`, `executed: GET foo
-> bar`), each from a new source port. An empty `Logging.Servers` list is refused at start-up ("At least one server
must be specified"), so there is no configuration that turns it off.

The cost: applying the setting (the `logfix` patch below, with `MinimumSeverity` 1) took `get-set-small` from 27.9k
to 233k operations per second (8.4x), `pipeline-16` from 37k to 751k (20x), and `set-large` from 894 to 10.8k (12x),
and CPU per operation fell 4x to 9x (R4). This one setting explains most of R1, including why every small workload
landed at the same 19k to 34k rate regardless of command and why Redish used only 1.3 to 1.7 of its 4 cores. It also
explains why Sqlite mode looked nearly as fast as RAM mode in R2.

```diff
 _Logging = new LoggingModule(syslogServers);
+_Logging.Settings.MinimumSeverity = (Severity)_Settings.Logging.MinimumSeverity;
+_Logging.Settings.EnableConsole = _Settings.Logging.ConsoleLogging;
```

Note that the shipped `redish.json` and `docker/redish.compose.json` set `MinimumSeverity` 0 (Debug), so wiring the
setting alone changes nothing for users of those files: the default must move to Info as well. Even when suppressed,
each `Debug(...)` call still builds its interpolated string (with the whole value), which is part of A3.

### A3. Values cost time and memory in proportion to their size

After A2, `set-large` is still 0.65x of Redis, with 0.8 GiB of memory where Redis uses 86 MiB, and before A2 the
CPU per operation grew at about 25 ns per value byte (472 us at 16 KiB, 30 ms at 1 MiB). Values travel as text:

- The library copies every argument into a new `byte[]` and a `List<byte[]>` for `ArrayReceived`
  (`RespListener.DispatchRequest`), although it parsed them as views into the receive buffer.
- `RedishServer.OnArrayReceived` decodes every argument into a Latin-1 `string` (2 bytes per byte), and
  `StringValue.Data` stores the string.
- `GET` builds `$"${value.Length}\r\n{value}\r\n"` (another copy), `AppendReply` encodes it back with
  `Encoding.Latin1.GetBytes` (another), and `AppendRaw` copies it into the reply buffer (another).
- The Debug log message copies the value once more, into an interpolated string, whether or not it is sent.
- Strings of 85 KB or more (any value of 43 KiB or more) go to the large-object heap. Redish runs workstation GC (the
  project does not set `ServerGarbageCollection`), which `servergc` and `tuned` show is worth 1.6x to 4x.

### A4. Per-command overhead, locks, and SQLite's commit path

These were found by reading the hot path (`RedishServer.HandleRedisCommand`, `Storage/`, the library's dispatch).
They were not profiled this round: with A2 removed they are what is left of the 2x CPU per operation, and the next
round should attribute them with `dotnet-trace`.

- **Per command, before the handler runs:** `ToUpperInvariant` on the name; `CommandTable.Resolve` lowercases the
  name again and, for any command with two or more arguments, builds `name + "|" + args[1].ToLowerInvariant()` to
  look for a subcommand (for `GET key` and `SET key value` too); `KeysOf` allocates a list via `GetKeyIndexes`,
  which allocates another; `KeyLockTable.Acquire` allocates a `SortedSet<int>`, a `List<object>`, and a
  `KeyLockScope`; `_ClientInfos` is looked up up to three times; `DateTime.UtcNow` is read; and
  `RedishInstrumentation.StartCommand` concatenates `"command " + operation` even when nothing listens. With
  telemetry on, each command starts three activities (command, execute, respond) plus the library's dispatch span,
  at a sampling ratio of 1.0 by default (`defaults` in R4: 4% to 20% slower and up to 2x memory, measured behind A2).
- **Global locks:** `DictionaryStorage` (RAM) guards each database with one `ReaderWriterLockSlim`, so every write
  in a database is serialized and every read takes the shared lock, on top of the per-key stripe that
  `HandleRedisCommand` already holds. `KeyspaceRouter` reads a `ThreadLocal<int>` on every storage call.
- **Expiry sweep:** `StorageBase` starts a 1-second timer per database (16 by default) that copies the whole key
  list (`GetAllKeys().ToList()`) and takes the read lock once per key, so its cost grows with the data set even when
  no key has a TTL.
- **Reply flush:** `OnRequestsParsed` writes with `buffer.FlushAsync(stream).AsTask().GetAwaiter().GetResult()`,
  blocking a thread-pool thread whenever the socket cannot take the write at once.
- **SQLite:** every connection's `OnRequestsParsed` calls `Commit`, which serializes on one `_WriterLock` and opens
  one transaction per batch per connection; `SET` does `Put` (pending entry and cache insert) and then
  `MarkWritten` (another `TryGet`, pending update, and cache insert) for the same key; `Commit` re-acquires each
  pending key's stripe twice and encodes values while holding it. `incr-hot-key` (200 connections on one key) halves
  in Sqlite mode even behind A2.

### A5. What to read from these results

| Question | Answer |
|---|---|
| Can Redish replace Redis for throughput today? | No: 1% to 19% in RAM mode, and Sqlite mode deadlocks under concurrent `SET` |
| Is that inherent? | No. One logging setting is worth 8x to 20x; with it and Server GC, small operations beat Redis on 4 cores (R4) |
| What remains after those two? | About 2x Redis's CPU per small operation, 0.65x on 64 KiB values, 3x to 9x the memory, and SQLite's commit path (unmeasured until A2 is fixed) |
| Are the numbers publishable? | No: dev profile on a shared, busy host, one client stack, one core count |

---

## Plan to improve Redish performance

Ordered by priority. Expected gains are against R1 (RAM) and R2 (SQLite) on this host; each item should be checked
by re-running the affected workloads with `tests/RedishPerfComparison.sh` before and after.

**Status at v0.6.0:** P1 (deadlock), P2 (logging), P3 (Server GC), and P4 (values as bytes) have shipped, and most of
P5 and P6 (allocation-free command lookup, single-lock fast path, lock-free RAM storage and client registry). P10 is
partly done (Round 2 re-measures R1 and R2). Open: P7 (SQLite group commit), P8 (expiry index), P9 (asynchronous
flush), the rest of P10 (`redis-benchmark`, memtier, Redis with `io-threads 4`, the durable S3/S4 pair, `dotnet-trace`
profiles). The table below is the Round 1 plan as written; where it names `WriteBulkAsync` or `RespRequest.IsOwned`,
0.6.0 provides `AppendBulk(byte[])` by reference and `TakeArgument`.

| # | Item | Suspected cost | Evidence | Change | Expected gain |
|---|---|---|---|---|---|
| P1 | **Sqlite `SET` deadlock** (A1) | Total: the server stops | `dotnet-stack` of the hung server; deadlock on the first `get-set-small` run | Remove `_Storage.Commit()` from the `SET` path (the `setfix` diff), or make `RedishServer.Set` not commit; never call `Commit` or `Clear` while holding key stripes. Add a Touchstone test: 8 connections, concurrent `SET`, Sqlite mode | Sqlite mode works under concurrency; one transaction per batch instead of per `SET` |
| P2 | **Logging on the hot path** (A2) | 85% to 95% of CPU per operation; caps every workload at 19k to 37k ops/s | R4 `logfix`: 8.4x on `get-set-small`, 20x on `pipeline-16`, 12x on `set-large`; `tcpdump` shows one datagram per command | Apply `Logging.MinimumSeverity` and `ConsoleLogging` in `Program.cs` (the `logfix` diff), default to Info (1) in `redish.json`, `docker/redish*.json`, and `LoggingSettings`; guard per-command `Debug` calls with a level check so no message string is built, and never put values in log messages | 8x to 20x in RAM mode (measured); Sqlite gains until its own costs show |
| P3 | **Server GC** | Workstation GC on 4 cores, gen2 collections from large strings | R4 `servergc` alone 1.6x; `tuned` vs `logfix`: 1.4x, 2.3x, and 4.4x on the three workloads | `<ServerGarbageCollection>true</ServerGarbageCollection>` and `<ConcurrentGarbageCollection>true</ConcurrentGarbageCollection>` in `Redish.Server.csproj` (PepperX found the same); consider `GCHeapAffinitizeMask` or `DOTNET_GCHeapCount` to bound the per-core heaps' memory | 1.4x to 4.4x on top of P2 (measured), at up to 2x memory |
| P4 | **Values as bytes, end to end** (A3) | Four to five copies of each value, 2 bytes per byte, LOH allocations; 0.65x on 64 KiB and 3x to 9x memory after P2 and P3 | R1 value-size sweep (25 ns per byte before P2); R4 `tuned` `set-large` 0.65x at 797 MiB | Subscribe to the library's `RequestReceived` (pooled `RespRequest` views) instead of `ArrayReceived`; parse the command name and keys from spans; store string values as `byte[]` (take ownership of arguments the library already received into their own arrays, `RespRequest.IsOwned`); write replies with `RespReplyBuffer` bulk writers (`WriteBulkAsync` sends large values straight from the stored bytes); handlers return into the reply buffer instead of building `string`s | 64 KiB `SET` from 0.65x to at least 1x of Redis; memory per value down 2x or more; 1 MiB values usable |
| P5 | **Per-command allocations** (A4) | About 10 allocations per command before the handler runs | Code reading; CPU per small operation still 2x Redis after P2 and P3 | Resolve commands without allocating (case-insensitive byte comparison or a precomputed table keyed by length and first bytes; look up the subcommand only for container commands); key indexes into a stack buffer; one-key lock path without collections (`AcquireOne` returning a struct); one `ClientInfo` lookup per batch, not per command; skip `StartCommand` and stage spans entirely when no listener is attached (check `ActivitySource.HasListeners()` first) and drop the per-command string concatenation; default `TraceSamplingRatio` well below 1.0 | CPU per small operation within 1.5x of Redis; measure with `dotnet-trace` before and after |
| P6 | **Global storage locks** (A4) | All writes to a database serialized behind one `ReaderWriterLockSlim`, plus the key stripe | Code reading; `get-hot-key` and `incr-hot-key` the only small workloads that did not gain from multiple cores before P2 | Replace `DictionaryStorage`'s dictionary and lock with a `ConcurrentDictionary` (or rely on the key stripes `HandleRedisCommand` already holds, with a lock only for whole-database operations); pass the selected database explicitly instead of through `KeyspaceRouter`'s `ThreadLocal` | Write throughput scales with cores; p99 down on mixed workloads |
| P7 | **SQLite commit path** (A4) | One transaction per batch per connection under a global lock; double cache and pending work per `SET`; encoding under key locks | R2: hot-key `INCR` 0.47x to 0.53x of RAM, small `SET`s 0.69x to 0.79x, even behind P2 | Group commit: one committer (thread or loop) takes all pending changes, commits once, and releases every waiting batch's replies (keeps "committed before reply", far fewer transactions under load); make `SET` call `Put` only (no `MarkWritten` on top); snapshot pending entries without taking each stripe twice; encode outside the stripe; keep one prepared statement per operation | Sqlite within 0.7x of RAM on small writes and at least 0.8x on hot keys after P2; re-measure R2 |
| P8 | **Expiry sweep** (A4) | O(keys) per second per database, read lock per key | Code reading (`StorageBase.CleanupExpiredKeysAsync`) | Keep keys with a TTL in their own index (a sorted structure by expiry, or a set sampled the way Redis's active expire does); sweep only those, in bounded slices | Removes a cost that grows with the data set; not visible at this round's dataset sizes |
| P9 | **Reply flush** (A4) | A blocked thread-pool thread when a socket write cannot complete at once | Code reading | Let the library flush the batch asynchronously after `RequestsParsed` (an async callback, or a hook that returns a `ValueTask`), instead of `GetAwaiter().GetResult()` in the handler | Better tail latency under slow clients and large replies |
| P10 | **Finish the measurement** | | | Re-run R1 and R2 after P1 to P3; run R3 (`redis-benchmark`, P 1 and 16) and memtier as the second and third clients; profile with `dotnet-trace` to rank P4 to P6; add the S3/S4 durable pair (Sqlite `Normal`/`Full` against Redis AOF `everysec`/`always`) and the core sweep | Numbers that can be published, and a ranked list for P4 to P8 |

### Sequencing

```
P1 (deadlock) ──► P2 (logging) ──► P3 (Server GC) ──► P10 re-measure ──► P4 (bytes) ──► P5, P6 (per command, locks)
                                                              └────────────► P7 (SQLite commit), P8 (expiry), P9
```

P1 and P2 are small, independent, and together turn the R1/R2 picture around; they should land first and be
measured before any of the larger items is started.
