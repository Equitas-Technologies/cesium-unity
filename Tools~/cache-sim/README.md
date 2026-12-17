# cache-sim

Replays a recorded Cesium for Unity request-cache trace through the current
SQLite cache, the libCacheSim suite of eviction policies, and two-tier caches
(a memory policy spilling to an LMDB tier), and reports hit ratios for each.

## 1. Record a trace

Set `CESIUM_CACHE_TRACE` before Unity starts the plugin:

- `CESIUM_CACHE_TRACE=1` writes `cesium-cache-trace-<unix time>-<n>.csv`
  into `Application.temporaryCachePath`.
- An absolute path to an existing directory writes those files there instead.
- Any other absolute path is used as the file name. Avoid this in the Editor:
  the plugin restarts on every domain reload, including entering Play mode,
  and each restart overwrites the file.

Each plugin start writes a new file, so in the Editor use the file written
when you entered Play mode.

For example, on macOS, start the Editor from a shell:

```bash
CESIUM_CACHE_TRACE=1 "/Applications/Unity/Hub/Editor/<version>/Unity.app/Contents/MacOS/Unity" -projectPath <project>
```

On visionOS or iOS, add the variable in the Xcode scheme (Run → Arguments →
Environment Variables), then download the app container from Xcode's Devices
window to get the file out of `Library/Caches`.

Delete `cesium-request-cache.sqlite` from the same folder first. Otherwise the
trace includes hits on entries from earlier sessions (tilesim reports how many),
and the comparison is no longer per-session.

Fly the camera paths you care about, then quit, which flushes the file. Record
several: a fly-through, a loiter, and a route that returns to where it started.

The trace holds no URLs. Each cache key is a 64-bit hash of the URL with its
`key` parameter removed. Columns: `t_us,op,id,size,dur_us,flag`. See
`native~/src/Runtime/TracingCacheDatabase.h`.

## 2. Build

```bash
brew install cmake ninja pkgconf glib argp-standalone zstd
./fetch-libcachesim.sh
cmake -S . -B _build -G Ninja -DCMAKE_BUILD_TYPE=Release
ninja -C _build
```

`fetch-libcachesim.sh` pins libCacheSim to a fixed commit.

## 3. Run

```bash
./_build/tilesim traces/flight.csv > results/flight.csv
```

Options:

| Option | Default | Meaning |
|---|---|---|
| `--mem-sizes` | `32MB,64MB,128MB,256MB,512MB` | Memory budgets |
| `--l2-sizes` | `512MB,1GB,2GB` | LMDB-tier budgets |
| `--algos` | `lru,fifo,arc,s3fifo,sieve,wtinyLFU,twoq,lirs,clock,CAR,lecar,cacheus,lhd,gdsf,lfuda,slru,beladySize` | Memory-only policies |
| `--tier-algos` | `lru,arc,s3fifo,sieve,wtinyLFU` | Memory policies in front of the LMDB tier |
| `--l2-algo` | `fifo` | LMDB-tier policy |
| `--sqlite-max-items` | `4096` | `SqliteCache` item limits to model |
| `--sqlite-prune-every` | `10000` | Requests between prunes |
| `--spill-batch` | `64` | Requests between spills to the LMDB tier |

## Multi-site sessions

A single recording usually covers one site. To see how a cache copes with a
session that visits several sites, and returns to some, record the sites
once and compose sessions from them.

### Record

Record every site **in one application run**, flying from one to the next.
Google's tile URLs carry a session token that changes with every launch, so
the same tile recorded in two runs gets two different ids. Within one run,
the coarse tiles that several sites share keep one id, and that reuse stays
in the data.

In the Editor, stay in one Play session. If the run still produced several
files, join them in order with `merge-traces.py`. Note roughly when you
arrive at and leave each site.

### Cut and compose

Print the run's activity to find the cuts. A site shows as a burst of new
data while zooming in:

```bash
./compose-sessions.py inspect traces/run.csv --bucket 10
```

Write a spec naming each site and each transit flight by its start and end
second (the format is at the top of `compose-sessions.py`), then compose:

```bash
./compose-sessions.py compose traces/sites.json --out sessions/sc --sessions 100 --visits 3-10 --revisit 0.3
```

Each session is a random sequence of site visits with a transit segment
between consecutive visits. A revisit replays a random contiguous part
(`--revisit-fraction`, default 30–100%) of a site already visited. Tile ids
are kept, so reuse within and between sites is real; only the order is
synthetic. `manifest.json` lists each session's steps, and `--seed` makes a
run repeatable.

### Sweep

```bash
./sweep.py sessions/sc
```

This runs `tilesim` on every session for each LMDB-tier policy
(`--l2-algos`, default `fifo,lru,s3fifo,sieve`) and writes `summary.csv`: one
row per configuration, summarised across sessions. `of_ceiling` is the hit
ratio divided by the session's ceiling, which is what an unbounded cache gets,
so sessions of different lengths weigh equally. Compare configurations on
`of_ceiling_p10` (the poorer sessions) and `of_ceiling_p50`, then use
`from_memory_p50` and `l2_write_mb_p50` to choose between those that reach
the ceiling.

## Scenarios in the output

- `observed`: what the plugin's cache actually hit while recording (SQLite for
  traces recorded before the tiered cache).
- `sqlite-current`: a model of `SqliteCache`. It keeps every cacheable
  response, and every `--sqlite-prune-every` requests deletes the least
  recently used rows down to `maxItems`. It has no byte limit, so check
  `peak_bytes`. With a very large `maxItems` it must match `observed`.
- `memory`: one libCacheSim policy with a byte budget.
  `beladySize` is an offline optimum: use it as the ceiling, not as a
  candidate.
- `tiered`: a memory policy whose evictions go to a spill buffer, which is
  written to the LMDB tier in batches. `pending_hits` are lookups served from
  that buffer. An object already in the LMDB tier is not written again, and
  `l2_write_bytes` counts what was written.

## Replay through the real cache

The plugin's cache is cesium-native's `TieredCacheDatabase` (GDSF in memory,
FIFO in LMDB). `native~/tests/TieredCache.cpp` replays a trace through it, with the same
request sequence tilesim uses, and prints the hit ratio, where hits were
served from, and lookup latencies. Build it with `-DCESIUM_UNITY_TESTS=ON`:

```sh
cmake --build <build-dir> --target TestTieredCache
<build-dir>/TestTieredCache --replay traces/run3-tour.csv --memory-mb 128 --disk-mb 1024
```

Its hit ratio should match tilesim's `tiered,GDSF` row for the same sizes.
Traces recorded after the switch report the tiered cache in `observed`.

## Limits

- It measures hit ratio only. The time each lookup takes in SQLite, memory and
  LMDB needs a separate benchmark. The trace's `dur_us` column gives the
  current SQLite latencies, which tilesim prints.
- Every model inserts at lookup time. The real cache stores a response when
  the download completes, so a repeat lookup during the download is a miss
  in the plugin but a hit here.
- Expiry and revalidation are not modelled. tilesim reports how many of the
  observed hits had expired.
- Lookups for responses that were never stored (not cacheable) are left out of
  the simulation and counted separately.
