#include "TracingCacheDatabase.h"

#include <CesiumAsync/CacheItem.h>

#include <spdlog/spdlog.h>

#include <atomic>
#include <cstdint>
#include <cstdlib>
#include <ctime>
#include <filesystem>
#include <numeric>
#include <string_view>
#include <system_error>

using namespace CesiumAsync;

namespace CesiumForUnityNative {

namespace {

// FNV-1a is an ordered fold over the bytes, so this must be std::accumulate,
// not std::reduce.
constexpr uint64_t
fnv1a(std::string_view s, uint64_t hash = 0xcbf29ce484222325ULL) {
  return std::accumulate(s.begin(), s.end(), hash, [](uint64_t h, char c) {
    return (h ^ static_cast<uint8_t>(c)) * 0x100000001b3ULL;
  });
}

static_assert(fnv1a("") == 0xcbf29ce484222325ULL);
static_assert(fnv1a("a") == 0xaf63dc4c8601ec8cULL);

} // namespace

TracingCacheDatabase::TracingCacheDatabase(
    std::shared_ptr<ICacheDatabase> pInner,
    const std::string& tracePath)
    : _pInner(std::move(pInner)),
      _origin(Clock::now()),
      _out(tracePath, std::ios::out | std::ios::trunc) {
  if (!this->_out) {
    spdlog::warn("Could not open cache trace file {}", tracePath);
    return;
  }
  this->_out << "t_us,op,id,size,dur_us,flag\n";
  spdlog::info("Recording cache trace to {}", tracePath);
}

TracingCacheDatabase::~TracingCacheDatabase() noexcept {
  std::lock_guard<std::mutex> guard(this->_mutex);
  if (this->_out) {
    this->_out.flush();
  }
}

uint64_t TracingCacheDatabase::hashKey(const std::string& key) {
  const size_t query = key.find('?');
  if (query == std::string::npos) {
    return fnv1a(key);
  }

  // Hash the URL without its `key` parameter. The parameters that remain are
  // hashed in their original order, so equal URLs still hash equally.
  uint64_t hash = fnv1a(std::string_view(key).substr(0, query + 1));
  std::string_view params = std::string_view(key).substr(query + 1);
  while (!params.empty()) {
    const size_t amp = params.find('&');
    const std::string_view param = params.substr(0, amp);
    const std::string_view name = param.substr(0, param.find('='));
    if (name != "key") {
      hash = fnv1a(param, hash);
      hash = fnv1a("&", hash);
    }
    if (amp == std::string_view::npos) {
      break;
    }
    params = params.substr(amp + 1);
  }
  return hash;
}

std::string TracingCacheDatabase::tracePathFromEnvironment(
    const std::string& defaultDirectory) {
  const char* value = std::getenv("CESIUM_CACHE_TRACE");
  if (value == nullptr || value[0] == '\0') {
    return std::string();
  }

  const std::string setting(value);
  const bool absolute =
      setting[0] == '/' || (setting.size() > 1 && setting[1] == ':');
  std::error_code ec;
  if (absolute && !std::filesystem::is_directory(setting, ec)) {
    return setting;
  }

  // A directory gets a new file each time the externals start. The Editor
  // restarts them on every domain reload, which would otherwise truncate the
  // trace recorded so far.
  static std::atomic<int> sequence{0};
  const std::string directory = absolute ? setting : defaultDirectory;
  return directory + "/cesium-cache-trace-" +
         std::to_string(static_cast<long long>(std::time(nullptr))) + "-" +
         std::to_string(sequence++) + ".csv";
}

void TracingCacheDatabase::write(
    Clock::time_point start,
    Clock::time_point end,
    char op,
    uint64_t id,
    uint64_t size,
    int flag) const {
  const auto t =
      std::chrono::duration_cast<std::chrono::microseconds>(start - _origin)
          .count();
  const auto dur =
      std::chrono::duration_cast<std::chrono::microseconds>(end - start)
          .count();
  std::lock_guard<std::mutex> guard(this->_mutex);
  if (this->_out) {
    this->_out << t << ',' << op << ',' << id << ',' << size << ',' << dur
               << ',' << flag << '\n';
    // Flush regularly so quitting without a clean shutdown loses little.
    if (++this->_unflushedRows >= 256) {
      this->_out.flush();
      this->_unflushedRows = 0;
    }
  }
}

std::optional<CacheItem>
TracingCacheDatabase::getEntry(const std::string& key) const {
  const Clock::time_point start = Clock::now();
  std::optional<CacheItem> result = this->_pInner->getEntry(key);
  const Clock::time_point end = Clock::now();
  if (result) {
    const bool expired = result->expiryTime < std::time(nullptr);
    this->write(
        start,
        end,
        'H',
        hashKey(key),
        result->cacheResponse.data.size(),
        expired ? 1 : 0);
  } else {
    this->write(start, end, 'M', hashKey(key), 0, 0);
  }
  return result;
}

bool TracingCacheDatabase::storeEntry(
    const std::string& key,
    std::time_t expiryTime,
    const std::string& url,
    const std::string& requestMethod,
    const HttpHeaders& requestHeaders,
    uint16_t statusCode,
    const HttpHeaders& responseHeaders,
    const std::span<const std::byte>& responseData) {
  const Clock::time_point start = Clock::now();
  const bool ok = this->_pInner->storeEntry(
      key,
      expiryTime,
      url,
      requestMethod,
      requestHeaders,
      statusCode,
      responseHeaders,
      responseData);
  const Clock::time_point end = Clock::now();
  this->write(start, end, 'S', hashKey(key), responseData.size(), ok ? 1 : 0);
  return ok;
}

bool TracingCacheDatabase::prune() {
  const Clock::time_point start = Clock::now();
  const bool ok = this->_pInner->prune();
  this->write(start, Clock::now(), 'P', 0, 0, ok ? 1 : 0);
  return ok;
}

bool TracingCacheDatabase::clearAll() {
  const Clock::time_point start = Clock::now();
  const bool ok = this->_pInner->clearAll();
  this->write(start, Clock::now(), 'C', 0, 0, ok ? 1 : 0);
  return ok;
}

} // namespace CesiumForUnityNative
