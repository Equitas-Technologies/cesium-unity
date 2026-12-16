// tilesim: replays a Cesium for Unity cache trace (recorded with
// CESIUM_CACHE_TRACE, see TracingCacheDatabase) through:
//   - a model of the current SqliteCache (count-limited LRU, pruned lazily),
//   - every libCacheSim eviction policy asked for, as a memory-only cache,
//   - two-tier caches: a memory policy whose evictions spill to a second tier
//     modelling LMDB.
// Results go to stdout as CSV; a summary of the trace goes to stderr.

#include <libCacheSim/cache.h>
#include <libCacheSim/evictionAlgo.h>

#include <algorithm>
#include <cinttypes>
#include <climits>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <iostream>
#include <sstream>
#include <string>
#include <unordered_map>
#include <vector>

namespace {

struct Req {
  int64_t tUs;
  uint64_t id;
  int64_t size;
  int64_t nextVtime; // libCacheSim vtime of the next request for id
  uint64_t lookupCount; // lookups so far, cacheable or not (prune counter)
};

struct Trace {
  std::vector<Req> reqs;
  uint64_t lookups = 0;
  uint64_t hits = 0;
  uint64_t misses = 0;
  uint64_t cacheableHits = 0;
  uint64_t carriedOverHits = 0;
  uint64_t expiredHits = 0;
  uint64_t uncacheableLookups = 0;
  uint64_t stores = 0;
  uint64_t prunes = 0;
  std::vector<int64_t> durHit, durMiss, durStore, durPrune;
};

struct Options {
  std::string tracePath;
  std::vector<int64_t> memSizes;
  std::vector<int64_t> l2Sizes;
  std::vector<std::string> algos;
  std::vector<std::string> tierAlgos;
  std::string l2Algo = "fifo";
  std::vector<int64_t> sqliteMaxItems;
  int64_t sqlitePruneEvery = 10000;
  int64_t spillBatch = 64;
};

struct Result {
  std::string scenario;
  std::string memAlgo;
  int64_t memBytes = 0;
  std::string l2Algo;
  int64_t l2Bytes = 0;
  uint64_t requests = 0;
  uint64_t memHits = 0;
  uint64_t l2Hits = 0;
  uint64_t pendingHits = 0;
  uint64_t misses = 0;
  uint64_t reqBytes = 0;
  uint64_t hitBytes = 0;
  uint64_t l2WriteBytes = 0;
  int64_t peakBytes = 0;
  int64_t peakItems = 0;
  std::string note;
};

std::vector<std::string> split(const std::string& s, char sep) {
  std::vector<std::string> out;
  std::stringstream ss(s);
  std::string item;
  while (std::getline(ss, item, sep)) {
    if (!item.empty())
      out.push_back(item);
  }
  return out;
}

int64_t parseSize(const std::string& s) {
  char* end = nullptr;
  double v = std::strtod(s.c_str(), &end);
  std::string unit(end);
  for (char& c : unit)
    c = static_cast<char>(std::toupper(c));
  if (unit == "" || unit == "B")
    return static_cast<int64_t>(v);
  if (unit == "KB" || unit == "K" || unit == "KIB")
    return static_cast<int64_t>(v * 1024);
  if (unit == "MB" || unit == "M" || unit == "MIB")
    return static_cast<int64_t>(v * 1024 * 1024);
  if (unit == "GB" || unit == "G" || unit == "GIB")
    return static_cast<int64_t>(v * 1024 * 1024 * 1024);
  std::fprintf(stderr, "bad size: %s\n", s.c_str());
  std::exit(2);
}

std::vector<int64_t> parseSizes(const std::string& s) {
  std::vector<int64_t> out;
  for (const std::string& item : split(s, ','))
    out.push_back(parseSize(item));
  return out;
}

int64_t percentile(std::vector<int64_t> v, double p) {
  if (v.empty())
    return 0;
  std::sort(v.begin(), v.end());
  size_t i = static_cast<size_t>(p * static_cast<double>(v.size() - 1) + 0.5);
  return v[std::min(i, v.size() - 1)];
}

Trace loadTrace(const std::string& path) {
  std::ifstream in(path);
  if (!in) {
    std::fprintf(stderr, "cannot open %s\n", path.c_str());
    std::exit(2);
  }

  struct Row {
    int64_t tUs;
    char op;
    uint64_t id;
    int64_t size;
    int64_t dur;
    int flag;
  };
  std::vector<Row> rows;
  std::string line;
  while (std::getline(in, line)) {
    Row r{};
    char op = 0;
    if (std::sscanf(
            line.c_str(),
            "%" SCNd64 ",%c,%" SCNu64 ",%" SCNd64 ",%" SCNd64 ",%d",
            &r.tUs,
            &op,
            &r.id,
            &r.size,
            &r.dur,
            &r.flag) != 6)
      continue; // header or malformed
    r.op = op;
    rows.push_back(r);
  }

  // One size per object: the last stored size, else the last hit size.
  // Objects never stored nor hit were not cacheable; no policy could hold
  // them, so their lookups are left out of the simulation.
  std::unordered_map<uint64_t, int64_t> storedSize, hitSize;
  for (const Row& r : rows) {
    if (r.op == 'S' && r.flag == 1)
      storedSize[r.id] = r.size;
    else if (r.op == 'H')
      hitSize[r.id] = r.size;
  }
  auto sizeOf = [&](uint64_t id) -> int64_t {
    if (auto it = storedSize.find(id); it != storedSize.end())
      return std::max<int64_t>(it->second, 1);
    if (auto it = hitSize.find(id); it != hitSize.end())
      return std::max<int64_t>(it->second, 1);
    return -1;
  };

  Trace t;
  std::unordered_map<uint64_t, bool> storedSoFar;
  for (const Row& r : rows) {
    switch (r.op) {
    case 'H':
    case 'M': {
      ++t.lookups;
      const bool hit = r.op == 'H';
      if (hit) {
        ++t.hits;
        t.durHit.push_back(r.dur);
        if (r.flag == 1)
          ++t.expiredHits;
        if (!storedSoFar.count(r.id))
          ++t.carriedOverHits;
      } else {
        ++t.misses;
        t.durMiss.push_back(r.dur);
      }
      const int64_t size = sizeOf(r.id);
      if (size < 0) {
        ++t.uncacheableLookups;
        break;
      }
      if (hit)
        ++t.cacheableHits;
      t.reqs.push_back(Req{r.tUs, r.id, size, INT64_MAX, t.lookups});
      break;
    }
    case 'S':
      ++t.stores;
      t.durStore.push_back(r.dur);
      if (r.flag == 1)
        storedSoFar[r.id] = true;
      break;
    case 'P':
      ++t.prunes;
      t.durPrune.push_back(r.dur);
      break;
    default:
      break;
    }
  }

  // Oracle field for Belady: the vtime (1-based request index, matching
  // libCacheSim's cache->n_req) of the next request for the same object.
  std::unordered_map<uint64_t, int64_t> next;
  for (int64_t i = static_cast<int64_t>(t.reqs.size()) - 1; i >= 0; --i) {
    Req& r = t.reqs[static_cast<size_t>(i)];
    auto it = next.find(r.id);
    r.nextVtime = it == next.end() ? INT64_MAX : it->second;
    next[r.id] = i + 1;
  }
  return t;
}

void fillRequest(request_t* req, const Req& r) {
  req->obj_id = r.id;
  req->obj_size = r.size;
  req->clock_time = r.tUs / 1000000;
  req->next_access_vtime = r.nextVtime;
  req->valid = true;
}

cache_t* makeCache(const std::string& algo, int64_t size, int64_t nReq) {
  common_cache_params_t params{};
  params.cache_size = static_cast<uint64_t>(size);
  params.hashpower = 20;
  params.n_total_req = nReq;
  return create_cache_by_name(algo.c_str(), params, nullptr);
}

void account(Result& res, const Req& r, bool hit) {
  res.requests++;
  res.reqBytes += static_cast<uint64_t>(r.size);
  if (hit)
    res.hitBytes += static_cast<uint64_t>(r.size);
}

// Model of SqliteCache as configured by UnityExternals.cpp: every cacheable
// response is stored; nothing is evicted until prune() runs, once every
// `pruneEvery` lookups, and then the least recently accessed rows (by whole
// seconds, ties by rowid) are deleted down to `maxItems`. There is no byte
// limit. Expiry-based deletion is not modelled.
Result runSqliteModel(const Trace& t, int64_t maxItems, int64_t pruneEvery) {
  struct Entry {
    int64_t lastSec;
    int64_t rowid;
    int64_t size;
  };
  std::unordered_map<uint64_t, Entry> rows;
  int64_t nextRowid = 1;
  int64_t bytes = 0;
  uint64_t nextPrune = static_cast<uint64_t>(pruneEvery);

  Result res;
  res.scenario = "sqlite-current";
  res.memAlgo = "sqlite-lru-items";
  res.note = "maxItems=" + std::to_string(maxItems) +
             " pruneEvery=" + std::to_string(pruneEvery);

  auto prune = [&]() {
    if (static_cast<int64_t>(rows.size()) <= maxItems)
      return;
    std::vector<std::pair<std::pair<int64_t, int64_t>, uint64_t>> order;
    order.reserve(rows.size());
    for (const auto& [id, e] : rows)
      order.push_back({{e.lastSec, e.rowid}, id});
    std::sort(order.begin(), order.end());
    const size_t toDelete = rows.size() - static_cast<size_t>(maxItems);
    for (size_t i = 0; i < toDelete; ++i) {
      auto it = rows.find(order[i].second);
      bytes -= it->second.size;
      rows.erase(it);
    }
  };

  for (const Req& r : t.reqs) {
    while (nextPrune <= r.lookupCount) {
      prune();
      nextPrune += static_cast<uint64_t>(pruneEvery);
    }
    const int64_t sec = r.tUs / 1000000;
    auto it = rows.find(r.id);
    const bool hit = it != rows.end();
    if (hit) {
      it->second.lastSec = sec;
      res.memHits++;
    } else {
      rows[r.id] = Entry{sec, nextRowid++, r.size};
      bytes += r.size;
      res.misses++;
    }
    account(res, r, hit);
    res.peakBytes = std::max(res.peakBytes, bytes);
    res.peakItems =
        std::max(res.peakItems, static_cast<int64_t>(rows.size()));
  }
  return res;
}

// A memory cache run by `memAlgo`. When l2Size > 0, objects the memory cache
// evicts are written to a second tier (the LMDB model) run by `l2Algo`.
//
// Evictions are found by comparing a shadow copy of what memory holds with
// the policy's own state every `spillBatch` requests, which works for every
// libCacheSim policy, including those that cannot name their next victim in
// advance. It also matches the planned design: evictions queue in a spill
// buffer that a background writer commits to LMDB in batches. A lookup for an
// object still in that buffer is counted as a `pending` hit. An object that
// is already in the second tier is not written again. An object the memory
// policy refuses to admit is written to the second tier straight away.
Result runTiered(
    const Trace& t,
    const std::string& memAlgo,
    int64_t memSize,
    const std::string& l2Algo,
    int64_t l2Size,
    int64_t spillBatch) {
  Result res;
  res.memAlgo = memAlgo;
  res.memBytes = memSize;
  const int64_t nReq = static_cast<int64_t>(t.reqs.size());

  cache_t* mem = makeCache(memAlgo, memSize, nReq);
  if (mem == nullptr) {
    res.scenario = "error";
    res.note = "unknown or unsupported algorithm";
    return res;
  }

  cache_t* l2 = nullptr;
  if (l2Size > 0) {
    l2 = makeCache(l2Algo, l2Size, nReq);
    res.l2Algo = l2Algo;
    res.l2Bytes = l2Size;
    if (l2 == nullptr) {
      mem->cache_free(mem);
      res.scenario = "error";
      res.note = "unknown second-tier algorithm";
      return res;
    }
  }
  res.scenario = l2 ? "tiered" : "memory";

  request_t* req = new_request();
  request_t* probe = new_request();

  std::unordered_map<uint64_t, int64_t> resident;
  int64_t residentBytes = 0;
  uint64_t accountingMismatches = 0;

  auto spill = [&]() {
    if (mem->get_occupied_byte(mem) == residentBytes)
      return; // nothing evicted since the last spill
    for (auto it = resident.begin(); it != resident.end();) {
      probe->obj_id = it->first;
      probe->obj_size = it->second;
      probe->next_access_vtime = INT64_MAX;
      probe->valid = true;
      if (mem->find(mem, probe, false) != nullptr) {
        ++it;
        continue;
      }
      residentBytes -= it->second;
      if (l2->find(l2, probe, false) == nullptr) {
        l2->get(l2, probe); // inserts, evicting from the second tier as needed
        res.l2WriteBytes += static_cast<uint64_t>(it->second);
      }
      it = resident.erase(it);
    }
    if (mem->get_occupied_byte(mem) != residentBytes)
      ++accountingMismatches;
  };

  for (int64_t i = 0; i < nReq; ++i) {
    const Req& r = t.reqs[static_cast<size_t>(i)];
    fillRequest(req, r);

    const bool wasResident = l2 && resident.count(r.id) != 0;
    const bool memHit = mem->get(mem, req);
    bool hit = memHit;
    if (memHit) {
      res.memHits++;
    } else if (wasResident) {
      // Evicted, but still waiting in the spill buffer.
      res.pendingHits++;
      hit = true;
    } else if (l2 && l2->find(l2, req, true) != nullptr) {
      res.l2Hits++;
      hit = true;
    } else {
      res.misses++;
    }
    account(res, r, hit);

    if (l2 && !memHit && !wasResident) {
      if (mem->find(mem, req, false)) {
        resident[r.id] = r.size;
        residentBytes += r.size;
      } else if (l2->find(l2, req, false) == nullptr) {
        // The memory policy refused to admit the object (W-TinyLFU's filter,
        // for example). The response still goes to the second tier.
        l2->get(l2, req);
        res.l2WriteBytes += static_cast<uint64_t>(r.size);
      }
    }
    if (l2 && ((i + 1) % spillBatch == 0 || i + 1 == nReq))
      spill();

    const int64_t occupied =
        mem->get_occupied_byte(mem) + (l2 ? l2->get_occupied_byte(l2) : 0);
    const int64_t items =
        mem->get_n_obj(mem) + (l2 ? l2->get_n_obj(l2) : 0);
    res.peakBytes = std::max(res.peakBytes, occupied);
    res.peakItems = std::max(res.peakItems, items);
  }

  if (accountingMismatches > 0) {
    res.note = "eviction tracking disagreed with the policy's byte count " +
               std::to_string(accountingMismatches) + " times";
  }

  free_request(req);
  free_request(probe);
  mem->cache_free(mem);
  if (l2)
    l2->cache_free(l2);
  return res;
}

void printHeader() {
  std::printf(
      "scenario,mem_algo,mem_bytes,l2_algo,l2_bytes,requests,mem_hits,"
      "l2_hits,pending_hits,misses,hit_ratio,byte_hit_ratio,l2_write_bytes,"
      "peak_bytes,peak_items,note\n");
}

void printResult(const Result& r) {
  const uint64_t hits = r.memHits + r.l2Hits + r.pendingHits;
  const double hitRatio =
      r.requests ? static_cast<double>(hits) / static_cast<double>(r.requests)
                 : 0.0;
  const double byteHitRatio =
      r.reqBytes ? static_cast<double>(r.hitBytes) /
                       static_cast<double>(r.reqBytes)
                 : 0.0;
  std::printf(
      "%s,%s,%" PRId64 ",%s,%" PRId64 ",%" PRIu64 ",%" PRIu64 ",%" PRIu64
      ",%" PRIu64 ",%" PRIu64 ",%.5f,%.5f,%" PRIu64 ",%" PRId64 ",%" PRId64
      ",\"%s\"\n",
      r.scenario.c_str(),
      r.memAlgo.c_str(),
      r.memBytes,
      r.l2Algo.c_str(),
      r.l2Bytes,
      r.requests,
      r.memHits,
      r.l2Hits,
      r.pendingHits,
      r.misses,
      hitRatio,
      byteHitRatio,
      r.l2WriteBytes,
      r.peakBytes,
      r.peakItems,
      r.note.c_str());
  std::fflush(stdout);
}

void printTraceSummary(const Trace& t) {
  uint64_t bytes = 0;
  std::unordered_map<uint64_t, int64_t> unique;
  for (const Req& r : t.reqs) {
    bytes += static_cast<uint64_t>(r.size);
    unique[r.id] = r.size;
  }
  uint64_t uniqueBytes = 0;
  for (const auto& [id, size] : unique)
    uniqueBytes += static_cast<uint64_t>(size);

  std::fprintf(
      stderr,
      "trace: %" PRIu64 " lookups (%" PRIu64 " hit, %" PRIu64
      " miss), %" PRIu64 " stores, %" PRIu64 " prunes\n",
      t.lookups,
      t.hits,
      t.misses,
      t.stores,
      t.prunes);
  std::fprintf(
      stderr,
      "  cacheable lookups simulated: %zu (%" PRIu64
      " uncacheable left out), %zu unique objects, %.1f MB requested, "
      "%.1f MB unique\n",
      t.reqs.size(),
      t.uncacheableLookups,
      unique.size(),
      static_cast<double>(bytes) / 1048576.0,
      static_cast<double>(uniqueBytes) / 1048576.0);
  std::fprintf(
      stderr,
      "  observed SQLite hits: %" PRIu64 " (%" PRIu64
      " on entries from before this trace, %" PRIu64 " expired)\n",
      t.hits,
      t.carriedOverHits,
      t.expiredHits);
  auto lat = [](const char* name, const std::vector<int64_t>& v) {
    std::fprintf(
        stderr,
        "  %-6s latency us: n=%zu p50=%" PRId64 " p95=%" PRId64
        " p99=%" PRId64 " max=%" PRId64 "\n",
        name,
        v.size(),
        percentile(v, 0.50),
        percentile(v, 0.95),
        percentile(v, 0.99),
        percentile(v, 1.0));
  };
  lat("hit", t.durHit);
  lat("miss", t.durMiss);
  lat("store", t.durStore);
  lat("prune", t.durPrune);
}

void usage() {
  std::fprintf(
      stderr,
      "usage: tilesim TRACE.csv [options]\n"
      "  --mem-sizes LIST     memory budgets (default 32MB,64MB,128MB,256MB,"
      "512MB)\n"
      "  --l2-sizes LIST      LMDB-tier budgets (default 512MB,1GB,2GB)\n"
      "  --algos LIST         memory-only policies to compare\n"
      "  --tier-algos LIST    memory policies to put in front of the LMDB "
      "tier\n"
      "  --l2-algo NAME       LMDB-tier policy (default fifo)\n"
      "  --sqlite-max-items LIST  SqliteCache maxItems (default 4096)\n"
      "  --sqlite-prune-every N   requests per prune (default 10000)\n"
      "  --spill-batch N      requests between spills (default 64)\n");
}

Options parseArgs(int argc, char** argv) {
  Options o;
  o.memSizes = parseSizes("32MB,64MB,128MB,256MB,512MB");
  o.l2Sizes = parseSizes("512MB,1GB,2GB");
  o.algos = split(
      "lru,fifo,arc,s3fifo,sieve,wtinyLFU,twoq,lirs,clock,CAR,lecar,cacheus,"
      "lhd,gdsf,lfuda,slru,beladySize",
      ',');
  o.tierAlgos = split("lru,arc,s3fifo,sieve,wtinyLFU", ',');
  o.sqliteMaxItems = {4096};

  for (int i = 1; i < argc; ++i) {
    std::string a = argv[i];
    auto value = [&]() -> std::string {
      if (i + 1 >= argc) {
        usage();
        std::exit(2);
      }
      return argv[++i];
    };
    if (a == "--mem-sizes")
      o.memSizes = parseSizes(value());
    else if (a == "--l2-sizes")
      o.l2Sizes = parseSizes(value());
    else if (a == "--algos")
      o.algos = split(value(), ',');
    else if (a == "--tier-algos")
      o.tierAlgos = split(value(), ',');
    else if (a == "--l2-algo")
      o.l2Algo = value();
    else if (a == "--sqlite-max-items") {
      o.sqliteMaxItems.clear();
      for (const std::string& s : split(value(), ','))
        o.sqliteMaxItems.push_back(std::stoll(s));
    } else if (a == "--sqlite-prune-every")
      o.sqlitePruneEvery = std::stoll(value());
    else if (a == "--spill-batch")
      o.spillBatch = std::max<int64_t>(1, std::stoll(value()));
    else if (a == "-h" || a == "--help") {
      usage();
      std::exit(0);
    } else if (o.tracePath.empty())
      o.tracePath = a;
    else {
      usage();
      std::exit(2);
    }
  }
  if (o.tracePath.empty()) {
    usage();
    std::exit(2);
  }
  return o;
}

} // namespace

