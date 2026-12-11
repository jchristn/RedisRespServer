#!/usr/bin/env bash
#
# Redish against Redis 8.12.1 with PepperX's Test.Performance harness (docs/REDIS_PERFORMANCE_COMPARISON.md section 9).
# The same layout as PepperX's bench/run.sh s1: every server and the harness in containers on one Docker bridge
# network, Redis on cpus 0-3, Redish on 4-7, the harness on 8 and up; 50 connections, 5 s warm-up, 15 s measured,
# scale 0.1. Each run starts from an empty server (FLUSHALL on these dedicated instances only); the median of the runs
# is reported. Redis and Redish runs are interleaved (run 1 Redis, run 1 Redish, run 2 Redis, ...).
#
#   tests/RedishPerfComparison.sh build                 # Redish image from HEAD, harness from $PEPPERX_ROOT/src
#   tests/RedishPerfComparison.sh run ram               # Redis vs Redish Storage.Mode Ram, every workload
#   tests/RedishPerfComparison.sh run sqlite            # Redis vs Redish Storage.Mode Sqlite
#   tests/RedishPerfComparison.sh run ram --runs 5 --workload get-set-small,pipeline-16
#   tests/RedishPerfComparison.sh build-experiments     # patched experiment images (logfix, setfix), see --variant
#   tests/RedishPerfComparison.sh up sqlite             # start the two servers only (for tests/RedisBenchmark.sh)
#   tests/RedishPerfComparison.sh summary [DIR]         # median table of every results file
#   tests/RedishPerfComparison.sh down                  # remove the containers, network, and volumes
#
# Options after the scenario:
#   --runs N          runs per workload and server (default 3)
#   --workload LIST   comma-separated workloads (default: the ones Redish implements the commands for)
#   --variant NAME    Redish settings variant: bench (default: the shipped redish.json with telemetry off),
#                     defaults (telemetry on, as shipped), servergc (bench with DOTNET_gcServer=1), logfix (an
#                     experiment image from build-experiments: Program.cs applies Logging.MinimumSeverity, set to 1
#                     (Info), so no syslog datagram is sent per command), setfix (an experiment image: SET does not
#                     commit storage under its key lock, which deadlocks Sqlite mode), tuned (logfix and servergc)
#   --no-redis        measure Redish only
#
# Environment: PEPPERX_ROOT (default ~/Code/PepperX), WORK (default /tmp/redish-perf), REDISH_REF (git ref to build,
# default HEAD; "worktree" builds the working tree). Host ports: Redis 26379, Redish 26380 (RAM) or 26381 (SQLite).
#
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
PEPPERX_ROOT="${PEPPERX_ROOT:-$HOME/Code/PepperX}"
WORK="${WORK:-/tmp/redish-perf}"
REDISH_REF="${REDISH_REF:-HEAD}"
PROJECT=redish-perf
NET="${PROJECT}_bench"
IMAGE=redish-server:perf
REDIS_IMAGE=redis:8.12.1
SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
RESULTS="$WORK/results"
DEFAULT_WORKLOADS="get-set-small,pipeline-16,cache-aside-realistic,set-large,value-size-1k,value-size-16k,value-size-256k,value-size-1m,incr-hot-key,get-hot-key,hash-session,json-get-set"

CMD="${1:-}"
[ -z "$CMD" ] && { sed -n '2,27p' "${BASH_SOURCE[0]}"; exit 2; }
shift

mkdir -p "$WORK" "$RESULTS"

