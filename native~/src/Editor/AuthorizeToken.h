#pragma once

#include <CesiumAsync/AsyncSystem.h>
#include <CesiumIonClient/Response.h>
#include <CesiumIonClient/Token.h>

#include <algorithm>
#include <stdexcept>

namespace CesiumForUnityNative {
// The ion PATCH replaces all listed settings. Read them immediately before
// writing, and recheck the original session at each asynchronous boundary.
template <typename GetConnection>
CesiumAsync::Future<std::optional<CesiumIonClient::Token>> authorizeToken(
    const CesiumAsync::AsyncSystem& async,
    GetConnection current,
    const std::string& id,
    const std::vector<int64_t>& assets) {
  using namespace CesiumIonClient;
  using Result = std::optional<Token>;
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
      return async.createResolvedFuture(std::move(read.value));

    return connection
        ->modifyToken(
            id,
            token.name,
            token.assetIds,
            token.scopes,
            token.allowedUrls)
        .thenInMainThread([async, current, id](Response<NoValue>&& write) {
          auto* connection = current();
          if (!connection)
            return async.createResolvedFuture(Result{});
          if (!write.value)
            throw std::runtime_error(
                "Failed to update ion token: " + write.errorMessage);
          return connection->token(id).thenInMainThread(
              [current, id](Response<Token>&& updated) -> Result {
                if (!current())
                  return {};
                if (!updated.value || updated.value->id != id)
                  throw std::runtime_error(
                      "Failed to refresh ion token: " + updated.errorMessage);
                return std::move(updated.value);
              });
        });
  });
}
} // namespace CesiumForUnityNative
