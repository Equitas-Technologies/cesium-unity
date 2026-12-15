#include "IonTokenTroubleshootingWindowImpl.h"

#include "AuthorizeToken.h"
#include "CesiumIonSessionImpl.h"
#include "SelectIonTokenWindowImpl.h"

#include <DotNet/CesiumForUnity/AssetTroubleshootingDetails.h>
#include <DotNet/CesiumForUnity/Cesium3DTileset.h>
#include <DotNet/CesiumForUnity/CesiumCartographicPolygon.h>
#include <DotNet/CesiumForUnity/CesiumGeoJsonDocumentRasterOverlay.h>
#include <DotNet/CesiumForUnity/CesiumIonAsset.h>
#include <DotNet/CesiumForUnity/CesiumIonRasterOverlay.h>
#include <DotNet/CesiumForUnity/CesiumIonServer.h>
#include <DotNet/CesiumForUnity/CesiumIonServerManager.h>
#include <DotNet/CesiumForUnity/CesiumIonSession.h>
#include <DotNet/CesiumForUnity/IonTokenTroubleshootingWindow.h>
#include <DotNet/CesiumForUnity/TokenTroubleshootingDetails.h>
#include <DotNet/System/Object.h>
#include <DotNet/UnityEngine/Debug.h>

#include <memory>
#include <optional>

using namespace DotNet;