write_configs() {
  # Redish settings: the shipped redish.json with telemetry off (PepperX's bench turns its telemetry off too).
  local mode="$1" telemetry="$2" file="$3" servers="${4:-}" severity="${5:-0}"
  [ -z "$servers" ] && servers='{ "Hostname": "127.0.0.1", "Port": 514, "RandomizePorts": false, "MinimumPort": 65000, "MaximumPort": 65535 }'
  cat >"$file" <<EOF
{
  "EnableConsole": true,
  "Port": 6379,
  "MaxBulkLength": 536870912,
  "Tls": { "Enabled": false, "CertificateFile": null, "CertificatePassword": null, "HandshakeTimeoutMs": 10000 },
  "Logging": {
    "Servers": [ $servers ],
    "LogDirectory": "./logs/", "LogFilename": "./redish.log", "ConsoleLogging": true, "EnableColors": true, "MinimumSeverity": $severity
  },
  "Storage": {
    "Mode": "$mode",
    "Sqlite": { "DatabaseFile": "./data/redish.db", "CacheMaxBytes": 268435456, "CacheShards": 16, "Synchronous": "Normal" }
  },
  "Authentication": { "Users": [ { "Name": "default", "Enabled": true, "NoPass": true, "Passwords": [], "PasswordHashes": [], "Commands": [ "+@all" ], "KeyPatterns": [ "*" ] } ] },
  "Telemetry": {
    "Enabled": $telemetry, "ServiceName": "redish-server", "EnableMetrics": true, "EnableTraces": true, "EnableLogs": true,
    "TraceSamplingRatio": 1.0, "LogMinimumSeverity": 2, "OtlpEnabled": true, "OtlpEndpoint": "http://127.0.0.1:4317",
    "OtlpProtocol": "grpc", "PrometheusEnabled": true, "PrometheusHostname": "127.0.0.1", "PrometheusPort": 9464,
    "LokiEnabled": false, "LokiEndpoint": "http://127.0.0.1:3100/otlp"
  },
  "RedisCompatibilityVersion": "7.0.0",
  "DatabaseCount": 16,
  "ReplicationBacklogSize": 1048576,
  "SentinelDownAfterMilliseconds": 30000,
  "SlaveReadOnly": true,
  "ServerId": "f0a4f4b6a48e4d16bd56823ff18da842"
}
EOF
}

cmd_build() {
  # Redish from a clean export of the ref (not the working tree, unless REDISH_REF=worktree).
  rm -rf "$WORK/src"
  mkdir -p "$WORK/src"
  if [ "$REDISH_REF" = "worktree" ]; then
    (cd "$ROOT/src" && tar --exclude=bin --exclude=obj -cf - .) | tar -C "$WORK/src" -xf -
    echo "worktree $(git -C "$ROOT" rev-parse --short HEAD)+dirty" >"$WORK/redish-ref.txt"
  else
    git -C "$ROOT" archive "$REDISH_REF" src | tar -C "$WORK" -xf -
    git -C "$ROOT" rev-parse --short "$REDISH_REF" >"$WORK/redish-ref.txt"
  fi
  docker build -q -t "$IMAGE" -f "$WORK/src/Redish.Server/Dockerfile" "$WORK/src"

  # The harness: PepperX's Test.Performance, built inside a container from a copy of its src/ (the host's bin/ and
  # obj/ are left alone), into a volume.
  git -C "$PEPPERX_ROOT" rev-parse --short HEAD >"$WORK/pepperx-ref.txt"
  docker volume create "${PROJECT}_harness" >/dev/null
  docker volume create "${PROJECT}_nuget" >/dev/null
  docker run --rm -v "$PEPPERX_ROOT/src:/repo/src:ro" -v "${PROJECT}_harness:/work" -v "${PROJECT}_nuget:/root/.nuget/packages" \
    -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 --cpuset-cpus 8-17 "$SDK_IMAGE" bash -c '
set -e
rm -rf /work/src && mkdir -p /work/src
tar -C /repo/src --exclude=bin --exclude=obj -cf - . | tar -C /work/src -xf -
dotnet build /work/src/Test.Performance/Test.Performance.csproj -c Release -v q -nologo -clp:ErrorsOnly >/dev/null
echo harness built'
}

start_servers() {
  local mode="$1" variant="$2" port extra=()
  docker network inspect "$NET" >/dev/null 2>&1 || docker network create "$NET" >/dev/null
  if [ "$mode" = "ram" ]; then port=26380; else port=26381; fi
  local telemetry=false
  [ "$variant" = "defaults" ] && telemetry=true
  local servers="" image="$IMAGE" severity=0
  case "$variant" in
    bench|defaults) ;;
    servergc) extra=(-e DOTNET_gcServer=1) ;;
    logfix) image="$IMAGE-logfix"; severity=1 ;;
    setfix) image="$IMAGE-setfix" ;;
    tuned) image="$IMAGE-logfix"; severity=1; extra=(-e DOTNET_gcServer=1) ;;
    *) echo "Unknown variant $variant" >&2; exit 2 ;;
  esac
  local cfg="$WORK/redish-$mode-$variant.json"
  write_configs "$([ "$mode" = "ram" ] && echo Ram || echo Sqlite)" "$telemetry" "$cfg" "$servers" "$severity"

  docker rm -f "${PROJECT}-redis" "${PROJECT}-redish" >/dev/null 2>&1 || true
  docker run -d --name "${PROJECT}-redis" --network "$NET" --cpuset-cpus 0-3 --memory 3g -p 26379:6379 \
    --entrypoint sh "$REDIS_IMAGE" -c "exec docker-entrypoint.sh redis-server --protected-mode no --save '' --appendonly no" >/dev/null
  docker run -d --name "${PROJECT}-redish" --network "$NET" --cpuset-cpus 4-7 --memory 3g -p "$port:6379" \
    ${extra[@]+"${extra[@]}"} -v "$cfg:/app/redish.json:ro" "$image" >/dev/null
  for i in $(seq 1 60); do
    if docker run --rm --network "$NET" "$REDIS_IMAGE" redis-cli -h "${PROJECT}-redish" PING 2>/dev/null | grep -q PONG \
      && docker run --rm --network "$NET" "$REDIS_IMAGE" redis-cli -h "${PROJECT}-redis" PING 2>/dev/null | grep -q PONG; then
      return 0
    fi
    sleep 1
  done
  echo "servers did not start" >&2
  docker logs --tail 30 "${PROJECT}-redish" >&2
  exit 1
}

