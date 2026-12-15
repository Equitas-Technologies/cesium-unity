#include "AuthorizeToken.h"
#include "PendingToken.h"

#include <CesiumNativeTests/SimpleTaskProcessor.h>

using namespace CesiumAsync;
using namespace CesiumIonClient;
using namespace CesiumNativeTests;
using namespace CesiumForUnityNative;

struct FakeIon {
  AsyncSystem async{std::make_shared<SimpleTaskProcessor>()};
  Token local;
  Token& fresh = local;
  int reads = 0, writes = 0;
  bool reject = false;
  bool ignoreWrite = false;
  std::optional<Promise<Response<NoValue>>> pendingWrite;
  std::string api = "https://example.com";
  const std::string& getApiUrl() const { return api; }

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
        urls != fresh.allowedUrls)
      throw std::logic_error("Lost fresh settings");
    if (!reject && !ignoreWrite)
      fresh.assetIds = ids;
    fresh.dateModified = "server";
    if (pendingWrite)
      return pendingWrite->getFuture();
    bool denied = std::exchange(reject, false);
    return async.createResolvedFuture(
        denied ? Response<NoValue>(403, "forbidden", "denied")
               : Response<NoValue>(NoValue{}, 204, "", ""));
  }
};

int main() {
  if (authorizationEndpoint("HTTP://EXAMPLE.COM:80/Api/leaf?q=1#frag", "a") !=
          "http://example.com/Api/v2/tokens/a" ||
      authorizationEndpoint("https://example.com/Api/", "a") ==
          authorizationEndpoint("https://example.com/api/", "a") ||
      authorizationEndpoint("https://example.com/", "a") ==
          authorizationEndpoint("https://example.com/", "b") ||
      authorizationEndpoint("https://[::1]:443/", "a") !=
          authorizationEndpoint("https://[::1]", "a"))
    return 22;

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
  for (int test = 0; test < 6; ++test) {
    FakeIon service;
    service.fresh.id = "token";
    service.fresh.name = "renamed";
    service.fresh.scopes = {"assets:read", "profile:read"};
    service.fresh.allowedUrls = {"https://example.com"};
    if (test != 1)
      service.fresh.assetIds = {5, 7};
    if (test == 5)
      service.fresh.assetIds = {5, 7, 9};
    service.reject = test == 2;
    service.ignoreWrite = test == 4;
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
      auto authorization = operation.wait();
      const auto& result = authorization.token;
      if (authorization.changed != (test == 0))
        return 18;
      if (test == 5 && (!result || !result->assetIds || service.writes))
        return 19;
      if (test == 2 || test == 4)
        return 2;
      if (test == 0 && (!result || result->dateModified != "server" ||
                        result->assetIds != std::vector<int64_t>{5, 7, 9} ||
                        service.reads != 2 || service.writes != 1))
        return 3;
      if (test == 1 && (!result || result->assetIds || service.writes))
        return 4;
      if (test == 3 && (result || service.writes))
        return 5;
    } catch (const std::exception& e) {
      if (test == 4 &&
          std::string(e.what()).find("missing") != std::string::npos)
        continue;
      if (test != 2 ||
          std::string(e.what()).find("denied") == std::string::npos)
        return 6;
    }
  }

  // The fake snapshots on GET and completes on dispatch. Both requests
  // would otherwise read the same original list before either writes.
  for (bool failFirst : {false, true}) {
    FakeIon service;
    service.api = "https://example.com/";
    service.fresh.id = "same";
    service.fresh.assetIds = {1};
    service.reject = failFirst;
    auto first =
        authorizeToken(service.async, [&] { return &service; }, "same", {2});
    // Two server assets can address the same token. A final segment
    // without a trailing slash is replaced during relative resolution.
    FakeIon alias{.async = service.async, .fresh = service.fresh};
    alias.api =
        failFirst ? "HTTPS://EXAMPLE.COM:443/" : "https://example.com/api";
    auto second =
        authorizeToken(alias.async, [&] { return &alias; }, "same", {3});
    FakeIon other;
    other.api =
        failFirst ? "https://example.com:8443" : "https://example.com/api/";
    other.fresh.id = "same";
    auto independent =
        authorizeToken(other.async, [&] { return &other; }, "same", {4});
    if (service.reads != 1 || alias.reads != 0 || other.reads != 1)
      return 9;
    other.async.dispatchMainThreadTasks();
    if (!independent.isReady() || !independent.wait().token)
      return 10;
    service.async.dispatchMainThreadTasks();
    if (!first.isReady() || !second.isReady() || !authorizationTails.empty())
      return 11;
    try {
      if (!first.wait().changed || failFirst)
        return 12;
    } catch (const std::exception&) {
      if (!failFirst)
        return 13;
    }
    auto result = second.wait().token;
    if (!result ||
        result->assetIds != (failFirst ? std::vector<int64_t>{1, 3}
                                       : std::vector<int64_t>{1, 2, 3}))
      return 14;
  }

  // Domain reload may abandon an in-flight PATCH and its queued waiter
  // without ever dispatching the old async system again.
  {
    FakeIon old;
    old.fresh.id = "reload";
    old.fresh.assetIds = {1};
    old.pendingWrite.emplace(old.async.createPromise<Response<NoValue>>());
    auto active =
        authorizeToken(old.async, [&] { return &old; }, "reload", {2});
    old.async.dispatchMainThreadTasks();
    auto queued =
        authorizeToken(old.async, [&] { return &old; }, "reload", {3});
    if (active.isReady() || queued.isReady() || old.writes != 1)
      return 23;

    resetTokenAuthorizations();
    FakeIon next;
    next.fresh.id = "reload";
    next.fresh.assetIds = {1};
    auto resumed =
        authorizeToken(next.async, [&] { return &next; }, "reload", {4});
    if (next.reads != 1)
      return 24;

    // Even a late completion must leave the new queue intact and must
    // not start another edit through a connection from the old domain.
    old.pendingWrite->resolve(Response<NoValue>(NoValue{}, 204, "", ""));
    old.async.dispatchMainThreadTasks();
    if (!active.isReady() || active.wait().token || !queued.isReady() ||
        queued.wait().token || old.reads != 1 || old.writes != 1)
      return 25;
    auto followup =
        authorizeToken(next.async, [&] { return &next; }, "reload", {5});
    if (next.reads != 1)
      return 26;
    next.async.dispatchMainThreadTasks();
    if (!resumed.isReady() || !resumed.wait().changed || !followup.isReady() ||
        !followup.wait().changed || !authorizationTails.empty() ||
        next.fresh.assetIds != std::vector<int64_t>{1, 4, 5})
      return 27;
  }

  // Keep the PATCH pending across dispatches. A canceled waiter must not
  // read the token, and must release the next waiter on the same key.
  FakeIon delayed;
  delayed.fresh.id = "token";
  delayed.fresh.assetIds = {1};
  delayed.pendingWrite.emplace(
      delayed.async.createPromise<Response<NoValue>>());
  auto first =
      authorizeToken(delayed.async, [&] { return &delayed; }, "token", {2});
  delayed.async.dispatchMainThreadTasks();
  delayed.api += "/";
  bool connected = true;
  auto canceledEdit = authorizeToken(
      delayed.async,
      [&] { return connected ? &delayed : nullptr; },
      "token",
      {3});
  // Another caller has already added this asset by the time the queued
  // troubleshooting request reads it. Never treat that as our own edit.
  auto duplicate =
      authorizeToken(delayed.async, [&] { return &delayed; }, "token", {2});
  auto last =
      authorizeToken(delayed.async, [&] { return &delayed; }, "token", {4});
  connected = false;
  delayed.async.dispatchMainThreadTasks();
  if (delayed.reads != 1 || delayed.writes != 1 || first.isReady() ||
      canceledEdit.isReady() || duplicate.isReady() || last.isReady())
    return 15;
  auto pending = *delayed.pendingWrite;
  delayed.pendingWrite.reset();
  pending.resolve(Response<NoValue>(NoValue{}, 204, "", ""));
  delayed.async.dispatchMainThreadTasks();
  if (!first.isReady() || !first.wait().changed || !canceledEdit.isReady() ||
      canceledEdit.wait().token || !last.isReady() ||
      !authorizationTails.empty())
    return 16;
  if (!duplicate.isReady())
    return 20;
  auto existing = duplicate.wait();
  if (!existing.token || existing.changed)
    return 21;
  auto finalToken = last.wait().token;
  if (!finalToken || finalToken->assetIds != std::vector<int64_t>{1, 2, 4} ||
      delayed.reads != 5 || delayed.writes != 2)
    return 17;
}
