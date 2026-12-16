#include "TieredCacheDatabase.h"

#include <CesiumUtility/Assert.h>

#include <spdlog/spdlog.h>

#include <algorithm>
#include <cerrno>
#include <chrono>
#include <cstring>
#include <filesystem>
#include <functional>
#include <numeric>
#include <system_error>

#ifdef CESIUM_UNITY_LMDB
#include <lmdb.h>
#endif

#if defined(_WIN32)
#include <process.h>
#define CESIUM_GETPID _getpid
#else
#include <unistd.h>
#define CESIUM_GETPID getpid
#endif

using namespace CesiumAsync;

namespace CesiumForUnityNative {

namespace {

// Bookkeeping charged to the memory budget for each entry, on top of the key
// and the serialized response: map and set nodes, the shared_ptr control
// block and the vector header.
constexpr uint64_t memoryOverheadBytes = 160;

constexpr uint32_t blobVersion = 1;
constexpr const char* filePrefix = "cesium-request-cache-";
constexpr const char* fileSuffix = ".mdb";

class Writer {
public:
  explicit Writer(size_t reserve) { _bytes.reserve(reserve); }

  void u16(uint16_t value) { raw(&value, sizeof(value)); }
  void u32(uint32_t value) { raw(&value, sizeof(value)); }
  void i64(int64_t value) { raw(&value, sizeof(value)); }

  void string(const std::string& value) {
    u32(static_cast<uint32_t>(value.size()));
    raw(value.data(), value.size());
  }

  void headers(const HttpHeaders& headers) {
    u32(static_cast<uint32_t>(headers.size()));
    for (const auto& [name, value] : headers) {
      string(name);
      string(value);
    }
  }

  void bytes(const std::span<const std::byte>& data) {
    u32(static_cast<uint32_t>(data.size()));
    raw(data.data(), data.size());
  }

  size_t size() const noexcept { return _bytes.size(); }

  std::vector<std::byte> release() { return std::move(_bytes); }

private:
  void raw(const void* pData, size_t size) {
    const auto* pBegin = static_cast<const std::byte*>(pData);
    _bytes.insert(_bytes.end(), pBegin, pBegin + size);
  }

  std::vector<std::byte> _bytes;
};

// The number of bytes Writer::string and Writer::headers write.
size_t encodedSize(const std::string& value) noexcept {
  return sizeof(uint32_t) + value.size();
}

size_t encodedSize(const HttpHeaders& headers) noexcept {
  return std::transform_reduce(
      headers.begin(),
      headers.end(),
      sizeof(uint32_t),
      std::plus<>{},
      [](const auto& header) {
        return encodedSize(header.first) + encodedSize(header.second);
      });
}

class Reader {
public:
  explicit Reader(const std::vector<std::byte>& bytes)
      : _p(bytes.data()), _end(bytes.data() + bytes.size()) {}

  bool ok() const noexcept { return _ok; }
  bool atEnd() const noexcept { return _p == _end; }

  template <typename T> T scalar() {
    T value{};
    if (!need(sizeof(T)))
      return value;
    std::memcpy(&value, _p, sizeof(T));
    _p += sizeof(T);
    return value;
  }

  std::string string() {
    const uint32_t size = scalar<uint32_t>();
    if (!need(size))
      return {};
    std::string value(reinterpret_cast<const char*>(_p), size);
    _p += size;
    return value;
  }

  HttpHeaders headers() {
    HttpHeaders headers;
    const uint32_t count = scalar<uint32_t>();
    for (uint32_t i = 0; i < count && _ok; ++i) {
      std::string name = string();
      std::string value = string();
      headers.emplace(std::move(name), std::move(value));
    }
    return headers;
  }

  std::vector<std::byte> bytes() {
    const uint32_t size = scalar<uint32_t>();
    if (!need(size))
      return {};
    std::vector<std::byte> value(_p, _p + size);
    _p += size;
    return value;
  }

private:
  bool need(size_t size) {
    if (_ok && static_cast<size_t>(_end - _p) >= size)
      return true;
    _ok = false;
    return false;
  }

