#pragma once

#include <CesiumAsync/AsyncSystem.h>
#include <CesiumUtility/Result.h>
#include <CesiumVectorData/GeoJsonDocument.h>

namespace CesiumForUnityNative {
using GeoJsonResult = CesiumUtility::Result<CesiumVectorData::GeoJsonDocument>;

template <typename Callback>
CesiumAsync::Future<void> completeGeoJson(
    CesiumAsync::Future<GeoJsonResult>&& load,
    Callback callback) {
  // Recover before invoking managed code. A throwing callback must never
  // trigger a second invocation with a null document.
  return std::move(load)
      .catchImmediately([](std::exception&& error) {
        return GeoJsonResult(CesiumUtility::ErrorList::error(error.what()));
      })
      .thenInMainThread(std::move(callback));
}
} // namespace CesiumForUnityNative