namespace CesiumForUnityNative {

namespace {

CesiumForUnity::CesiumIonServer
getServer(const CesiumForUnity::CesiumIonAsset& asset) {
  if (asset.tileset() != nullptr) {
    return asset.tileset().ionServer();
  } else if (asset.overlay() != nullptr) {
    return asset.overlay().ionServer();
  } else if (asset.geoJsonOverlay() != nullptr) {
    return asset.geoJsonOverlay().ionServer();
  } else if (asset.cartographicPolygon() != nullptr) {
    return asset.cartographicPolygon().ionServer();
  } else {
    return CesiumForUnity::CesiumIonServer(nullptr);
  }
}

CesiumForUnity::CesiumIonSession getSession(
    const DotNet::CesiumForUnity::IonTokenTroubleshootingWindow& window) {
  return CesiumForUnity::CesiumIonServerManager::instance().GetSession(
      getServer(window.ionAsset()));
}

void getTokenTroubleShootingDetails(
    const DotNet::CesiumForUnity::IonTokenTroubleshootingWindow& window,
    const std::string& token,
    CesiumForUnity::TokenTroubleshootingDetails details) {
  CesiumIonSessionImpl ionSession = getSession(window);

  auto pConnection = std::make_shared<CesiumIonClient::Connection>(
      ionSession.getAsyncSystem(),
      ionSession.getAssetAccessor(),
      token,
      ionSession.getAppData(),
      getServer(window.ionAsset()).apiUrl().ToStlString());

  CesiumForUnity::CesiumIonAsset ionAsset = window.ionAsset();

  pConnection->me()
      .thenInMainThread(
          [pConnection, ionAsset, details](
              CesiumIonClient::Response<CesiumIonClient::Profile>&& profile) {
            // If the asset was destroyed before this was reached, don't attempt
            // to write values to the details.
            if (ionAsset.IsNull()) {
              return pConnection->getAsyncSystem().createResolvedFuture(
                  CesiumIonClient::Response<CesiumIonClient::Asset>{});
            }
            details.isValid(profile.value.has_value());
            return pConnection->asset(ionAsset.ionAssetID());
          })
      .thenInMainThread(
          [pConnection,
           ionAsset,
           details,
           window,
           session = getSession(window)](
              CesiumIonClient::Response<CesiumIonClient::Asset>&& asset) {
            if (ionAsset.IsNull()) {
              return pConnection->getAsyncSystem().createResolvedFuture(
                  CesiumIonClient::Response<CesiumIonClient::TokenList>{});
            }

            details.allowsAccessToAsset(asset.value.has_value());

            // Query the tokens using the user's connection (_not_ the token
            // connection created above).
            CesiumIonSessionImpl& ionSession = session.NativeImplementation();
            ionSession.Resume(session);

            const std::optional<CesiumIonClient::Connection>& userConnection =
                ionSession.getConnection();
            if (!userConnection) {
              CesiumIonClient::Response<CesiumIonClient::TokenList> result{};
              return ionSession.getAsyncSystem().createResolvedFuture(
                  std::move(result));
            }

            return userConnection->tokens();
          })
      .thenInMainThread(
          [pConnection, ionAsset, details](
              CesiumIonClient::Response<CesiumIonClient::TokenList>&& tokens) {
            if (ionAsset.IsNull()) {
              return;
            }
            if (tokens.value.has_value()) {
              auto it = std::find_if(
                  tokens.value->items.begin(),
                  tokens.value->items.end(),
                  [&pConnection](const CesiumIonClient::Token& token) {
                    return token.token == pConnection->getAccessToken();
                  });
              details.associatedWithUserAccount(
                  it != tokens.value->items.end());
            }

            details.loaded(true);
          });
}

void getAssetTroubleshootingDetails(
    const DotNet::CesiumForUnity::IonTokenTroubleshootingWindow& window,
    long assetID,
    CesiumForUnity::AssetTroubleshootingDetails details) {
  getSession(window)
      .NativeImplementation()
      .getConnection()
      ->asset(assetID)
      .thenInMainThread(
          [ionAsset = window.ionAsset(),
           details](CesiumIonClient::Response<CesiumIonClient::Asset>&& asset) {
            if (ionAsset.IsNull()) {
              return;
            }
            details.assetExistsInUserAccount(asset.value.has_value());
            details.loaded(true);
          });
}

} // namespace

void IonTokenTroubleshootingWindowImpl::GetTroubleshootingDetails(
    const DotNet::CesiumForUnity::IonTokenTroubleshootingWindow& window) {
  System::String assetToken = window.ionAsset().ionAccessToken();
  if (!System::String::IsNullOrEmpty(assetToken)) {
    getTokenTroubleShootingDetails(
        window,
        assetToken.ToStlString(),
        window.assetTokenDetails());
  }

  CesiumForUnity::CesiumIonServer server = getServer(window.ionAsset());
  System::String defaultToken = server.defaultIonAccessToken();
  getTokenTroubleShootingDetails(
      window,
      defaultToken.ToStlString(),
      window.defaultTokenDetails());

  if (getSession(window).IsConnected()) {
    getAssetTroubleshootingDetails(
        window,
        window.ionAsset().ionAssetID(),
        window.assetDetails());
  }
}

void IonTokenTroubleshootingWindowImpl::AuthorizeToken(
    const DotNet::CesiumForUnity::IonTokenTroubleshootingWindow& window,
    DotNet::System::String token,
    bool isDefaultToken) {
  using Result = TokenAuthorization;
  auto ionAsset = window.ionAsset();
  if (ionAsset.IsNull())
    return;
  const auto assetID = ionAsset.ionAssetID();
  const auto server = getServer(ionAsset);
  if (server == nullptr)
    return;
  CesiumForUnity::CesiumIonSession session =
      CesiumForUnity::CesiumIonServerManager::instance().GetSession(server);
  CesiumIonSessionImpl& sessionImpl = session.NativeImplementation();
  const std::optional<CesiumIonClient::Connection>& maybeConnection =
      sessionImpl.getConnection();
  if (!session.IsConnected() || !maybeConnection) {
    UnityEngine::Debug::LogError(System::String(
        "Cannot grant a token access to an asset because you are not signed in "
        "to Cesium ion."));
    return;
  }

  auto current = [server, session, generation = sessionImpl.generation()]()
      -> const CesiumIonClient::Connection* {
    if (server == nullptr || session == nullptr)
      return nullptr;
    auto& impl = session.NativeImplementation();
    const auto& connection = impl.getConnection();
    return generation == impl.generation() && connection ? &*connection
                                                         : nullptr;
  };
  auto sameTarget = [ionAsset,
                     assetID,
                     server,
                     original = ionAsset.ionAccessToken(),
                     apiUrl = server.apiUrl(),
                     defaultId = server.defaultIonAccessTokenId(),
                     token,
                     isDefaultToken]() {
    return !ionAsset.IsNull() && server != nullptr &&
           getServer(ionAsset) == server && server.apiUrl() == apiUrl &&
           ionAsset.ionAssetID() == assetID &&
           ionAsset.ionAccessToken() == original &&
           (isDefaultToken ? (server.defaultIonAccessToken() == token &&
                              server.defaultIonAccessTokenId() == defaultId)
                           : original == token);
  };
  sessionImpl.findToken(token.ToStlString())
      .thenInMainThread(
          [async = sessionImpl.getAsyncSystem(), current, sameTarget, assetID](
              CesiumIonClient::Response<CesiumIonClient::Token>&& response) {
            if (!current() || !sameTarget())
              return async.createResolvedFuture(Result{});
            if (!response.value || response.value->id.empty())
              throw std::runtime_error(
                  "Token not found in the signed-in Cesium ion account.");
            return authorizeToken(
                async,
                [current, sameTarget]() {
                  return sameTarget() ? current() : nullptr;
                },
                response.value->id,
                {assetID});
          })
      .thenInMainThread([session,
                         current,
                         sameTarget,
                         ionAsset,
                         isDefaultToken](Result&& updated) {
        if (!current())
          return;
        if (!sameTarget()) {
          UnityEngine::Debug::LogWarning(
              System::String("The asset or token changed during authorization. "
                             "Its current token was preserved."));
          return;
        }
        if (!updated.token)
          return;
        if (!updated.changed) {
          UnityEngine::Debug::LogWarning(System::String(
              updated.token->assetIds
                  ? "The ion token already lists this asset. Check its scopes "
                    "and URL restrictions."
                  : "The ion token already allows all assets. Check its scopes "
                    "and URL restrictions."));
          return;
        }
        session.NativeImplementation().invalidateProjectDefaultTokenDetails();
        if (isDefaultToken)
          CesiumForUnity::IonTokenTroubleshootingWindow::UseDefaultToken(
              ionAsset);
        else
          ionAsset.ionAccessToken(ionAsset.ionAccessToken());
      })
      .catchInMainThread([current](std::exception&& e) {
        if (current())
          UnityEngine::Debug::LogError(System::String(
              std::string("Cannot authorize ion assets. Please retry. ") +
              e.what()));
      });
}

void IonTokenTroubleshootingWindowImpl::SelectNewDefaultToken(
    const DotNet::CesiumForUnity::IonTokenTroubleshootingWindow& window) {
  CesiumForUnity::CesiumIonSession session = getSession(window);
  const std::optional<CesiumIonClient::Connection>& maybeConnection =
      session.NativeImplementation().getConnection();
  if (!session.IsConnected() || !maybeConnection) {
    UnityEngine::Debug::LogError(
        System::String("Cannot create a new project default token "
                       "because you are not signed in to Cesium ion."));
    return;
  }

  SelectIonTokenWindowImpl::SelectNewToken(getServer(window.ionAsset()))
      .thenInMainThread(
          [ionAsset = window.ionAsset()](
              const std::optional<CesiumIonClient::Token>& newToken) {
            if (!newToken) {
              return;
            }

            CesiumForUnity::IonTokenTroubleshootingWindow::UseDefaultToken(
                ionAsset);
          });
}

} // namespace CesiumForUnityNative