int main(int argc, char** argv) {
  const Options o = parseArgs(argc, argv);
  const Trace t = loadTrace(o.tracePath);
  printTraceSummary(t);
  if (t.reqs.empty()) {
    std::fprintf(stderr, "no cacheable lookups in trace\n");
    return 1;
  }

  printHeader();

  // What the plugin actually achieved while recording.
  Result observed;
  observed.scenario = "observed";
  observed.memAlgo = "sqlite";
  for (const Req& r : t.reqs)
    observed.reqBytes += static_cast<uint64_t>(r.size);
  observed.requests = t.reqs.size();
  observed.memHits = t.cacheableHits;
  observed.misses = t.reqs.size() - t.cacheableHits;
  observed.note = "hit bytes not recorded; byte_hit_ratio is 0";
  printResult(observed);

  for (int64_t maxItems : o.sqliteMaxItems)
    printResult(runSqliteModel(t, maxItems, o.sqlitePruneEvery));

  for (int64_t memSize : o.memSizes)
    for (const std::string& algo : o.algos)
      printResult(runTiered(t, algo, memSize, o.l2Algo, 0, o.spillBatch));

  for (int64_t memSize : o.memSizes)
    for (int64_t l2Size : o.l2Sizes)
      for (const std::string& algo : o.tierAlgos)
        printResult(
            runTiered(t, algo, memSize, o.l2Algo, l2Size, o.spillBatch));

  return 0;
}
