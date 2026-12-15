#include "CesiumEditorWindowImpl.h"

#include "CesiumIonSessionImpl.h"
#include "SelectIonTokenWindowImpl.h"

#include <CesiumAsync/AsyncSystem.h>
#include <CesiumAsync/SharedFuture.h>
#include <CesiumIonClient/Connection.h>
#include <CesiumIonClient/Response.h>
#include <CesiumIonClient/Token.h>

#include <DotNet/CesiumForUnity/CesiumEditorUtility.h>
#include <DotNet/CesiumForUnity/CesiumEditorWindow.h>
#include <DotNet/CesiumForUnity/CesiumIonRasterOverlay.h>
#include <DotNet/CesiumForUnity/CesiumIonServer.h>
#include <DotNet/CesiumForUnity/CesiumIonServerManager.h>
#include <DotNet/CesiumForUnity/CesiumIonSession.h>
#include <DotNet/CesiumForUnity/CesiumRasterOverlay.h>
#include <DotNet/CesiumForUnity/IonMissingAssetWindow.h>
#include <DotNet/System/Object.h>
#include <DotNet/UnityEditor/Selection.h>
#include <DotNet/UnityEngine/Debug.h>
#include <DotNet/UnityEngine/GameObject.h>
#include <DotNet/UnityEngine/Object.h>

#include <optional>

using namespace DotNet;

namespace {

CesiumForUnity::CesiumIonServer getServer() {
  return CesiumForUnity::CesiumIonServerManager::instance().current();
}

CesiumForUnity::CesiumIonSession getSession() {
  return CesiumForUnity::CesiumIonServerManager::instance().currentSession();
}

CesiumForUnityNative::CesiumIonSessionImpl& getNativeSession() {
  return getSession().NativeImplementation();
}

} // namespace

namespace CesiumForUnityNative {

CesiumEditorWindowImpl::CesiumEditorWindowImpl(
    const DotNet::CesiumForUnity::CesiumEditorWindow& window) {}

CesiumEditorWindowImpl::~CesiumEditorWindowImpl() {}

void CesiumEditorWindowImpl::AddAssetFromIon(
    const DotNet::CesiumForUnity::CesiumEditorWindow& window,
    DotNet::System::String name,
    DotNet::System::String tilesetName,
    int64_t tilesetID,
    DotNet::System::String overlayName,
    int64_t overlayID) {
  const std::optional<CesiumIonClient::Connection>& connection =
      getNativeSession().getConnection();
  if (!connection) {
    UnityEngine::Debug::LogError(
        System::String("Cannot add an ion asset without an active connection"));
    return;
  }

  auto request = this->_quickAdd.begin(name.ToStlString());
  if (!request)
    return;

  const auto session = getSession();
  const auto generation = session.NativeImplementation().generation();
  auto active = [window, request, session, generation]() {
    return !request->owner.expired() && window != nullptr &&
           session.NativeImplementation().generation() == generation &&
           &getNativeSession() == &session.NativeImplementation();
  };

  std::vector<int64_t> assetIDs{tilesetID};
  if (overlayID > 0) {
    assetIDs.push_back(overlayID);
  }

  // Asset lookups can outlive authorization. Do not create objects that
  // would use a different default by the time those lookups complete.
  auto authorized = std::make_shared<std::optional<DefaultTokenSnapshot>>();
  SelectIonTokenWindowImpl::SelectAndAuthorizeToken(
      getServer(),
      assetIDs,
      active)
      .thenInMainThread(
          [connection, tilesetID, active, authorized](
              const std::optional<CesiumIonClient::Token>& token) {
            if (!token || !active())
              throw std::runtime_error("Token selection canceled");
            authorized->emplace(getServer());
            return connection->asset(tilesetID);
          })
      .thenInMainThread([connection, tilesetID, overlayID, active, authorized](
                            CesiumIonClient::Response<CesiumIonClient::Asset>&&
                                response) {
        if (!active() || !authorized->value().isCurrent(getServer()))
          throw std::runtime_error("Window closed, session or token changed");
        if (!response.value && response.httpStatusCode != 404)
          throw std::runtime_error(response.errorMessage);
        if (!response.value.has_value()) {
          return connection->getAsyncSystem().createResolvedFuture<int64_t>(
              std::move(int64_t(tilesetID)));
        }

        if (overlayID >= 0) {
          return connection->asset(overlayID).thenInMainThread(
              [overlayID](CesiumIonClient::Response<CesiumIonClient::Asset>&&
                              overlayResponse) {
                if (!overlayResponse.value &&
                    overlayResponse.httpStatusCode != 404)
                  throw std::runtime_error(overlayResponse.errorMessage);
                return overlayResponse.value.has_value() ? int64_t(-1)
                                                         : int64_t(overlayID);
              });
        } else {
          return connection->getAsyncSystem().createResolvedFuture<int64_t>(-1);
        }
      })
      .thenInMainThread([active,
                         authorized,
                         tilesetName,
                         overlayName,
                         tilesetID,
                         overlayID](int64_t missingAsset) {
        if (!active())
          return;
        if (!authorized->value().isCurrent(getServer()))
          throw std::runtime_error("Project token changed");
        if (missingAsset != -1) {
          System::String assetName =
              missingAsset == tilesetID ? tilesetName : overlayName;
          CesiumForUnity::IonMissingAssetWindow::ShowWindow(
              assetName,
              missingAsset);
        } else {
          CesiumForUnity::Cesium3DTileset tileset =
              CesiumForUnity::CesiumEditorUtility::FindFirstTilesetWithAssetID(
                  tilesetID);

          if (tileset == nullptr) {
            tileset = CesiumForUnity::CesiumEditorUtility::CreateTileset(
                tilesetName,
                tilesetID);
          }
          tileset.ionAssetID(tilesetID);

          getNativeSession().getAssets(getSession());

          if (overlayID > 0) {
            // TODO: Need to fix this when we support multiple overlays
            CesiumForUnity::CesiumEditorUtility::AddBaseOverlayToTileset(
                tileset,
                overlayID);
          }

          tileset.RecreateTileset();

          UnityEditor::Selection::activeGameObject(tileset.gameObject());
        }
      })
      .catchInMainThread([active](std::exception&& e) {
        if (active())
          UnityEngine::Debug::LogWarning(System::String(
              std::string("Quick Add did not complete. Please retry. ") +
              e.what()));
      });
}

} // namespace CesiumForUnityNative
