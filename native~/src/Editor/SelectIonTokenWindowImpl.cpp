#include "SelectIonTokenWindowImpl.h"

#include "AuthorizeToken.h"
#include "CesiumIonSessionImpl.h"
#include "UnityExternals.h"

#include <CesiumIonClient/Response.h>

#include <DotNet/CesiumForUnity/Cesium3DTileset.h>
#include <DotNet/CesiumForUnity/CesiumDataSource.h>
#include <DotNet/CesiumForUnity/CesiumIonRasterOverlay.h>
#include <DotNet/CesiumForUnity/CesiumIonServer.h>
#include <DotNet/CesiumForUnity/CesiumIonServerManager.h>
#include <DotNet/CesiumForUnity/CesiumIonSession.h>
#include <DotNet/CesiumForUnity/SelectIonTokenWindow.h>
#include <DotNet/System/Array1.h>
#include <DotNet/System/Collections/Generic/List1.h>
#include <DotNet/System/Object.h>
#include <DotNet/UnityEditor/EditorUtility.h>
#include <DotNet/UnityEngine/Debug.h>
#include <DotNet/UnityEngine/GameObject.h>
#include <DotNet/UnityEngine/Object.h>

#include <algorithm>

using namespace DotNet;

namespace CesiumForUnityNative {

namespace {

CesiumForUnity::CesiumIonServer
getServer(const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  return window.server();
}

CesiumForUnity::CesiumIonSession
getSession(const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  return CesiumForUnity::CesiumIonServerManager::instance().GetSession(
      getServer(window));
}

SelectIonTokenWindowImpl& currentWindow() {
  return CesiumForUnity::SelectIonTokenWindow::currentWindow()
      .NativeImplementation();
}

} // namespace

/*static*/ CesiumAsync::SharedFuture<std::optional<CesiumIonClient::Token>>
SelectIonTokenWindowImpl::SelectNewToken(
    const DotNet::CesiumForUnity::CesiumIonServer& server) {
  CesiumForUnity::CesiumIonSession session =
      CesiumForUnity::CesiumIonServerManager::instance().GetSession(server);
  // If the current server doesn't require tokens, don't bother opening the
  // window to create one.
  if (!session.NativeImplementation().IsAuthenticationRequired(session)) {
    return session.NativeImplementation()
        .getAsyncSystem()
        .createResolvedFuture<std::optional<CesiumIonClient::Token>>(
            std::make_optional(CesiumIonClient::Token()))
        .share();
  }

  CesiumForUnity::SelectIonTokenWindow::ShowWindow(server);
  SelectIonTokenWindowImpl& window = currentWindow();

  return *window._future;
}

/*static*/ CesiumAsync::Future<std::optional<CesiumIonClient::Token>>
SelectIonTokenWindowImpl::SelectTokenIfNecessary(
    const DotNet::CesiumForUnity::CesiumIonServer& server) {
  CesiumForUnity::CesiumIonSession session =
      CesiumForUnity::CesiumIonServerManager::instance().GetSession(server);

  return session.NativeImplementation()
      .getProjectDefaultTokenDetails(session)
      .thenInMainThread([server, session](const CesiumIonClient::Token& token) {
        if (token.token.empty() &&
            session.NativeImplementation().IsAuthenticationRequired(session)) {
          return SelectNewToken(server).thenImmediately(
              [](const std::optional<CesiumIonClient::Token>& maybeToken) {
                return maybeToken;
              });
        } else {
          return getAsyncSystem().createResolvedFuture(
              std::make_optional(token));
        }
      });
}

/*static*/ CesiumAsync::Future<std::optional<CesiumIonClient::Token>>
SelectIonTokenWindowImpl::SelectAndAuthorizeToken(
    const DotNet::CesiumForUnity::CesiumIonServer& server,
    const std::vector<int64_t>& assetIDs) {
  CesiumForUnity::CesiumIonSession session =
      CesiumForUnity::CesiumIonServerManager::instance().GetSession(server);
  // If the current server doesn't require tokens, don't try to create or
  // authorize one.
  if (!session.NativeImplementation().IsAuthenticationRequired(session)) {
    return session.NativeImplementation()
        .getAsyncSystem()
        .createResolvedFuture<std::optional<CesiumIonClient::Token>>(
            std::make_optional(CesiumIonClient::Token()));
  }

  using Result = std::optional<CesiumIonClient::Token>;
  const auto generation = session.NativeImplementation().generation();
  auto current = [session, generation]() -> const CesiumIonClient::Connection* {
    if (session == nullptr)
      return nullptr;
    auto& impl = session.NativeImplementation();
    const auto& connection = impl.getConnection();
    return generation == impl.generation() && connection ? &*connection : nullptr;
  };
  return SelectTokenIfNecessary(server)
      .thenInMainThread([current, session, assetIDs](const Result& selected) {
        if (!selected || selected->id.empty())
          return getAsyncSystem().createResolvedFuture(Result(selected));
        if (current())
          session.NativeImplementation().invalidateProjectDefaultTokenDetails();
        return authorizeToken(getAsyncSystem(), current, selected->id, assetIDs);
      })
      .catchInMainThread([current, session](std::exception&& error) -> Result {
        if (current()) {
          session.NativeImplementation().invalidateProjectDefaultTokenDetails();
          UnityEngine::Debug::LogError(System::String(
              std::string("Cannot authorize ion assets. Please retry. ") +
              error.what()));
        }
        return {};
      });
}

SelectIonTokenWindowImpl::SelectIonTokenWindowImpl(
    const DotNet::CesiumForUnity::SelectIonTokenWindow& window)
    : _promise(getAsyncSystem()
                   .createPromise<std::optional<CesiumIonClient::Token>>()),
      _future(this->_promise->getFuture().share()) {}

SelectIonTokenWindowImpl::~SelectIonTokenWindowImpl() {
  if (_promise) {
    this->_promise->resolve(std::nullopt);
  }
}

void SelectIonTokenWindowImpl::RefreshTokens(
    const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  CesiumForUnity::CesiumIonSession session = getSession(window);
  const std::vector<CesiumIonClient::Token>& tokens =
      session.NativeImplementation().getTokens(session);
  this->_tokens.resize(tokens.size());

  System::Collections::Generic::List1<System::String> tokenNames =
      window.GetExistingTokenList();

  CesiumForUnity::CesiumIonServer server = getServer(window);

  const std::string createName =
      CesiumForUnity::SelectIonTokenWindow::GetDefaultNewTokenName()
          .ToStlString();
  const std::string defaultTokenId =
      server.defaultIonAccessTokenId().ToStlString();
  const std::string specifiedToken = window.specifiedToken().ToStlString();

  std::optional<size_t> selectedTokenById;
  std::optional<size_t> selectedTokenByValue;
  std::optional<size_t> selectedTokenByCreateName;

  for (size_t i = 0; i < tokens.size(); ++i) {
    if (this->_tokens[i]) {
      *this->_tokens[i] = tokens[i];
    } else {
      this->_tokens[i] = std::make_shared<CesiumIonClient::Token>(tokens[i]);
    }

    if (this->_tokens[i]->id == defaultTokenId) {
      selectedTokenById = i;
    }

    if (this->_tokens[i]->token == specifiedToken) {
      selectedTokenByValue = i;
    }

    if (this->_tokens[i]->name == createName) {
      selectedTokenByCreateName = i;
    }

    tokenNames.Add(System::String(this->_tokens[i]->name));
  }

  // If there is already a token selected, the panel should reflect that
  // accurately. But if there is no token selected, the panel should reflect a
  // _recommendation_: either create a new one or select the existing one with
  // the name we would create.
  if (!specifiedToken.empty()) {
    if (selectedTokenByValue) {
      window.selectedExistingTokenIndex(*selectedTokenByValue);
      window.tokenSource(CesiumForUnity::IonTokenSource::UseExisting);
    } else if (selectedTokenById) {
      window.selectedExistingTokenIndex(*selectedTokenById);
      window.tokenSource(CesiumForUnity::IonTokenSource::UseExisting);
    } else {
      // The specified token does not exist in the user's account.
      window.tokenSource(CesiumForUnity::IonTokenSource::Specify);

      // If the user's account does have a token that matches the default name
      // we would use if we created one for this project, then select that token
      // in the "Use Existing" dropdown, for convenience.
      if (selectedTokenByCreateName) {
        window.selectedExistingTokenIndex(*selectedTokenByCreateName);
      }
    }
  } else {
    if (selectedTokenByCreateName) {
      // A token already exists that has the name we recommend for a new token.
      // So recommend selecting that existing one.
      window.selectedExistingTokenIndex(*selectedTokenByCreateName);
      window.tokenSource(CesiumForUnity::IonTokenSource::UseExisting);
    } else {
      window.tokenSource(CesiumForUnity::IonTokenSource::Create);
    }
  }

  window.RefreshExistingTokenList();
}

namespace {
void updateDefaultToken(
    const CesiumForUnity::CesiumIonServer& server,
    CesiumIonClient::Response<CesiumIonClient::Token> response) {
  if (response.value) {
    CesiumForUnity::CesiumIonSession session =
        CesiumForUnity::CesiumIonServerManager::instance().GetSession(server);
    session.NativeImplementation().invalidateProjectDefaultTokenDetails();

    server.defaultIonAccessToken(System::String(response.value->token));
    server.defaultIonAccessTokenId(System::String(response.value->id));
    UnityEditor::EditorUtility::SetDirty(server);

    // Refresh all tilesets and overlays that are using the project
    // default token.
    System::Array1 tilesets = UnityEngine::Object::FindObjectsOfType<
        CesiumForUnity::Cesium3DTileset>();
    for (int32_t i = 0; i < tilesets.Length(); i++) {
      CesiumForUnity::Cesium3DTileset tileset = tilesets[i];
      if (tileset.tilesetSource() ==
              CesiumForUnity::CesiumDataSource::FromCesiumIon &&
          System::String::IsNullOrEmpty(tileset.ionAccessToken())) {
        tileset.RecreateTileset();
      } else {
        CesiumForUnity::CesiumIonRasterOverlay rasterOverlay =
            tileset.gameObject()
                .GetComponent<CesiumForUnity::CesiumIonRasterOverlay>();
        if (rasterOverlay != nullptr &&
            System::String::IsNullOrEmpty(rasterOverlay.ionAccessToken())) {
          rasterOverlay.Refresh();
        }
      }
    }
  } else {
    UnityEngine::Debug::LogError(System::String(
        "An error occurred while selecting a token: " + response.errorMessage));
  }
}
} // namespace

void SelectIonTokenWindowImpl::CreateToken(
    const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  if (!this->_promise) {
    return;
  }

  CesiumAsync::Promise<std::optional<CesiumIonClient::Token>> promise =
      std::move(*this->_promise);
  this->_promise.reset();

  const std::string& name = window.createdTokenName().ToStlString();

  auto getToken = [this, name, session = getSession(window)]() {
    if (name.empty()) {
      return getAsyncSystem().createResolvedFuture(
          CesiumIonClient::Response<CesiumIonClient::Token>());
    }

    // Create a new token, initially only with access to asset ID 1
    // (Cesium World Terrain).
    return session.NativeImplementation().getConnection()->createToken(
        name,
        {"assets:read"},
        std::vector<int64_t>{1},
        std::nullopt);
  };

  getToken().thenInMainThread(
      [window, promise = std::move(promise), server = getServer(window)](
          CesiumIonClient::Response<CesiumIonClient::Token>&& response) {
        updateDefaultToken(server, response);
        promise.resolve(std::move(response.value));
        window.Close();
      });
}

void SelectIonTokenWindowImpl::UseExistingToken(
    const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  if (!this->_promise) {
    return;
  }

  CesiumAsync::Promise<std::optional<CesiumIonClient::Token>> promise =
      std::move(*this->_promise);
  this->_promise.reset();

  int tokenIndex = window.selectedExistingTokenIndex();
  const CesiumIonClient::Token& token = *this->_tokens[tokenIndex];
  auto getToken = [this, token]() {
    return getAsyncSystem().createResolvedFuture(
        CesiumIonClient::Response<CesiumIonClient::Token>(
            CesiumIonClient::Token(token),
            200,
            "",
            ""));
  };

  getToken().thenInMainThread(
      [window, promise = std::move(promise), server = getServer(window)](
          CesiumIonClient::Response<CesiumIonClient::Token>&& response) {
        updateDefaultToken(server, response);
        promise.resolve(std::move(response.value));
        window.Close();
      });
}

void SelectIonTokenWindowImpl::SpecifyToken(
    const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  if (!this->_promise) {
    return;
  }

  CesiumAsync::Promise<std::optional<CesiumIonClient::Token>> promise =
      std::move(*this->_promise);
  this->_promise.reset();
  const std::string& token = window.specifiedToken().ToStlString();

  auto getToken = [this, token, session = getSession(window)]() {
    // Check if this is a known token, and use it if so.
    return session.NativeImplementation().findToken(token).thenInMainThread(
        [this,
         token](CesiumIonClient::Response<CesiumIonClient::Token>&& response) {
          if (response.value) {
            return std::move(response);
          } else {
            CesiumIonClient::Token t;
            t.token = token;
            return CesiumIonClient::Response(std::move(t), 200, "", "");
          }
        });
  };

  getToken().thenInMainThread(
      [window, promise = std::move(promise), server = getServer(window)](
          CesiumIonClient::Response<CesiumIonClient::Token>&& response) {
        updateDefaultToken(server, response);
        promise.resolve(std::move(response.value));
        window.Close();
      });
}

} // namespace CesiumForUnityNative
