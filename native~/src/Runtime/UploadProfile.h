#pragma once

#ifdef CESIUM_PROFILE_UPLOADS
#include <chrono>
#include <cstdio>
namespace CesiumForUnityNative {
struct UploadProfile {
  using Clock = std::chrono::steady_clock;
  const char* label;
  size_t bytes = 0;
  Clock::time_point start = Clock::now();
  ~UploadProfile() {
    double ms =
        std::chrono::duration<double, std::milli>(Clock::now() - start).count();
    std::fprintf(stderr, "CesiumUpload,%s,%zu,%.6f\n", label, bytes, ms);
  }
};
} // namespace CesiumForUnityNative
#endif
