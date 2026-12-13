#pragma once

#include <memory>
#include <string>
#include <unordered_set>

namespace CesiumForUnityNative {
// Each window owns its registry. The last continuation releasing a request
// makes its name available again, including on cancellation or exception.
class QuickAdd {
  using Names = std::unordered_set<std::string>;
  std::shared_ptr<Names> _names = std::make_shared<Names>();

public:
  struct Request {
    std::weak_ptr<Names> owner;
    std::string name;
    ~Request() {
      if (auto names = owner.lock())
        names->erase(name);
    }
  };

  std::shared_ptr<Request> begin(const std::string& name) {
    if (!_names->insert(name).second)
      return {};
    return std::make_shared<Request>(_names, name);
  }
};
} // namespace CesiumForUnityNative
