#pragma once

#include <CesiumAsync/ICacheDatabase.h>

#include <spdlog/fwd.h>

#include <condition_variable>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <map>
#include <memory>
#include <mutex>
#include <set>
#include <string>
#include <thread>
#include <tuple>
#include <unordered_map>
#include <vector>

namespace CesiumForUnityNative {

/**
 * @brief A request cache that lasts only as long as the process: a memory
 * tier evicted by GDSF that spills to a temporary LMDB file evicted first in,
 * first out.
 *
 * The memory tier ranks each response by how often it is read divided by its
 * size, so many small, reused tiles stay in RAM ahead of a few large ones.
 * Responses it evicts wait in a spill buffer while a background thread writes
 * them to LMDB in batches. A hit in LMDB or in the spill buffer copies the
 * response back into memory.
 *
 * The LMDB file is opened with no locking and no syncing. On POSIX systems it
 * is unlinked as soon as it is open, so the operating system removes it when
 * the process ends, even after a crash. Elsewhere it is deleted when the cache
 * is destroyed, and files that earlier processes left are deleted at startup.
 *
 * Set `diskBytes` to zero, or build without LMDB, to use the memory tier
 * alone. Every method is thread-safe.
 */
class TieredCacheDatabase : public CesiumAsync::ICacheDatabase {
public:
  struct Options {
    /** Memory tier budget in bytes, including bookkeeping for each entry. */
    uint64_t memoryBytes = 128ull << 20;
    /** LMDB tier budget in bytes. Zero disables the disk tier. */
    uint64_t diskBytes = 1ull << 30;
    /** Directory for the temporary LMDB file. */
    std::string directory;
    /** Most entries written to LMDB in one transaction. */
    size_t spillBatch = 64;
    /**
     * Most bytes waiting to be written to LMDB. When the writer falls this far
     * behind, the oldest waiting responses are dropped instead.
     */
    uint64_t maxPendingBytes = 64ull << 20;
  };

  /** Counters since construction. */
  struct Statistics {
    uint64_t memoryHits = 0;
    uint64_t spillHits = 0;
    uint64_t diskHits = 0;
    uint64_t misses = 0;
    uint64_t stores = 0;
    uint64_t memoryEvictions = 0;
    uint64_t spillDrops = 0;
    uint64_t diskWrites = 0;
    uint64_t diskWriteBytes = 0;
    uint64_t diskEvictions = 0;
    uint64_t diskErrors = 0;
    uint64_t memoryBytesUsed = 0;
    uint64_t pendingBytes = 0;
    uint64_t diskBytesUsed = 0;
    size_t memoryEntries = 0;
    size_t pendingEntries = 0;
    size_t diskEntries = 0;
  };

  TieredCacheDatabase(
      const std::shared_ptr<spdlog::logger>& pLogger,
      const Options& options);
  ~TieredCacheDatabase() noexcept override;

  TieredCacheDatabase(const TieredCacheDatabase&) = delete;
  TieredCacheDatabase& operator=(const TieredCacheDatabase&) = delete;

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

  /** Both tiers evict as they fill, so there is nothing to prune. */
  bool prune() override;

  bool clearAll() override;

  /** Whether the LMDB tier is open. */
  bool hasDiskTier() const noexcept;

  Statistics statistics() const;

  /** Logs how lookups were served, if there were any. */
  void logStatistics() const;

  /** Blocks until every response waiting in the spill buffer is written. */
  void flush() const;

private:
  using Blob = std::shared_ptr<const std::vector<std::byte>>;

  struct MemoryEntry {
    Blob blob;
    uint64_t bytes;
    uint64_t frequency;
    double priority;
    uint64_t tick;
    // Whether LMDB may lack this response, so eviction must write it.
    bool dirty;
  };

  struct PendingWrite {
    Blob blob;
    bool dirty;
  };

  struct DiskEntry {
    uint64_t sequence;
    uint64_t bytes;
  };

  struct Disk;

  // Memory tier and spill buffer. The caller holds _memoryMutex.
  // Returns false when GDSF declines to admit the response.
  bool insertLocked(const std::string& key, Blob blob, bool dirty) const;
  bool canAdmitLocked(uint64_t bytes) const;
  void touchLocked(const std::string& key, MemoryEntry& entry) const;
  void eraseLocked(const std::string& key) const;
  void spillLocked(const std::string& key, Blob blob, bool dirty) const;
  void erasePendingLocked(const std::string& key) const;

  // Disk tier. These take _diskMutex.
  Blob readDisk(const std::string& key) const;
  void writeDisk(
      const std::vector<std::pair<std::string, PendingWrite>>& batch,
      uint64_t epoch) const;
  void evictDiskLocked(void* pTxn, uint64_t bytesNeeded) const;
  void resetDiskLocked(const char* reason, int rc) const;

  void writerLoop();
  // Writes every queued response to the disk tier. Called by the writer
  // thread with _memoryMutex held through `lock`, which it releases while
  // writing to disk.
  void spillPendingLocked(
      std::unique_lock<std::mutex>& lock,
      std::vector<std::pair<std::string, PendingWrite>>& batch);

  std::shared_ptr<spdlog::logger> _pLogger;
  Options _options;

  mutable std::mutex _memoryMutex;
  mutable std::condition_variable _spillQueued;
  mutable std::condition_variable _spillWritten;
  mutable std::unordered_map<std::string, MemoryEntry> _memory;
  // Lowest priority first; ties go to the entry touched longest ago.
  mutable std::set<std::tuple<double, uint64_t, std::string>> _byPriority;
  mutable uint64_t _tick = 0;
  mutable std::unordered_map<std::string, PendingWrite> _pending;
  mutable std::deque<std::string> _pendingOrder;
  mutable uint64_t _pendingBytes = 0;
  mutable size_t _writesInFlight = 0;
  mutable double _inflation = 0.0;
  mutable uint64_t _memoryBytesUsed = 0;
  mutable Statistics _stats;
  bool _stopping = false;

  // Changed with both mutexes held, so either one guards a read.
  mutable uint64_t _epoch = 0;

  mutable std::mutex _diskMutex;
  std::unique_ptr<Disk> _pDisk;
  mutable std::unordered_map<std::string, DiskEntry> _diskIndex;
  mutable std::map<uint64_t, std::string> _diskFifo;
  mutable uint64_t _nextSequence = 1;
  mutable uint64_t _diskBytesUsed = 0;
  // Starts at Options::diskBytes, lowered if LMDB's map fills first.
  mutable uint64_t _diskBudget = 0;
  mutable uint64_t _diskWrites = 0;
  mutable uint64_t _diskWriteBytes = 0;
  mutable uint64_t _diskEvictions = 0;
  mutable uint64_t _diskErrors = 0;

  std::thread _writer;
};

} // namespace CesiumForUnityNative