  const std::byte* _p;
  const std::byte* _end;
  bool _ok = true;
};

std::optional<CacheItem> deserialize(const std::vector<std::byte>& blob) {
  Reader reader(blob);
  if (reader.scalar<uint32_t>() != blobVersion)
    return std::nullopt;
  const auto expiryTime = static_cast<std::time_t>(reader.scalar<int64_t>());
  const uint16_t statusCode = reader.scalar<uint16_t>();
  std::string method = reader.string();
  std::string url = reader.string();
  HttpHeaders requestHeaders = reader.headers();
  HttpHeaders responseHeaders = reader.headers();
  std::vector<std::byte> data = reader.bytes();
  if (!reader.ok() || !reader.atEnd())
    return std::nullopt;
  return CacheItem(
      expiryTime,
      CacheRequest(std::move(requestHeaders), std::move(method), std::move(url)),
      CacheResponse(statusCode, std::move(responseHeaders), std::move(data)));
}

uint64_t entryBytes(const std::string& key, const std::vector<std::byte>& blob) {
  return key.size() + blob.size() + memoryOverheadBytes;
}

// Earlier processes on platforms that cannot unlink an open file leave their
// cache behind. Delete those files, and the SQLite cache that older versions
// of the plugin kept here indefinitely. A file another process still has open
// cannot be deleted on those platforms, so this leaves running players alone.
void removeStaleFiles(
    const std::shared_ptr<spdlog::logger>& pLogger,
    const std::filesystem::path& directory,
    const std::filesystem::path& keep) {
  std::error_code ec;
  for (const char* legacy :
       {"cesium-request-cache.sqlite",
        "cesium-request-cache.sqlite-wal",
        "cesium-request-cache.sqlite-shm",
        "cesium-request-cache.sqlite-journal"}) {
    std::filesystem::remove(directory / legacy, ec);
  }

  std::filesystem::directory_iterator it(directory, ec);
  if (ec)
    return;
  for (const auto& entry : it) {
    const std::string name = entry.path().filename().string();
    if (name.rfind(filePrefix, 0) != 0 || entry.path() == keep)
      continue;
    if (name.size() < std::strlen(fileSuffix) ||
        name.compare(
            name.size() - std::strlen(fileSuffix),
            std::string::npos,
            fileSuffix) != 0)
      continue;
    std::error_code removeError;
    if (std::filesystem::remove(entry.path(), removeError))
      pLogger->info("Removed stale request cache {}", name);
  }
}

} // namespace

#ifdef CESIUM_UNITY_LMDB
struct TieredCacheDatabase::Disk {
  MDB_env* pEnv = nullptr;
  MDB_dbi dbi = 0;
  std::filesystem::path path;
  bool unlinked = false;

