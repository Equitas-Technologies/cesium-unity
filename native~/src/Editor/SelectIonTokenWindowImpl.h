#pragma once

#include "CesiumImpl.h"
#include "PendingToken.h"

#include <CesiumAsync/AsyncSystem.h>
#include <CesiumIonClient/Token.h>

#include <DotNet/CesiumForUnity/IonTokenSource.h>
#include <DotNet/System/String.h>

#include <functional>
#include <memory>
#include <optional>
#include <vector>

namespace DotNet::CesiumForUnity {
class SelectIonTokenWindow;
class CesiumIonServer;
} // namespace DotNet::CesiumForUnity

namespace CesiumForUnityNative {

// Track the API and both token fields. A manually entered token may lack an ID.
struct DefaultTokenSnapshot {
  explicit DefaultTokenSnapshot(
      const DotNet::CesiumForUnity::CesiumIonServer& server);
  bool isCurrent(const DotNet::CesiumForUnity::CesiumIonServer& server) const;
  bool matches(const CesiumIonClient::Token& selected) const;

private:
  DotNet::System::String _apiUrl;
  DotNet::System::String _id;
  DotNet::System::String _token;
};

class SelectIonTokenWindowImpl : public CesiumImpl<SelectIonTokenWindowImpl> {

public:
  static CesiumAsync::SharedFuture<std::optional<CesiumIonClient::Token>>
  SelectNewToken(const DotNet::CesiumForUnity::CesiumIonServer& server);

  static CesiumAsync::Future<std::optional<CesiumIonClient::Token>>
  SelectTokenIfNecessary(const DotNet::CesiumForUnity::CesiumIonServer& server);

  static CesiumAsync::Future<std::optional<CesiumIonClient::Token>>
  SelectAndAuthorizeToken(
      const DotNet::CesiumForUnity::CesiumIonServer& server,
      const std::vector<int64_t>& assetIDs,
      std::function<bool()> active = {});

  SelectIonTokenWindowImpl(
      const DotNet::CesiumForUnity::SelectIonTokenWindow& window);
  ~SelectIonTokenWindowImpl();

  void
  RefreshTokens(const DotNet::CesiumForUnity::SelectIonTokenWindow& window);

  void CreateToken(const DotNet::CesiumForUnity::SelectIonTokenWindow& window);

  void
  UseExistingToken(const DotNet::CesiumForUnity::SelectIonTokenWindow& window);

  void SpecifyToken(const DotNet::CesiumForUnity::SelectIonTokenWindow& window);

private:
  std::shared_ptr<PendingToken> _selection;
  std::vector<std::shared_ptr<CesiumIonClient::Token>> _tokens;
};
} // namespace CesiumForUnityNative
