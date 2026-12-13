#include "AuthorizeToken.h"
#include "PendingToken.h"

#include <CesiumNativeTests/SimpleTaskProcessor.h>

using namespace CesiumAsync;
using namespace CesiumIonClient;
using namespace CesiumNativeTests;
using namespace CesiumForUnityNative;

struct FakeIon {
  AsyncSystem async{std::make_shared<SimpleTaskProcessor>()};
  Token fresh;
  int reads = 0, writes = 0;
  bool reject = false;

  auto token(const std::string&) {
    ++reads;
    return async.createResolvedFuture(
        Response<Token>(Token(fresh), 200, "", ""));
  }

  auto modifyToken(
      const std::string& id,
      const std::string& name,
      const std::optional<std::vector<int64_t>>& ids,
      const std::vector<std::string>& scopes,
      const std::optional<std::vector<std::string>>& urls) {
    ++writes;
    if (id != fresh.id || name != fresh.name || scopes != fresh.scopes ||
        urls != fresh.allowedUrls || ids != std::vector<int64_t>{5, 7, 9})
      throw std::logic_error("Lost fresh settings");
    fresh.assetIds = ids;
    fresh.dateModified = "server";
    return async.createResolvedFuture(
        reject ? Response<NoValue>(403, "forbidden", "denied")
               : Response<NoValue>(NoValue{}, 204, "", ""));
  }
};

int main() {
  FakeIon ion;
  auto selection = std::make_shared<PendingToken>(ion.async);
  auto canceled = selection->future;
  selection.reset();
  if (!canceled.isReady() || canceled.wait())
    return 7;
  PendingToken submitted(ion.async);
  submitted.resolve(Token{});
  submitted.resolve({});
  if (!submitted.future.isReady() || !submitted.future.wait())
    return 8;
  for (int test = 0; test < 4; ++test) {
    FakeIon service;
    service.fresh.id = "token";
    service.fresh.name = "renamed";
    service.fresh.scopes = {"assets:read", "profile:read"};
    service.fresh.allowedUrls = {"https://example.com"};
    if (test != 1)
      service.fresh.assetIds = {5, 7};
    service.reject = test == 2;
    bool current = true;
    auto operation = authorizeToken(
        service.async,
        [&]() { return current ? &service : nullptr; },
        "token",
        {7, 9, 9});
    if (test == 3)
      current = false;
    service.async.dispatchMainThreadTasks();
    if (!operation.isReady())
      return 1;
    try {
      auto result = operation.wait();
      if (test == 2)
        return 2;
      if (test == 0 && (!result || result->dateModified != "server" ||
                        service.reads != 2 || service.writes != 1))
        return 3;
      if (test == 1 && (!result || result->assetIds || service.writes))
        return 4;
      if (test == 3 && (result || service.writes))
        return 5;
    } catch (const std::exception& e) {
      if (test != 2 ||
          std::string(e.what()).find("denied") == std::string::npos)
        return 6;
    }
  }
}