  ~Disk() {
    if (pEnv)
      mdb_env_close(pEnv);
    if (!unlinked && !path.empty()) {
      std::error_code ec;
      std::filesystem::remove(path, ec);
    }
  }
};
#else
struct TieredCacheDatabase::Disk {};
#endif

TieredCacheDatabase::TieredCacheDatabase(
    const std::shared_ptr<spdlog::logger>& pLogger,
    const Options& options)
    : _pLogger(pLogger ? pLogger : spdlog::default_logger()),
      _options(options) {
  _options.spillBatch = std::max<size_t>(_options.spillBatch, 1);

  _diskBudget = _options.diskBytes;
  const std::filesystem::path directory(std::u8string(
      reinterpret_cast<const char8_t*>(_options.directory.data()),
      _options.directory.size()));
  std::filesystem::path path;
  if (!_options.directory.empty()) {
    path = directory / (std::string(filePrefix) +
                        std::to_string(CESIUM_GETPID()) + "-" +
                        std::to_string(reinterpret_cast<uintptr_t>(this)) +
                        fileSuffix);
    removeStaleFiles(_pLogger, directory, path);
  }

#ifdef CESIUM_UNITY_LMDB
  if (_options.diskBytes > 0 && !path.empty()) {
    auto pDisk = std::make_unique<Disk>();
    // Values larger than a page go to overflow pages rounded up to whole
    // pages, and pages freed by eviction are reused only once no transaction
    // can see them. Leave headroom for both above the byte budget.
    const uint64_t mapSize =
        _options.diskBytes + _options.diskBytes / 4 + (64ull << 20);
    int rc = mdb_env_create(&pDisk->pEnv);
    if (rc == MDB_SUCCESS)
      rc = mdb_env_set_mapsize(pDisk->pEnv, static_cast<size_t>(mapSize));
    if (rc == MDB_SUCCESS) {
      // All access is serialized by _diskMutex, so LMDB needs no lock file.
      // Nothing outlives the process, so nothing needs to reach the disk.
      // LMDB takes UTF-8 paths on every platform.
      const std::u8string utf8Path = path.u8string();
      rc = mdb_env_open(
          pDisk->pEnv,
          reinterpret_cast<const char*>(utf8Path.c_str()),
          MDB_NOSUBDIR | MDB_NOLOCK | MDB_NOSYNC | MDB_NOMETASYNC |
              MDB_NORDAHEAD | MDB_NOTLS,
          0600);
    }
    if (rc == MDB_SUCCESS) {
      pDisk->path = path;
#ifndef _WIN32
      // The mapping and descriptor keep the file alive. Unlinking it now
      // means the operating system reclaims it however the process ends.
      std::error_code ec;
      pDisk->unlinked = std::filesystem::remove(path, ec);
#endif
      MDB_txn* pTxn = nullptr;
      rc = mdb_txn_begin(pDisk->pEnv, nullptr, 0, &pTxn);
      if (rc == MDB_SUCCESS) {
        rc = mdb_dbi_open(pTxn, nullptr, 0, &pDisk->dbi);
        rc = rc == MDB_SUCCESS ? mdb_txn_commit(pTxn)
                               : (mdb_txn_abort(pTxn), rc);
      }
    }
    if (rc == MDB_SUCCESS) {
      _pDisk = std::move(pDisk);
    } else {
      if (pDisk->path.empty()) {
        std::error_code ec;
        std::filesystem::remove(path, ec);
      }
      _pLogger->warn(
          "Could not open the disk request cache, so only the memory cache "
          "will be used: {}",
          mdb_strerror(rc));
    }
  }
#endif

  if (_pDisk)
    _writer = std::thread([this]() { writerLoop(); });

  _pLogger->info(
      "Request cache: {} MB in memory, {} MB on disk",
      _options.memoryBytes >> 20,
      _pDisk ? _options.diskBytes >> 20 : 0);
}

// This must not log: it can run during static destruction, after the logger
// can no longer reach Unity.
TieredCacheDatabase::~TieredCacheDatabase() noexcept {
  {
    std::lock_guard lock(_memoryMutex);
    _stopping = true;
  }
  _spillQueued.notify_all();
  if (_writer.joinable())
    _writer.join();
}

void TieredCacheDatabase::logStatistics() const {
  const Statistics stats = statistics();
  const uint64_t lookups =
      stats.memoryHits + stats.spillHits + stats.diskHits + stats.misses;
  if (lookups > 0) {
    _pLogger->info(
        "Request cache: {} lookups, {:.1f}% from memory, {:.1f}% from disk, "
        "{:.1f}% missed; {} MB written to disk",
        lookups,
        100.0 * double(stats.memoryHits + stats.spillHits) / double(lookups),
        100.0 * double(stats.diskHits) / double(lookups),
        100.0 * double(stats.misses) / double(lookups),
        stats.diskWriteBytes >> 20);
  }
}

std::optional<CacheItem>
TieredCacheDatabase::getEntry(const std::string& key) const {
  Blob blob;
  uint64_t epoch = 0;
  {
    std::lock_guard lock(_memoryMutex);
    auto it = _memory.find(key);
    if (it != _memory.end()) {
      touchLocked(key, it->second);
      blob = it->second.blob;
      ++_stats.memoryHits;
    } else if (auto pending = _pending.find(key); pending != _pending.end()) {
      // Evicted, but not yet written: take it back instead of writing it.
      PendingWrite write = pending->second;
      erasePendingLocked(key);
      blob = write.blob;
      if (!insertLocked(key, write.blob, write.dirty))
        spillLocked(key, std::move(write.blob), write.dirty);
      ++_stats.spillHits;
    }
    epoch = _epoch;
  }

  if (!blob && _pDisk) {
    blob = readDisk(key);
    std::lock_guard lock(_memoryMutex);
    if (blob) {
      ++_stats.diskHits;
      // LMDB still holds this copy, so evicting it again costs no write.
      if (epoch == _epoch && !_memory.count(key) && !_pending.count(key))
        insertLocked(key, blob, false);
    } else {
      ++_stats.misses;
    }
  } else if (!blob) {
    std::lock_guard lock(_memoryMutex);
    ++_stats.misses;
  }

  if (!blob)
    return std::nullopt;

  std::optional<CacheItem> item = deserialize(*blob);
  if (!item) {
    _pLogger->warn("Discarding a corrupt request cache entry");
    std::lock_guard lock(_memoryMutex);
    eraseLocked(key);
    erasePendingLocked(key);
  }
  return item;
}

bool TieredCacheDatabase::storeEntry(
    const std::string& key,
    std::time_t expiryTime,
    const std::string& url,
    const std::string& requestMethod,
    const HttpHeaders& requestHeaders,
    uint16_t statusCode,
    const HttpHeaders& responseHeaders,
    const std::span<const std::byte>& responseData) {
  if (responseData.size() > UINT32_MAX)
    return false;

  // Reserve exactly what is written below, so that a response with many or
  // long headers does not reallocate a buffer the size of its body.
  const size_t encodedBlobSize =
      sizeof(uint32_t) + sizeof(int64_t) + sizeof(uint16_t) +
      encodedSize(requestMethod) + encodedSize(url) +
      encodedSize(requestHeaders) + encodedSize(responseHeaders) +
      sizeof(uint32_t) + responseData.size();
  Writer writer(encodedBlobSize);
  writer.u32(blobVersion);
  writer.i64(static_cast<int64_t>(expiryTime));
  writer.u16(statusCode);
  writer.string(requestMethod);
  writer.string(url);
  writer.headers(requestHeaders);
  writer.headers(responseHeaders);
  writer.bytes(responseData);
  CESIUM_ASSERT(writer.size() == encodedBlobSize);
  Blob blob = std::make_shared<const std::vector<std::byte>>(writer.release());

  std::lock_guard lock(_memoryMutex);
  ++_stats.stores;
  eraseLocked(key);
  erasePendingLocked(key);
  // A response GDSF declines goes straight to the disk tier.
  if (!insertLocked(key, blob, true))
    spillLocked(key, std::move(blob), true);
  return true;
}

bool TieredCacheDatabase::prune() { return true; }

bool TieredCacheDatabase::clearAll() {
  std::lock_guard memoryLock(_memoryMutex);
  std::lock_guard diskLock(_diskMutex);
  ++_epoch;
  _memory.clear();
  _byPriority.clear();
  _memoryBytesUsed = 0;
  _inflation = 0.0;
  _pending.clear();
  _pendingOrder.clear();
  _pendingBytes = 0;
  _spillWritten.notify_all();

  bool ok = true;
#ifdef CESIUM_UNITY_LMDB
  if (_pDisk) {
    MDB_txn* pTxn = nullptr;
    int rc = mdb_txn_begin(_pDisk->pEnv, nullptr, 0, &pTxn);
    if (rc == MDB_SUCCESS) {
      rc = mdb_drop(pTxn, _pDisk->dbi, 0);
      rc = rc == MDB_SUCCESS ? mdb_txn_commit(pTxn) : (mdb_txn_abort(pTxn), rc);
    }
    if (rc != MDB_SUCCESS) {
      _pLogger->warn("Could not clear the disk request cache: {}", mdb_strerror(rc));
      ok = false;
    }
  }
#endif
  _diskIndex.clear();
  _diskFifo.clear();
  _diskBytesUsed = 0;
  return ok;
}

bool TieredCacheDatabase::hasDiskTier() const noexcept {
  return _pDisk != nullptr;
}

TieredCacheDatabase::Statistics TieredCacheDatabase::statistics() const {
  Statistics stats;
  {
    std::lock_guard lock(_memoryMutex);
    stats = _stats;
    stats.memoryBytesUsed = _memoryBytesUsed;
    stats.memoryEntries = _memory.size();
    stats.pendingBytes = _pendingBytes;
    stats.pendingEntries = _pending.size();
  }
  std::lock_guard lock(_diskMutex);
  stats.diskWrites = _diskWrites;
  stats.diskWriteBytes = _diskWriteBytes;
  stats.diskEvictions = _diskEvictions;
  stats.diskErrors = _diskErrors;
  stats.diskBytesUsed = _diskBytesUsed;
  stats.diskEntries = _diskIndex.size();
  return stats;
}

void TieredCacheDatabase::flush() const {
  std::unique_lock lock(_memoryMutex);
  _spillWritten.wait(lock, [this]() {
    return _stopping || !_pDisk || (_pending.empty() && _writesInFlight == 0);
  });
}

bool TieredCacheDatabase::canAdmitLocked(uint64_t bytes) const {
  if (bytes > _options.memoryBytes)
    return false;
  if (_memoryBytesUsed + bytes <= _options.memoryBytes)
    return true;

  // Admit only if every entry it displaces ranks below it, as libCacheSim's
  // GDSF does. Otherwise a large response would push out many small ones
  // that are each more likely to be read again.
  const double priority = _inflation + 1.0e6 / double(bytes);
  uint64_t toFree = _memoryBytesUsed + bytes - _options.memoryBytes;
  for (auto it = _byPriority.begin(); toFree > 0 && it != _byPriority.end();
       ++it) {
    if (std::get<0>(*it) > priority)
      return false;
    const uint64_t victim = _memory.find(std::get<2>(*it))->second.bytes;
    toFree -= std::min(toFree, victim);
  }
  return true;
}

bool TieredCacheDatabase::insertLocked(
    const std::string& key,
    Blob blob,
    bool dirty) const {
  const uint64_t bytes = entryBytes(key, *blob);
  if (!canAdmitLocked(bytes))
    return false;

  while (_memoryBytesUsed + bytes > _options.memoryBytes &&
         !_byPriority.empty()) {
    auto lowest = _byPriority.begin();
    const std::string victimKey = std::get<2>(*lowest);
    _inflation = std::get<0>(*lowest);
    auto victim = _memory.find(victimKey);
    MemoryEntry entry = std::move(victim->second);
    _byPriority.erase(lowest);
    _memory.erase(victim);
    _memoryBytesUsed -= entry.bytes;
    ++_stats.memoryEvictions;
    spillLocked(victimKey, std::move(entry.blob), entry.dirty);
  }

  const double priority = _inflation + 1.0e6 / double(bytes);
  const uint64_t tick = ++_tick;
  _memory.emplace(
      key,
      MemoryEntry{std::move(blob), bytes, 1, priority, tick, dirty});
  _byPriority.emplace(priority, tick, key);
  _memoryBytesUsed += bytes;
  return true;
}

void TieredCacheDatabase::touchLocked(
    const std::string& key,
    MemoryEntry& entry) const {
  _byPriority.erase({entry.priority, entry.tick, key});
  ++entry.frequency;
  entry.priority =
      _inflation + double(entry.frequency) * 1.0e6 / double(entry.bytes);
  entry.tick = ++_tick;
  _byPriority.emplace(entry.priority, entry.tick, key);
}

void TieredCacheDatabase::eraseLocked(const std::string& key) const {
  auto it = _memory.find(key);
  if (it == _memory.end())
    return;
  _byPriority.erase({it->second.priority, it->second.tick, key});
  _memoryBytesUsed -= it->second.bytes;
  _memory.erase(it);
}

void TieredCacheDatabase::spillLocked(
    const std::string& key,
    Blob blob,
    bool dirty) const {
  if (!_pDisk)
    return;

  const uint64_t bytes = blob->size();
  if (bytes > _options.diskBytes / 2)
    return;
  auto [it, inserted] = _pending.try_emplace(key, PendingWrite{blob, dirty});
  if (!inserted) {
    _pendingBytes -= it->second.blob->size();
    it->second = PendingWrite{std::move(blob), dirty};
  } else {
    _pendingOrder.push_back(key);
  }
  _pendingBytes += bytes;

  // The writer has fallen behind: drop the oldest responses rather than hold
  // an unbounded backlog in memory.
  while (_pendingBytes > _options.maxPendingBytes && !_pendingOrder.empty()) {
    const std::string oldest = std::move(_pendingOrder.front());
    _pendingOrder.pop_front();
    auto pending = _pending.find(oldest);
    if (oldest == key) {
      _pendingOrder.push_back(oldest);
      break;
    }
    if (pending == _pending.end())
      continue;
    _pendingBytes -= pending->second.blob->size();
    _pending.erase(pending);
    ++_stats.spillDrops;
  }

  if (_pendingOrder.size() >= _options.spillBatch)
    _spillQueued.notify_one();
}

void TieredCacheDatabase::erasePendingLocked(const std::string& key) const {
  // The key stays in _pendingOrder; the writer skips keys it cannot find.
  auto it = _pending.find(key);
  if (it == _pending.end())
    return;
  _pendingBytes -= it->second.blob->size();
  _pending.erase(it);
}

void TieredCacheDatabase::writerLoop() {
  std::vector<std::pair<std::string, PendingWrite>> batch;
  std::unique_lock lock(_memoryMutex);
  while (true) {
    // Write as soon as a batch is ready, and otherwise every 100 ms, so
    // responses do not sit in memory when requests are few.
    _spillQueued.wait_for(lock, std::chrono::milliseconds(100), [this]() {
      return _stopping || _pendingOrder.size() >= _options.spillBatch;
    });
    if (_stopping)
      break;

    // This is a thread entry point, so an exception escaping it would call
    // std::terminate. Gathering a batch allocates, so on failure give up on
    // this round and retry on the next wake-up.
    try {
      spillPendingLocked(lock, batch);
    } catch (...) {
      if (!lock.owns_lock())
        lock.lock();
    }
    _spillWritten.notify_all();
  }
  _spillWritten.notify_all();
}

void TieredCacheDatabase::spillPendingLocked(
    std::unique_lock<std::mutex>& lock,
    std::vector<std::pair<std::string, PendingWrite>>& batch) {
  while (!_pendingOrder.empty()) {
    batch.clear();
    while (batch.size() < _options.spillBatch && !_pendingOrder.empty()) {
      auto it = _pending.find(_pendingOrder.front());
      if (it != _pending.end()) {
        // The response stays visible in _pending until LMDB holds it. Copy
        // before popping, so that if the copy throws the key is still queued.
        batch.emplace_back(_pendingOrder.front(), it->second);
      }
      _pendingOrder.pop_front();
    }
    if (batch.empty())
      break;

    const uint64_t epoch = _epoch;
    ++_writesInFlight;
    lock.unlock();
    try {
      writeDisk(batch, epoch);
    } catch (...) {
      // writeDisk aborts its own transaction. Either way this batch is
      // finished, so flush() must not keep waiting for it.
    }
    lock.lock();
    --_writesInFlight;

    for (const auto& [key, write] : batch) {
      auto it = _pending.find(key);
      // Leave it if it was replaced while the batch was being written.
      if (it != _pending.end() && it->second.blob == write.blob) {
        _pendingBytes -= write.blob->size();
        _pending.erase(it);
      }
    }
    if (_stopping)
      break;
  }
}

#ifdef CESIUM_UNITY_LMDB

TieredCacheDatabase::Blob
TieredCacheDatabase::readDisk(const std::string& key) const {
  std::lock_guard lock(_diskMutex);
  if (!_diskIndex.count(key))
    return nullptr;

  MDB_txn* pTxn = nullptr;
  if (mdb_txn_begin(_pDisk->pEnv, nullptr, MDB_RDONLY, &pTxn) != MDB_SUCCESS)
    return nullptr;
  MDB_val mdbKey{key.size(), const_cast<char*>(key.data())};
  MDB_val mdbValue{};
  Blob blob;
  if (mdb_get(pTxn, _pDisk->dbi, &mdbKey, &mdbValue) == MDB_SUCCESS) {
    const auto* pData = static_cast<const std::byte*>(mdbValue.mv_data);
    blob = std::make_shared<const std::vector<std::byte>>(
        pData,
        pData + mdbValue.mv_size);
  }
  mdb_txn_abort(pTxn);
  return blob;
}

void TieredCacheDatabase::evictDiskLocked(
    void* pTxnOpaque,
    uint64_t bytesNeeded) const {
  auto* pTxn = static_cast<MDB_txn*>(pTxnOpaque);
  while (_diskBytesUsed + bytesNeeded > _diskBudget && !_diskFifo.empty()) {
    auto oldest = _diskFifo.begin();
    const std::string& key = oldest->second;
    MDB_val mdbKey{key.size(), const_cast<char*>(key.data())};
    mdb_del(pTxn, _pDisk->dbi, &mdbKey, nullptr);
    auto entry = _diskIndex.find(key);
    _diskBytesUsed -= entry->second.bytes;
    _diskIndex.erase(entry);
    _diskFifo.erase(oldest);
    ++_diskEvictions;
  }
}

void TieredCacheDatabase::resetDiskLocked(const char* reason, int rc) const {
  // A failed transaction leaves the index out of step with LMDB. This is a
  // cache, so empty it rather than reconcile the two.
  ++_diskErrors;
  _pLogger->warn(
      "Disk request cache {} failed, so it was emptied: {}",
      reason,
      mdb_strerror(rc));
  MDB_txn* pTxn = nullptr;
  if (mdb_txn_begin(_pDisk->pEnv, nullptr, 0, &pTxn) == MDB_SUCCESS) {
    if (mdb_drop(pTxn, _pDisk->dbi, 0) == MDB_SUCCESS)
      mdb_txn_commit(pTxn);
    else
      mdb_txn_abort(pTxn);
  }
  _diskIndex.clear();
  _diskFifo.clear();
  _diskBytesUsed = 0;
}

void TieredCacheDatabase::writeDisk(
    const std::vector<std::pair<std::string, PendingWrite>>& batch,
    uint64_t epoch) const {
  std::lock_guard lock(_diskMutex);
  if (epoch != _epoch)
    return; // cleared while this batch was being gathered

  MDB_txn* pTxn = nullptr;
  int rc = mdb_txn_begin(_pDisk->pEnv, nullptr, 0, &pTxn);
  if (rc != MDB_SUCCESS) {
    ++_diskErrors;
    _pLogger->warn("Disk request cache write failed: {}", mdb_strerror(rc));
    return;
  }

  uint64_t written = 0;
  uint64_t writtenBytes = 0;
  try {
    for (const auto& [key, write] : batch) {
      auto existing = _diskIndex.find(key);
      if (existing != _diskIndex.end()) {
        if (!write.dirty)
          continue; // LMDB already holds this response
        _diskBytesUsed -= existing->second.bytes;
        _diskFifo.erase(existing->second.sequence);
        _diskIndex.erase(existing);
      }
      const uint64_t bytes = key.size() + write.blob->size();
      evictDiskLocked(pTxn, bytes);
      MDB_val mdbKey{key.size(), const_cast<char*>(key.data())};
      MDB_val mdbValue{
          write.blob->size(),
          const_cast<std::byte*>(write.blob->data())};
      rc = mdb_put(pTxn, _pDisk->dbi, &mdbKey, &mdbValue, 0);
      if (rc != MDB_SUCCESS)
        break;
      const uint64_t sequence = _nextSequence++;
      _diskIndex[key] = DiskEntry{sequence, bytes};
      _diskFifo.emplace(sequence, key);
      _diskBytesUsed += bytes;
      ++written;
      writtenBytes += write.blob->size();
    }
  } catch (...) {
    // An allocation failure part-way through leaves the index out of step
    // with the transaction. Abort the transaction, so LMDB's writer lock is
    // released, and empty the cache as for any other failed write.
    mdb_txn_abort(pTxn);
    resetDiskLocked("write", ENOMEM);
    return;
  }

  if (rc == MDB_SUCCESS) {
    rc = mdb_txn_commit(pTxn);
  } else {
    mdb_txn_abort(pTxn);
  }
  if (rc == MDB_SUCCESS) {
    _diskWrites += written;
    _diskWriteBytes += writtenBytes;
    return;
  }

  if (rc == MDB_MAP_FULL) {
    // Page overhead filled the map before the byte budget did. Keep future
    // writes further below the map size.
    const uint64_t lowered = std::max<uint64_t>(
        _diskBytesUsed - _diskBytesUsed / 8,
        _options.diskBytes / 4);
    _diskBudget = std::min(_diskBudget, lowered);
  }
  resetDiskLocked("write", rc);
}

#else

TieredCacheDatabase::Blob TieredCacheDatabase::readDisk(const std::string&) const {
  return nullptr;
}

void TieredCacheDatabase::evictDiskLocked(void*, uint64_t) const {}

void TieredCacheDatabase::resetDiskLocked(const char*, int) const {}

void TieredCacheDatabase::writeDisk(
    const std::vector<std::pair<std::string, PendingWrite>>&,
    uint64_t) const {}

#endif

} // namespace CesiumForUnityNative
