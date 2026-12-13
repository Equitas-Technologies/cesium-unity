#pragma once

#include <CesiumAsync/AsyncSystem.h>
#include <CesiumUtility/ScopeGuard.h>

namespace CesiumForUnityNative {
// The array of ScriptableObjects must outlive the worker's stack frame.
// Only the writable MeshData can be released directly on the worker.
template <typename Result, typename Destroy>
auto guardWorkerData(
    const CesiumAsync::AsyncSystem& async,
    Result& result,
    Destroy destroy) {
  return CesiumUtility::ScopeGuard([&async, &result, destroy]() {
    async.runInMainThread(
        [assets = std::move(result.splatDataArray), destroy]() {
          destroy(assets);
        });
    result.meshDataArray.Dispose();
  });
}
} // namespace CesiumForUnityNative
