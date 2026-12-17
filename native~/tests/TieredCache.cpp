// Replays a request-cache trace through cesium-native's TieredCacheDatabase,
// and checks the plugin's own request cache file handling. The cache's own
// tests are in cesium-native's CesiumAsync/test/TestTieredCacheDatabase.cpp.
//
//   TestTieredCache                      run the checks
//   TestTieredCache --replay TRACE.csv [--memory-mb N] [--disk-mb N]
//                   [--persistent-dir DIR]
//
// A replay looks up every cacheable request in a CESIUM_CACHE_TRACE trace and
// stores it on a miss, as Tools~/cache-sim/tilesim does, so the hit ratios can
// be compared with the simulator's. With --persistent-dir, the cache is
// persistent and kept in DIR, so a second replay starts with what the first
// one stored.

#include "LegacyRequestCache.h"

#include <CesiumAsync/TieredCacheDatabase.h>

#include <spdlog/sinks/null_sink.h>
#include <spdlog/spdlog.h>

#include <algorithm>
#include <chrono>
#include <cinttypes>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <optional>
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

size_t filesIn(const std::filesystem::path& directory) {
  size_t count = 0;
  for ([[maybe_unused]] const auto& entry :
       std::filesystem::directory_iterator(directory))
    ++count;
  return count;
}

void testRemovesLegacyRequestCache() {
  const auto directory = makeDirectory();
  std::ofstream(directory / "cesium-request-cache.sqlite") << "old";
  std::ofstream(directory / "cesium-request-cache.sqlite-wal") << "old";
  std::ofstream(directory / "cesium-request-cache.sqlite-shm") << "old";
  std::ofstream(directory / "cesium-request-cache.mdb") << "keep";
  std::ofstream(directory / "unrelated.txt") << "keep";
  removeLegacyRequestCache(directory);
  CHECK(!std::filesystem::exists(directory / "cesium-request-cache.sqlite"));
  CHECK(!std::filesystem::exists(directory / "cesium-request-cache.sqlite-wal"));
  CHECK(!std::filesystem::exists(directory / "cesium-request-cache.sqlite-shm"));
  CHECK(std::filesystem::exists(directory / "cesium-request-cache.mdb"));
  CHECK(std::filesystem::exists(directory / "unrelated.txt"));
  CHECK(filesIn(directory) == 2);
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

int replay(
    const char* path,
    uint64_t memoryMb,
    uint64_t diskMb,
    const std::string& persistentDirectory) {
  const std::vector<Request> requests = loadTrace(path);
  const bool persistent = !persistentDirectory.empty();
  const auto directory = persistent
                             ? std::filesystem::path(persistentDirectory)
                             : makeDirectory();
  TieredCacheDatabase::Options options;
  options.memoryBytes = memoryMb << 20;
  options.diskBytes = diskMb << 20;
  options.directory = directory.string();
  options.persistent = persistent;
  std::optional<TieredCacheDatabase> cache;
  cache.emplace(quietLogger(), options);
  if (persistent && !cache->isPersistent())
    std::printf("warning: the cache in %s is not persistent\n", options.directory.c_str());
  const size_t reopened = cache->statistics().diskEntries;

  std::vector<double> hitUs, storeUs;
  std::vector<std::byte> data;
  const auto start = std::chrono::steady_clock::now();
  for (const Request& r : requests) {
    const std::string key = std::to_string(r.id);
    auto t0 = std::chrono::steady_clock::now();
    std::optional<CacheItem> item = cache->getEntry(key);
    auto t1 = std::chrono::steady_clock::now();
    if (item) {
      hitUs.push_back(std::chrono::duration<double, std::micro>(t1 - t0).count());
      if (item->cacheResponse.data.size() != size_t(r.size))
        ++failures;
      continue;
    }
    data.assign(size_t(r.size), std::byte(r.id & 0xff));
    t0 = std::chrono::steady_clock::now();
    store(*cache, key, data);
    t1 = std::chrono::steady_clock::now();
    storeUs.push_back(std::chrono::duration<double, std::micro>(t1 - t0).count());
  }
  cache->flush();
  const double seconds =
      std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count();

  const TieredCacheDatabase::Statistics s = cache->statistics();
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
  if (persistent) {
    // Time what the destructor waits for: the writes still queued.
    const auto closeStart = std::chrono::steady_clock::now();
    cache.reset();
    std::printf(
        "  persistent: %zu responses reopened; closing took %.1f ms\n",
        reopened,
        std::chrono::duration<double, std::milli>(
            std::chrono::steady_clock::now() - closeStart)
            .count());
  } else {
    std::filesystem::remove_all(directory);
  }
  return failures == 0 ? 0 : 1;
}

} // namespace

int main(int argc, char** argv) {
  if (argc >= 3 && std::string(argv[1]) == "--replay") {
    uint64_t memoryMb = 128, diskMb = 1024;
    std::string persistentDirectory;
    for (int i = 3; i + 1 < argc; i += 2) {
      if (std::string(argv[i]) == "--memory-mb")
        memoryMb = std::strtoull(argv[i + 1], nullptr, 10);
      else if (std::string(argv[i]) == "--disk-mb")
        diskMb = std::strtoull(argv[i + 1], nullptr, 10);
      else if (std::string(argv[i]) == "--persistent-dir")
        persistentDirectory = argv[i + 1];
    }
    return replay(argv[2], memoryMb, diskMb, persistentDirectory);
  }

  testRemovesLegacyRequestCache();
  if (failures == 0)
    std::printf("TestTieredCache: all checks passed\n");
  return failures == 0 ? 0 : 1;
}