harness() {
  # harness TARGET_HOST CONTAINER_LABEL OUTFILE WORKLOAD [extra args]
  local host="$1" label="$2" out="$3" workload="$4"; shift 4
  local id
  id="$(docker inspect -f '{{.Id}}' "$host")"
  docker run --rm --name "${PROJECT}-harness" --network "$NET" --cpuset-cpus 8-17 \
    -v "${PROJECT}_harness:/work" -v "$RESULTS:/results" -v /sys/fs/cgroup:/host-cgroup:ro \
    -e DOTNET_CLI_TELEMETRY_OPTOUT=1 "$SDK_IMAGE" \
    dotnet /work/src/Test.Performance/bin/Release/net10.0/Test.Performance.dll \
    --mode redis --resp "$host:6379" --flush-reference \
    --cgroup-root /host-cgroup --container "Redis=$id" \
    --warmup 5 --duration 15 --runs 1 --pick median --scale 0.1 \
    --workload "$workload" --results "/results/$out" "$@"
}

patched_image() {
  # patched_image NAME PYTHON: an experiment, not a product change. Copies the exported source, applies one patch,
  # and builds $IMAGE-NAME.
  local name="$1" patch="$2"
  [ -d "$WORK/src" ] || { echo "run build first" >&2; exit 1; }
  rm -rf "$WORK/src-$name" && cp -R "$WORK/src" "$WORK/src-$name"
  python3 -I -c "$patch" "$WORK/src-$name"
  docker build -q -t "$IMAGE-$name" -f "$WORK/src-$name/Redish.Server/Dockerfile" "$WORK/src-$name"
}

cmd_build_experiments() {
  # logfix: Program.cs applies the configured Logging.MinimumSeverity and ConsoleLogging (0.2.x reads them but never
  # passes them to the logging module, so every command sends a Debug syslog datagram).
  patched_image logfix '
import sys
p = sys.argv[1] + "/Redish.Server/Program.cs"
s = open(p).read()
a = "_Logging = new LoggingModule(syslogServers);"
assert a in s
s = s.replace(a, a + " _Logging.Settings.MinimumSeverity = (Severity)_Settings.Logging.MinimumSeverity; _Logging.Settings.EnableConsole = _Settings.Logging.ConsoleLogging;", 1)
open(p, "w").write(s)
'
  # setfix: the SET command no longer commits storage while it holds its key lock (RedishServer.Set calls
  # _Storage.Commit, which takes the SQLite writer lock and then other keys' stripes: concurrent SETs deadlock in
  # Sqlite mode). The batch commit in OnRequestsParsed still runs before the replies are written.
  patched_image setfix '
import sys
p = sys.argv[1] + "/Redish.Server/RedishServer.cs"
s = open(p).read()
a = "Set(commandArgs[1], commandArgs[2]);"
assert s.count(a) == 1
s = s.replace(a, "_StringHandler.Set(commandArgs[1], commandArgs[2]);", 1)
open(p, "w").write(s)
'
}

