#include "MeshValidation.h"

#include <vector>

using namespace CesiumForUnityNative;
int main() {
  if (validIndexCount(0, 1) || validIndexCount(3, 2) ||
      validIndexCount(4, 3) || validIndexCount(5, 3) ||
      validIndexCount(6, 0) || validIndexCount(INT64_MAX, 1) ||
      !validIndexCount(1, 1) || !validIndexCount(2, 2) ||
      !validIndexCount(24000000, 3))
    return 4;

  for (const std::vector<int>& invalid : std::vector<std::vector<int>>{
           {},
           {0, 1},
           {0, 1, 2, 0},
           {0, 1, 2, 0, 1},
           {-1, 0, 1},
           {0, 1, 3}}) {
    if (validIndices(invalid, 3, 3))
      return 1;
  }
  struct LargeMesh {
    int32_t size() const { return 24000000; }
    uint32_t operator[](int32_t i) const { return i % 4000000; }
  };
  if (!validIndices(LargeMesh{}, 4000000, 3) || !fitsMeshBuffer(4000000, 24) ||
      !fitsMeshBuffer(24000000, 4) || !fitsMeshBuffer(24000000, 24) ||
      fitsMeshBuffer(24000000, 92))
    return 2;
  for (size_t stride : {2, 4, 12, 24, 28, 92}) {
    int64_t limit = INT32_MAX / stride;
    if (!fitsMeshBuffer(limit, stride) || fitsMeshBuffer(limit + 1, stride) ||
        fitsMeshBuffer(INT64_MAX, stride) || fitsMeshBuffer(-1, stride))
      return 3;
  }
  const std::vector<uint16_t> neighbor{2, 1, 0};
  return !validIndices(neighbor, 3, 3) || validIndices(neighbor, 3, 2) ||
         !validIndices(neighbor, 3, 1);
}
