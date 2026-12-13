#include "QuickAdd.h"

#include <stdexcept>

using namespace CesiumForUnityNative;
int main() {
  std::shared_ptr<QuickAdd::Request> delayed;
  {
    QuickAdd window;
    try {
      auto request = window.begin("terrain");
      if (!request || window.begin("terrain"))
        return 1;
      throw std::runtime_error("transport");
    } catch (const std::runtime_error&) {
    }
    delayed = window.begin("terrain");
    if (!delayed || delayed->owner.expired())
      return 2;
  }
  return !delayed->owner.expired();
}