cmd_run() {
  local mode="${1:-}"; shift || true
  case "$mode" in ram|sqlite) ;; *) echo "run ram|sqlite" >&2; exit 2 ;; esac
  local runs=3 workloads="$DEFAULT_WORKLOADS" variant=bench redis=1
  while [ $# -gt 0 ]; do
    case "$1" in
      --runs) runs="$2"; shift 2 ;;
      --workload) workloads="$2"; shift 2 ;;
      --variant) variant="$2"; shift 2 ;;
      --no-redis) redis=0; shift ;;
      *) echo "Unknown option: $1" >&2; exit 2 ;;
    esac
  done
  local ref stamp
  ref="$(cat "$WORK/redish-ref.txt" 2>/dev/null || echo unknown)"
  stamp="$(date -u +%Y%m%dT%H%M%SZ)"
  echo "==> $mode ($variant): Redis on cpus 0-3, Redish $ref on 4-7, harness on 8-17; $runs runs per workload"
  IFS=',' read -r -a list <<<"$workloads"
  for w in "${list[@]}"; do
    # Fresh servers for every workload: no data, cache, or SQLite file carried over.
    start_servers "$mode" "$variant"
    for r in $(seq 1 "$runs"); do
      if [ "$redis" -eq 1 ]; then
        harness "${PROJECT}-redis" Redis "redis-$mode-$variant-$w-r$r-$stamp.json" "$w" --redis-profile nopersist | grep -E 'run 1 |failed|error' || true
      fi
      harness "${PROJECT}-redish" Redish "redish-$mode-$variant-$w-r$r-$stamp.json" "$w" | grep -E 'run 1 |failed|error' || true
    done
  done
  docker rm -f "${PROJECT}-redis" "${PROJECT}-redish" >/dev/null 2>&1 || true
}

cmd_summary() {
  # Median of the runs per workload, mode, variant, and server, with min and max, the median run's percentiles,
  # server CPU-seconds per million operations, and server memory (cgroup).
  python3 -I - "${1:-$RESULTS}" <<'EOF'
import json, os, re, statistics, sys
d = sys.argv[1]
groups = {}
for f in sorted(os.listdir(d)):
    m = re.match(r'(redis|redish)-(ram|sqlite)-([a-z0-9]+)-(.+)-r(\d+)-(\d{8}T\d{6}Z)\.json$', f)
    if not m: continue
    server, mode, variant, workload = m.group(1), m.group(2), m.group(3), m.group(4)
    data = json.load(open(os.path.join(d, f)))
    for row in data.get("Rows", []):
        for run in row.get("Runs", []):
            groups.setdefault((workload, mode, variant, server), []).append(run)
print("%-22s %-6s %-8s %-6s %2s %10s %9s %9s %7s %7s %7s %8s %7s %4s" % ("workload","mode","variant","server","n","ops/s","min","max","p50","p99","p99.9","cpu/Mop","memMiB","err"))
for k in sorted(groups):
    runs = groups[k]
    rate = lambda r: r["Operations"] / max(r["DurationSeconds"], 1e-9)
    ops = sorted(rate(r) for r in runs)
    med = sorted(runs, key=rate)[(len(runs) - 1) // 2]
    cpu = med.get("ServerCpuSeconds"); 
    cpum = cpu / med["Operations"] * 1e6 if cpu and med["Operations"] else float('nan')
    mem = (med.get("ServerMemoryBytes") or 0) / 1048576
    errs = sum(r.get("Errors", 0) for r in runs)
    print("%-22s %-6s %-8s %-6s %2d %10.0f %9.0f %9.0f %7.2f %7.2f %7.2f %8.1f %7.0f %4d" % (k[0], k[1], k[2], k[3], len(runs), statistics.median(ops), ops[0], ops[-1], med["P50Ms"], med["P99Ms"], med["P999Ms"], cpum, mem, errs))
EOF
}

cmd_down() {
  docker rm -f "${PROJECT}-redis" "${PROJECT}-redish" "${PROJECT}-harness" >/dev/null 2>&1 || true
  docker network rm "$NET" >/dev/null 2>&1 || true
  docker volume rm "${PROJECT}_harness" "${PROJECT}_nuget" >/dev/null 2>&1 || true
}

case "$CMD" in
  build) cmd_build ;;
  build-experiments) cmd_build_experiments ;;
  run) cmd_run "$@" ;;
  up) start_servers "${1:-ram}" "${2:-bench}"; echo "Redis on 26379, Redish ($1) on $([ "${1:-ram}" = ram ] && echo 26380 || echo 26381), network $NET" ;;
  summary) cmd_summary "$@" ;;
  down) cmd_down ;;
  *) echo "Unknown command $CMD (build, build-experiments, run, up, summary, down)" >&2; exit 2 ;;
esac
