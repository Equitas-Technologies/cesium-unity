#pragma once

#include <CesiumAsync/AsyncSystem.h>
#include <CesiumIonClient/Response.h>
#include <CesiumIonClient/Token.h>
#include <CesiumUtility/Uri.h>

#include <algorithm>
#include <cstdint>
#include <map>
#include <memory>
#include <stdexcept>
#include <utility>

namespace CesiumForUnityNative {
struct TokenAuthorization {
  std::optional<CesiumIonClient::Token> token;
  // Only true after a successful PATCH and verified refresh. Existing access
  // is sufficient for Quick Add but does not explain a troubleshooting failure.
  bool changed = false;
};

// The ion PATCH replaces all listed settings. Read them immediately before
// writing, and recheck the original session at each asynchronous boundary.
template <typename GetConnection>
CesiumAsync::Future<TokenAuthorization> updateTokenAccess(
    const CesiumAsync::AsyncSystem& async,
    GetConnection current,
    const std::string& id,
    const std::vector<int64_t>& assets) {
  using namespace CesiumIonClient;
  using Result = TokenAuthorization;
  auto* connection = current();
  if (!connection)
    return async.createResolvedFuture(Result{});

  return connection->token(id).thenInMainThread([async, current, id, assets](
                                                    Response<Token>&& read) {
    auto* connection = current();
    if (!connection)
      return async.createResolvedFuture(Result{});
    if (!read.value || read.value->id != id)
      throw std::runtime_error(
          "Failed to read ion token: " + read.errorMessage);

    Token& token = *read.value;
    bool changed = false;
    if (token.assetIds) {
      auto& ids = *token.assetIds;
      for (int64_t asset : assets) {
        if (std::find(ids.begin(), ids.end(), asset) == ids.end()) {
          ids.push_back(asset);
          changed = true;
        }
      }
    }
    if (!changed)
      return async.createResolvedFuture(Result{std::move(read.value), false});

    return connection
        ->modifyToken(
            id,
            token.name,
            token.assetIds,
            token.scopes,
            token.allowedUrls)
        .thenInMainThread([async, current, id, assets](
                              Response<NoValue>&& write) {
          auto* connection = current();
          if (!connection)
            return async.createResolvedFuture(Result{});
          if (!write.value)
            throw std::runtime_error(
                "Failed to update ion token: " + write.errorMessage);
          return connection->token(id).thenInMainThread(
              [current, id, assets](Response<Token>&& updated) -> Result {
                if (!current())
                  return {};
                if (!updated.value || updated.value->id != id)
                  throw std::runtime_error(
                      "Failed to refresh ion token: " + updated.errorMessage);
                const auto& ids = updated.value->assetIds;
                for (int64_t asset : assets) {
                  if (ids &&
                      std::find(ids->begin(), ids->end(), asset) == ids->end())
                    throw std::runtime_error("Refreshed ion token is missing "
                                             "requested asset access.");
                }
                return Result{std::move(updated.value), true};
              });
        });
  });
}

// Mirror Connection::token and Connection::modifyToken. A trailing slash
// determines whether the last API path segment is retained or replaced.
inline std::string
authorizationEndpoint(const std::string& apiUrl, const std::string& id) {
  using CesiumUtility::Uri;
  return Uri::resolve(Uri::resolve(apiUrl, "v2/tokens/"), id);
}

// Editor main thread only. Share tails across call sites, including callers
// with different lambda types. A failed or canceled edit must unblock the next.
using AuthorizationTail = std::shared_ptr<CesiumAsync::Future<void>>;
inline std::map<std::string, AuthorizationTail> authorizationTails;

inline uint64_t authorizationGeneration = 0;

// Native statics outlive the managed domain. Invalidate callbacks as well
// as dropping tails, since old requests may still complete during teardown.
inline void resetTokenAuthorizations() {
  ++authorizationGeneration;
  authorizationTails.clear();
}

template <typename GetConnection>
CesiumAsync::Future<TokenAuthorization> authorizeToken(
    const CesiumAsync::AsyncSystem& async,
    GetConnection current,
    const std::string& id,
    const std::vector<int64_t>& assets) {
  using Result = TokenAuthorization;
  auto* connection = current();
  if (!connection)
    return async.createResolvedFuture(Result{});

  const auto key = authorizationEndpoint(connection->getApiUrl(), id);
  auto done = async.createPromise<void>();
  auto tail = std::make_shared<CesiumAsync::Future<void>>(done.getFuture());
  auto previous = std::exchange(authorizationTails[key], tail);
  auto finish = [key, done, tail]() {
    auto it = authorizationTails.find(key);
    if (it != authorizationTails.end() && it->second == tail)
      authorizationTails.erase(it);
    done.resolve();
  };
  auto active = [current, generation = authorizationGeneration]() {
    return generation == authorizationGeneration ? current() : nullptr;
  };
  auto ready = previous ? std::move(*previous) : async.createResolvedFuture();
  return std::move(ready)
      .thenImmediately([async, active, id, assets]() {
        return updateTokenAccess(async, active, id, assets);
      })
      .thenInMainThread([finish](Result&& result) {
        finish();
        return std::move(result);
      })
      .catchInMainThread([finish](std::exception&& e) -> Result {
        finish();
        throw std::runtime_error(e.what());
      });
}
} // namespace CesiumForUnityNative
