#pragma once

#include <filesystem>
#include <system_error>

namespace CesiumForUnityNative {

/**
 * @brief Deletes the SQLite request cache that earlier versions of Cesium for
 * Unity kept indefinitely in `directory`, which is
 * `Application.temporaryCachePath`.
 */
inline void
removeLegacyRequestCache(const std::filesystem::path& directory) noexcept {
  for (const char* name :
       {"cesium-request-cache.sqlite",
        "cesium-request-cache.sqlite-wal",
        "cesium-request-cache.sqlite-shm",
        "cesium-request-cache.sqlite-journal"}) {
    std::error_code ec;
    std::filesystem::remove(directory / name, ec);
  }
}

} // namespace CesiumForUnityNative
