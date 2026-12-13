#pragma once

#include <CesiumAsync/AsyncSystem.h>
#include <CesiumIonClient/Token.h>

namespace CesiumForUnityNative {
class PendingToken {
public:
  using Result = std::optional<CesiumIonClient::Token>;
  explicit PendingToken(const CesiumAsync::AsyncSystem& async)
      : _promise(async.createPromise<Result>()),
        future(_promise.getFuture().share()) {}
  ~PendingToken() { resolve({}); }

  void resolve(Result result) {
    if (!_resolved) {
      _resolved = true;
      _promise.resolve(std::move(result));
    }
  }

private:
  CesiumAsync::Promise<Result> _promise;
  bool _resolved = false;

public:
  CesiumAsync::SharedFuture<Result> future;
  bool submitted = false;
};
} // namespace CesiumForUnityNative
