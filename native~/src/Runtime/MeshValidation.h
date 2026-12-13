#pragma once

#include <cstdint>

namespace CesiumForUnityNative {
template <typename Indices>
bool validIndices(const Indices& indices, int64_t positions, int groupSize) {
  // Both Unity's raw byte views and the buffered Web path must fit. The
  // largest vertex has position, normal, color and eight float2 UVs.
  constexpr int maxVertices = INT32_MAX / (12 + 12 + 4 + 8 * 8);
  const auto count = indices.size();
  if (positions <= 0 || positions > maxVertices || count <= 0 ||
      count > maxVertices || count % groupSize != 0)
    return false;

  for (int32_t i = 0; i < count; ++i) {
    if (uint64_t(indices[i]) >= uint64_t(positions))
      return false;
  }
  return true;
}
} // namespace CesiumForUnityNative
