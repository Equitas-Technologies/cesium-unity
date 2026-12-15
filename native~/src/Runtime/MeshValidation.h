#pragma once

#include <cstddef>
#include <cstdint>

namespace CesiumForUnityNative {
// Unity's raw byte views have signed 32-bit lengths. Validate each
// destination independently, before narrowing counts or allocating.
inline bool fitsMeshBuffer(int64_t count, std::size_t stride) {
  return count > 0 && stride > 0 && uint64_t(count) <= INT32_MAX / stride;
}

inline bool validIndexCount(int64_t count, int groupSize) {
  return count > 0 && count <= INT32_MAX && groupSize > 0 &&
         count % groupSize == 0;
}

template <typename Indices>
bool validIndices(const Indices& indices, int64_t positions, int groupSize) {
  const auto count = indices.size();
  if (positions <= 0 || !validIndexCount(count, groupSize))
    return false;

  for (int32_t i = 0; i < count; ++i) {
    if (uint64_t(indices[i]) >= uint64_t(positions))
      return false;
  }
  return true;
}
} // namespace CesiumForUnityNative
