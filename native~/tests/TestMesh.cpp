#include "MeshValidation.h"

#include <vector>

using namespace CesiumForUnityNative;
int main() {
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
  const std::vector<uint16_t> neighbor{2, 1, 0};
  return !validIndices(neighbor, 3, 3) || validIndices(neighbor, 3, 2) ||
         !validIndices(neighbor, 3, 1);
}
