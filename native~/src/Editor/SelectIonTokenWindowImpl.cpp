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

  return window._selection->future;
}

/*static*/ CesiumAsync::Future<std::optional<CesiumIonClient::Token>>
SelectIonTokenWindowImpl::SelectTokenIfNecessary(
    const DotNet::CesiumForUnity::CesiumIonServer& server) {
  CesiumForUnity::CesiumIonSession session =
      CesiumForUnity::CesiumIonServerManager::instance().GetSession(server);

  return session.NativeImplementation()
      .getProjectDefaultTokenDetails(session)
      .thenInMainThread([server,
                         session,
                         generation =
                             session.NativeImplementation().generation()](
                            const CesiumIonClient::Token& token) {
        if (session == nullptr ||
            generation != session.NativeImplementation().generation())
          return getAsyncSystem().createResolvedFuture(PendingToken::Result{});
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
    return generation == impl.generation() && connection ? &*connection
                                                         : nullptr;
  };
  return SelectTokenIfNecessary(server)
      .thenInMainThread([current, session, assetIDs](const Result& selected) {
        if (!selected || selected->id.empty())
          return getAsyncSystem().createResolvedFuture(Result(selected));
        if (current())
          session.NativeImplementation().invalidateProjectDefaultTokenDetails();
        return authorizeToken(
            getAsyncSystem(),
            current,
            selected->id,
            assetIDs);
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
    : _selection(std::make_shared<PendingToken>(getAsyncSystem())) {}

SelectIonTokenWindowImpl::~SelectIonTokenWindowImpl() = default;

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
template <typename Start>
void selectToken(
    const CesiumForUnity::SelectIonTokenWindow& window,
    std::shared_ptr<PendingToken> selection,
    Start start) {
  if (selection->submitted)
    return;
  selection->submitted = true;
  const auto session = getSession(window);
  const auto server = getServer(window);
  const auto generation = session.NativeImplementation().generation();
  std::weak_ptr<PendingToken> pending = selection;
  auto fail = [window, pending, session, generation](std::exception&& error) {
    if (auto token = pending.lock()) {
      token->resolve({});
      if (window != nullptr) {
        if (session != nullptr &&
            session.NativeImplementation().generation() == generation)
          UnityEngine::Debug::LogError(System::String(
              std::string("Token selection failed. Please retry. ") +
              error.what()));
        window.Close();
      }
    }
  };
  try {
    start(session)
        .thenInMainThread(
            [window, server, session, generation, pending](
                CesiumIonClient::Response<CesiumIonClient::Token>&& response) {
              auto token = pending.lock();
              if (!token)
                return;
              if (window == nullptr || server == nullptr ||
                  getServer(window) != server || session == nullptr ||
                  generation != session.NativeImplementation().generation()) {
                token->resolve({});
              } else {
                updateDefaultToken(server, response);
                token->resolve(std::move(response.value));
              }
              if (window != nullptr)
                window.Close();
            })
        .catchInMainThread(fail);
  } catch (const std::exception& error) {
    fail(std::runtime_error(error.what()));
  }
}
} // namespace

void SelectIonTokenWindowImpl::CreateToken(
    const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  selectToken(window, _selection, [&](const auto& session) {
    auto name = window.createdTokenName().ToStlString();
    const auto& connection = session.NativeImplementation().getConnection();
    if (!connection || name.empty())
      throw std::runtime_error(
          "Creating a token requires a connection and a name.");
    return connection->createToken(
        name,
        {"assets:read"},
        std::vector<int64_t>{1},
        std::nullopt);
  });
}

void SelectIonTokenWindowImpl::UseExistingToken(
    const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  selectToken(window, _selection, [&](const auto&) {
    const auto& token = _tokens.at(window.selectedExistingTokenIndex());
    return getAsyncSystem().createResolvedFuture(
        CesiumIonClient::Response<CesiumIonClient::Token>(
            CesiumIonClient::Token(*token),
            200,
            "",
            ""));
  });
}

void SelectIonTokenWindowImpl::SpecifyToken(
    const DotNet::CesiumForUnity::SelectIonTokenWindow& window) {
  selectToken(window, _selection, [&](const auto& session) {
    auto token = window.specifiedToken().ToStlString();
    return session.NativeImplementation().findToken(token).thenInMainThread(
        [token](CesiumIonClient::Response<CesiumIonClient::Token>&& response) {
          if (response.value)
            return std::move(response);
          CesiumIonClient::Token t;
          t.token = token;
          return CesiumIonClient::Response(std::move(t), 200, "", "");
        });
  });
}

} // namespace CesiumForUnityNative
