#pragma once

#include <CesiumAsync/ICacheDatabase.h>

#include <chrono>
#include <cstdint>
#include <fstream>
#include <memory>
#include <mutex>
#include <string>

namespace CesiumForUnityNative {

/**
 * @brief An ICacheDatabase decorator that records every cache operation to a
 * CSV trace, for offline replay through a cache simulator (see
 * Tools~/cache-sim).
 *
 * The trace never contains URLs. Each request URL is reduced to a 64-bit
 * FNV-1a hash after its `key` query parameter is removed, so neither the URL
 * nor the API key can be recovered from the trace.
 *
 * Columns: `t_us,op,id,size,dur_us,flag`
 *  - `t_us`: microseconds since the trace started.
 *  - `op`: `H` lookup hit, `M` lookup miss, `S` store, `P` prune,
 *    `C` clear.
 *  - `id`: hashed cache key (0 for `P` and `C`).
 *  - `size`: response body bytes (hit and store; 0 otherwise).
 *  - `dur_us`: time spent in the wrapped database call.
 *  - `flag`: for `H`, 1 if the entry had expired (it will be revalidated);
 *    for `S` and `P`, 1 if the call succeeded.
 */
class TracingCacheDatabase final : public CesiumAsync::ICacheDatabase {
public:
  TracingCacheDatabase(
      std::shared_ptr<CesiumAsync::ICacheDatabase> pInner,
      const std::string& tracePath);
  ~TracingCacheDatabase() noexcept override;

  std::optional<CesiumAsync::CacheItem>
  getEntry(const std::string& key) const override;

  bool storeEntry(
      const std::string& key,
      std::time_t expiryTime,
      const std::string& url,
      const std::string& requestMethod,
      const CesiumAsync::HttpHeaders& requestHeaders,
      uint16_t statusCode,
      const CesiumAsync::HttpHeaders& responseHeaders,
      const std::span<const std::byte>& responseData) override;

  bool prune() override;

  bool clearAll() override;

  /**
   * @brief Hashes a cache key the way the trace does: FNV-1a over the URL
   * with its `key` query parameter removed.
   */
  static uint64_t hashKey(const std::string& key);

  /**
   * @brief Returns the trace path requested by the `CESIUM_CACHE_TRACE`
   * environment variable, or an empty string if tracing is off.
   *
   * An absolute path to an existing directory gets a new timestamped file in
   * that directory each time this is called; any other absolute path is used
   * as given. Any other non-empty value writes a timestamped file into
   * `defaultDirectory`.
   */
  static std::string
  tracePathFromEnvironment(const std::string& defaultDirectory);

private:
  using Clock = std::chrono::steady_clock;

  void write(
      Clock::time_point start,
      Clock::time_point end,
      char op,
      uint64_t id,
      uint64_t size,
      int flag) const;

  std::shared_ptr<CesiumAsync::ICacheDatabase> _pInner;
  Clock::time_point _origin;
  mutable std::mutex _mutex;
  mutable std::ofstream _out;
  mutable int _unflushedRows = 0;
};

} // namespace CesiumForUnityNative
