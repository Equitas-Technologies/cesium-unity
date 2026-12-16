// Tests TieredCacheDatabase, and replays a request-cache trace through it.
//
//   TestTieredCache                      run the checks
//   TestTieredCache --replay TRACE.csv [--memory-mb N] [--disk-mb N]
//
// A replay looks up every cacheable request in a CESIUM_CACHE_TRACE trace and
// stores it on a miss, as Tools~/cache-sim/tilesim does, so the hit ratios can
// be compared with the simulator's.

#include "TieredCacheDatabase.h"

#include <spdlog/sinks/null_sink.h>
#include <spdlog/spdlog.h>

#include <algorithm>
#include <chrono>
#include <cinttypes>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <string>
#include <unordered_map>
#include <vector>

using namespace CesiumAsync;
using namespace CesiumForUnityNative;

namespace {

int failures = 0;

#define CHECK(condition)                                                       \
  do {                                                                         \
    if (!(condition)) {                                                        \
      std::fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #condition); \
      ++failures;                                                              \
    }                                                                          \
  } while (false)

std::shared_ptr<spdlog::logger> quietLogger() {
  return std::make_shared<spdlog::logger>(
      "test",
      std::make_shared<spdlog::sinks::null_sink_mt>());
}

std::filesystem::path makeDirectory() {
  auto directory = std::filesystem::temp_directory_path() /
                   ("tiered-cache-test-" + std::to_string(std::rand()));
  std::filesystem::create_directories(directory);
  return directory;
}

std::vector<std::byte> payload(size_t size, uint8_t seed) {
  std::vector<std::byte> data(size);
  for (size_t i = 0; i < size; ++i)
    data[i] = std::byte(uint8_t(seed + i * 31));
  return data;
}

void store(
    TieredCacheDatabase& cache,
    const std::string& key,
    const std::vector<std::byte>& data,
    uint16_t status = 200) {
  HttpHeaders requestHeaders{{"Accept", "*/*"}};
  HttpHeaders responseHeaders{
      {"Content-Type", "application/octet-stream"},
      {"Cache-Control", "max-age=3600"}};
  CHECK(cache.storeEntry(
      key,
      1234567890,
      "https://example.test/" + key,
      "GET",
      requestHeaders,
      status,
      responseHeaders,
      std::span<const std::byte>(data)));
}

bool holds(
    const TieredCacheDatabase& cache,
    const std::string& key,
    const std::vector<std::byte>& data) {
  std::optional<CacheItem> item = cache.getEntry(key);
  return item && item->cacheResponse.data == data;
}

size_t filesIn(const std::filesystem::path& directory) {
  size_t count = 0;
  for ([[maybe_unused]] const auto& entry :
       std::filesystem::directory_iterator(directory))
    ++count;
  return count;
}

void testRoundTrip() {
  const auto directory = makeDirectory();
  TieredCacheDatabase cache(quietLogger(), {1 << 20, 4 << 20, directory.string()});
  const auto data = payload(1000, 1);
  store(cache, "a", data, 203);

  std::optional<CacheItem> item = cache.getEntry("a");
  CHECK(item.has_value());
  if (item) {
    CHECK(item->expiryTime == 1234567890);
    CHECK(item->cacheRequest.method == "GET");
    CHECK(item->cacheRequest.url == "https://example.test/a");
    CHECK(item->cacheRequest.headers.at("accept") == "*/*");
    CHECK(item->cacheResponse.statusCode == 203);
    CHECK(item->cacheResponse.headers.at("content-type") == "application/octet-stream");
    CHECK(item->cacheResponse.data == data);
  }
  CHECK(!cache.getEntry("missing").has_value());

  // Storing again replaces the response.
  const auto replacement = payload(10, 9);
  store(cache, "a", replacement);
  CHECK(holds(cache, "a", replacement));
  CHECK(cache.prune());

#ifdef CESIUM_UNITY_LMDB
  CHECK(cache.hasDiskTier());
#ifndef _WIN32
  // The LMDB file is unlinked once it is open.
  CHECK(filesIn(directory) == 0);
#endif
#endif
  std::filesystem::remove_all(directory);
}

void testSpillToDisk() {
  const auto directory = makeDirectory();
  TieredCacheDatabase cache(quietLogger(), {64 << 10, 16 << 20, directory.string(), 4});
  std::vector<std::vector<std::byte>> responses;
  for (int i = 0; i < 100; ++i) {
    responses.push_back(payload(4000 + i, uint8_t(i)));
    store(cache, "tile-" + std::to_string(i), responses.back());
  }
  cache.flush();

  TieredCacheDatabase::Statistics stats = cache.statistics();
  CHECK(stats.memoryBytesUsed <= 64 << 10);
  CHECK(stats.memoryEntries > 0);
  // Every response that did not fit waits for, or has reached, the disk tier.
#ifdef CESIUM_UNITY_LMDB
  CHECK(stats.diskWrites > 0);
  CHECK(stats.pendingEntries == 0);
  // Every response is still readable, from one tier or the other.
  for (int i = 0; i < 100; ++i)
    CHECK(holds(cache, "tile-" + std::to_string(i), responses[size_t(i)]));
  stats = cache.statistics();
  CHECK(stats.diskHits > 0);
  CHECK(stats.misses == 0);

  // A response read back from LMDB is not written again when evicted.
  const uint64_t writes = stats.diskWrites;
  for (int round = 0; round < 3; ++round)
    for (int i = 0; i < 100; ++i)
      cache.getEntry("tile-" + std::to_string(i));
  cache.flush();
  CHECK(cache.statistics().diskWrites == writes);

  CHECK(cache.clearAll());
  CHECK(!cache.getEntry("tile-0").has_value());
  stats = cache.statistics();
  CHECK(stats.memoryEntries == 0);
  CHECK(stats.diskEntries == 0);
#endif
  std::filesystem::remove_all(directory);
}

void testSpillBufferHit() {
#ifdef CESIUM_UNITY_LMDB
  const auto directory = makeDirectory();
  // A batch larger than anything stored keeps evictions in the spill buffer.
  TieredCacheDatabase cache(quietLogger(), {16 << 10, 16 << 20, directory.string(), 1000});
  for (int i = 0; i < 20; ++i)
    store(cache, "s" + std::to_string(i), payload(3000, uint8_t(i)));
  CHECK(cache.statistics().pendingEntries > 0);
  for (int i = 0; i < 20; ++i)
    CHECK(holds(cache, "s" + std::to_string(i), payload(3000, uint8_t(i))));
  const TieredCacheDatabase::Statistics stats = cache.statistics();
  CHECK(stats.spillHits > 0);
  CHECK(stats.misses == 0);
  std::filesystem::remove_all(directory);
#endif
}

void testDiskEviction() {
#ifdef CESIUM_UNITY_LMDB
  const auto directory = makeDirectory();
  TieredCacheDatabase cache(quietLogger(), {32 << 10, 256 << 10, directory.string(), 8});
  for (int i = 0; i < 200; ++i)
    store(cache, "t" + std::to_string(i), payload(8000, uint8_t(i)));
  cache.flush();
  const TieredCacheDatabase::Statistics stats = cache.statistics();
  CHECK(stats.diskBytesUsed <= 256 << 10);
  CHECK(stats.diskEvictions > 0);
  CHECK(stats.diskErrors == 0);
  // First in, first out: the oldest are gone, the newest remain.
  CHECK(!cache.getEntry("t0").has_value());
  CHECK(holds(cache, "t199", payload(8000, uint8_t(199))));
  std::filesystem::remove_all(directory);
#endif
}

void testGdsfKeepsSmallPopularResponses() {
  TieredCacheDatabase cache(quietLogger(), {100 << 10, 0, ""});
  // Small responses read often.
  for (int i = 0; i < 20; ++i)
    store(cache, "small-" + std::to_string(i), payload(1000, uint8_t(i)));
  for (int round = 0; round < 5; ++round)
    for (int i = 0; i < 20; ++i)
      cache.getEntry("small-" + std::to_string(i));
  // Large responses read once.
  for (int i = 0; i < 10; ++i)
    store(cache, "large-" + std::to_string(i), payload(30000, uint8_t(i)));
  for (int i = 0; i < 20; ++i)
    CHECK(cache.getEntry("small-" + std::to_string(i)).has_value());
  CHECK(!cache.hasDiskTier());
  CHECK(cache.statistics().memoryBytesUsed <= 100 << 10);
}

void testMemoryOnlyRejectsOversized() {
  TieredCacheDatabase cache(quietLogger(), {10 << 10, 0, ""});
  store(cache, "big", payload(20000, 1));
  CHECK(!cache.getEntry("big").has_value());
  CHECK(cache.statistics().memoryBytesUsed == 0);
}

void testRemovesStaleFiles() {
  const auto directory = makeDirectory();
  std::ofstream(directory / "cesium-request-cache.sqlite") << "old";
  std::ofstream(directory / "cesium-request-cache.sqlite-wal") << "old";
  std::ofstream(directory / "cesium-request-cache-1-2.mdb") << "old";
  std::ofstream(directory / "unrelated.txt") << "keep";
  {
    TieredCacheDatabase cache(quietLogger(), {1 << 20, 1 << 20, directory.string()});
  }
  CHECK(!std::filesystem::exists(directory / "cesium-request-cache.sqlite"));
  CHECK(!std::filesystem::exists(directory / "cesium-request-cache.sqlite-wal"));
  CHECK(!std::filesystem::exists(directory / "cesium-request-cache-1-2.mdb"));
  CHECK(std::filesystem::exists(directory / "unrelated.txt"));
  CHECK(filesIn(directory) == 1);
  std::filesystem::remove_all(directory);
}

struct Request {
  uint64_t id;
  int64_t size;
};

std::vector<Request> loadTrace(const char* path) {
  std::ifstream in(path);
  if (!in) {
    std::fprintf(stderr, "cannot open %s\n", path);
    std::exit(2);
  }
  struct Row {
    char op;
    uint64_t id;
    int64_t size;
    int flag;
  };
  std::vector<Row> rows;
  std::string line;
  while (std::getline(in, line)) {
    int64_t t = 0, dur = 0;
    Row r{};
    if (std::sscanf(
            line.c_str(),
            "%" SCNd64 ",%c,%" SCNu64 ",%" SCNd64 ",%" SCNd64 ",%d",
            &t,
            &r.op,
            &r.id,
            &r.size,
            &dur,
            &r.flag) == 6)
      rows.push_back(r);
  }
  // As tilesim: one size per object, and lookups of objects that were never
  // stored nor hit are left out.
  std::unordered_map<uint64_t, int64_t> stored, hit;
  for (const Row& r : rows) {
    if (r.op == 'S' && r.flag == 1)
      stored[r.id] = r.size;
    else if (r.op == 'H')
      hit[r.id] = r.size;
  }
  std::vector<Request> requests;
  for (const Row& r : rows) {
    if (r.op != 'H' && r.op != 'M')
      continue;
    int64_t size = -1;
    if (auto it = stored.find(r.id); it != stored.end())
      size = it->second;
    else if (auto it2 = hit.find(r.id); it2 != hit.end())
      size = it2->second;
    if (size >= 0)
      requests.push_back({r.id, std::max<int64_t>(size, 1)});
  }
  return requests;
}

double percentile(std::vector<double>& values, double p) {
  if (values.empty())
    return 0.0;
  std::sort(values.begin(), values.end());
  return values[size_t(p * double(values.size() - 1) + 0.5)];
}

int replay(const char* path, uint64_t memoryMb, uint64_t diskMb) {
  const std::vector<Request> requests = loadTrace(path);
  const auto directory = makeDirectory();
  TieredCacheDatabase cache(
      quietLogger(),
      {memoryMb << 20, diskMb << 20, directory.string()});

  std::vector<double> hitUs, storeUs;
  std::vector<std::byte> data;
  const auto start = std::chrono::steady_clock::now();
  for (const Request& r : requests) {
    const std::string key = std::to_string(r.id);
    auto t0 = std::chrono::steady_clock::now();
    std::optional<CacheItem> item = cache.getEntry(key);
    auto t1 = std::chrono::steady_clock::now();
    if (item) {
      hitUs.push_back(std::chrono::duration<double, std::micro>(t1 - t0).count());
      if (item->cacheResponse.data.size() != size_t(r.size))
        ++failures;
      continue;
    }
    data.assign(size_t(r.size), std::byte(r.id & 0xff));
    t0 = std::chrono::steady_clock::now();
    store(cache, key, data);
    t1 = std::chrono::steady_clock::now();
    storeUs.push_back(std::chrono::duration<double, std::micro>(t1 - t0).count());
  }
  cache.flush();
  const double seconds =
      std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count();

  const TieredCacheDatabase::Statistics s = cache.statistics();
  const double lookups = double(requests.size());
  std::printf(
      "%s\n  %" PRIu64 " MB memory + %" PRIu64 " MB disk, %zu lookups in %.1f s\n"
      "  hit ratio %.3f: %.1f%% memory, %.1f%% spill buffer, %.1f%% disk\n"
      "  hit p50 %.1f us, p95 %.1f us, p99 %.1f us; store p50 %.1f us, p95 %.1f us\n"
      "  %" PRIu64 " MB written to disk, %" PRIu64 " disk evictions, %" PRIu64
      " spill drops, %" PRIu64 " disk errors\n",
      path,
      memoryMb,
      diskMb,
      requests.size(),
      seconds,
      double(s.memoryHits + s.spillHits + s.diskHits) / lookups,
      100.0 * double(s.memoryHits) / lookups,
      100.0 * double(s.spillHits) / lookups,
      100.0 * double(s.diskHits) / lookups,
      percentile(hitUs, 0.5),
      percentile(hitUs, 0.95),
      percentile(hitUs, 0.99),
      percentile(storeUs, 0.5),
      percentile(storeUs, 0.95),
      s.diskWriteBytes >> 20,
      s.diskEvictions,
      s.spillDrops,
      s.diskErrors);
  std::filesystem::remove_all(directory);
  return failures == 0 ? 0 : 1;
}

} // namespace

int main(int argc, char** argv) {
  if (argc >= 3 && std::string(argv[1]) == "--replay") {
    uint64_t memoryMb = 128, diskMb = 1024;
    for (int i = 3; i + 1 < argc; i += 2) {
      if (std::string(argv[i]) == "--memory-mb")
        memoryMb = std::strtoull(argv[i + 1], nullptr, 10);
      else if (std::string(argv[i]) == "--disk-mb")
        diskMb = std::strtoull(argv[i + 1], nullptr, 10);
    }
    return replay(argv[2], memoryMb, diskMb);
  }

  testRoundTrip();
  testSpillToDisk();
  testSpillBufferHit();
  testDiskEviction();
  testGdsfKeepsSmallPopularResponses();
  testMemoryOnlyRejectsOversized();
  testRemovesStaleFiles();
  if (failures == 0)
    std::printf("TieredCacheDatabase: all checks passed\n");
  return failures == 0 ? 0 : 1;
}
