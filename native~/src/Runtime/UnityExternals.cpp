#include "UnityExternals.h"

#include "LegacyRequestCache.h"
#include "TracingCacheDatabase.h"
#include "UnityEmscriptenAssetAccessor.h"
#include "UnityPrepareRendererResources.h"
#include "UnityTaskProcessor.h"
#include "UnityWebRequestAssetAccessor.h"

#include <Cesium3DTilesSelection/Tileset.h>
#include <CesiumAsync/AsyncSystem.h>
#include <CesiumAsync/CachingAssetAccessor.h>
#include <CesiumAsync/GunzipAssetAccessor.h>
#include <CesiumAsync/TieredCacheDatabase.h>
#include <CesiumUtility/CreditSystem.h>

#include <DotNet/CesiumForUnity/CesiumCreditSystem.h>
#include <DotNet/CesiumForUnity/CesiumIonServer.h>
#include <DotNet/CesiumForUnity/CesiumRuntimeSettings.h>
#include <DotNet/System/Array1.h>
#include <DotNet/System/Object.h>
#include <DotNet/System/String.h>
#include <DotNet/UnityEngine/Application.h>
#include <DotNet/UnityEngine/Debug.h>
#include <DotNet/UnityEngine/GameObject.h>
#include <DotNet/UnityEngine/SceneManagement/Scene.h>
#include <DotNet/UnityEngine/SceneManagement/SceneManager.h>

#if UNITY_EDITOR
#include "AuthorizeToken.h"

#include <DotNet/CesiumForUnity/CesiumIonServerManager.h>
#include <DotNet/CesiumForUnity/CesiumIonSession.h>
#include <DotNet/System/AppDomain.h>
#include <DotNet/System/Collections/Generic/IReadOnlyCollection1.h>
#include <DotNet/System/Collections/Generic/IReadOnlyList1.h>
#include <DotNet/System/EventArgs.h>
#include <DotNet/System/EventHandler.h>
#include <DotNet/UnityEditor/AssemblyReloadCallback.h>
#include <DotNet/UnityEditor/AssemblyReloadEvents.h>
#endif

#include <algorithm>
#include <filesystem>
#include <string>

using namespace CesiumUtility;
using namespace Cesium3DTilesSelection;
using namespace CesiumAsync;
using namespace DotNet;

namespace CesiumForUnityNative {

namespace {

std::shared_ptr<IAssetAccessor> pAccessor = nullptr;
std::shared_ptr<ITaskProcessor> pTaskProcessor = nullptr;
std::optional<AsyncSystem> asyncSystem;
std::weak_ptr<TieredCacheDatabase> pRequestCache;

#ifdef __EMSCRIPTEN__
std::shared_ptr<UnityEmscriptenAssetAccessor> pWebRequestAccessor = nullptr;
#else
std::shared_ptr<UnityWebRequestAssetAccessor> pWebRequestAccessor = nullptr;
#endif

void shutdownExternals();

} // namespace

void initializeExternals() {
  CESIUM_ASSERT(pAccessor == nullptr);
  CESIUM_ASSERT(pTaskProcessor == nullptr);
  CESIUM_ASSERT(!asyncSystem.has_value());
  CESIUM_ASSERT(pWebRequestAccessor == nullptr);

  try {
    std::string tempPath =
        UnityEngine::Application::temporaryCachePath().ToStlString();
    TieredCacheDatabase::Options cacheOptions;
    cacheOptions.directory = tempPath;
    cacheOptions.memoryBytes =
        uint64_t(std::max(
            CesiumForUnity::CesiumRuntimeSettings::memoryCacheSizeMB(),
            0))
        << 20;
    cacheOptions.diskBytes =
        uint64_t(std::max(
            CesiumForUnity::CesiumRuntimeSettings::diskCacheSizeMB(),
            0))
        << 20;
    cacheOptions.persistent =
        CesiumForUnity::CesiumRuntimeSettings::persistentRequestCache();

#ifndef __EMSCRIPTEN__
    removeLegacyRequestCache(std::filesystem::path(std::u8string(
        reinterpret_cast<const char8_t*>(tempPath.data()),
        tempPath.size())));
#endif

    pWebRequestAccessor =
#ifdef __EMSCRIPTEN__
        std::make_shared<UnityEmscriptenAssetAccessor>();
#else
        std::make_shared<UnityWebRequestAssetAccessor>();
#endif

    // Unless persistentRequestCache is set, the cache lasts only as long as
    // the process, so no response is reused in a later session.
    auto pTieredCache = std::make_shared<TieredCacheDatabase>(
        spdlog::default_logger(),
        cacheOptions);
    pRequestCache = pTieredCache;
    std::shared_ptr<ICacheDatabase> pCacheDatabase = std::move(pTieredCache);

    // Set CESIUM_CACHE_TRACE to record cache operations for Tools~/cache-sim.
    const std::string tracePath =
        TracingCacheDatabase::tracePathFromEnvironment(tempPath);
    if (!tracePath.empty()) {
      pCacheDatabase = std::make_shared<TracingCacheDatabase>(
          std::move(pCacheDatabase),
          tracePath);
    }

    pAccessor = std::make_shared<GunzipAssetAccessor>(
        std::make_shared<CachingAssetAccessor>(
            spdlog::default_logger(),
            pWebRequestAccessor,
            std::move(pCacheDatabase)));

    pTaskProcessor = std::make_shared<UnityTaskProcessor>();
    asyncSystem.emplace(pTaskProcessor);
  } catch (const std::exception& e) {
    spdlog::error("Failed to initialize Cesium externals: {}", e.what());
    throw;
  }

#if UNITY_EDITOR
  DotNet::UnityEditor::AssemblyReloadEvents::add_beforeAssemblyReload(
      DotNet::UnityEditor::AssemblyReloadCallback(
          []() { shutdownExternals(); }));
  DotNet::System::AppDomain::CurrentDomain().add_DomainUnload(
      DotNet::System::EventHandler([](const DotNet::System::Object& sender,
                                      const DotNet::System::EventArgs& e) {
        // This is hacky. We need to free the ObjectHandles for the two
        // parameters before we call endCurrentAppDomain, or else we assert
        // when we do it afterward because the handles are from the "wrong"
        // AppDomain and finalization hasn't started yet. To free the handles,
        // we need to cast away const.
        const_cast<DotNet::System::Object&>(sender) = nullptr;
        const_cast<DotNet::System::EventArgs&>(e) = nullptr;
        Reinterop::ObjectHandle::endCurrentAppDomain();
      }));
#endif
}

namespace {

void shutdownExternals() {
  // Log while Unity can still receive it; the cache itself may outlive this.
  if (std::shared_ptr<TieredCacheDatabase> pCache = pRequestCache.lock())
    pCache->logStatistics();
  pRequestCache.reset();

#ifndef __EMSCRIPTEN__
  if (pWebRequestAccessor) {
    pWebRequestAccessor->failAllFutureRequests();
    pWebRequestAccessor->cancelActiveRequests();
  }
#endif

  // Before destroying the rest of the externals, we must ensure all async work
  // has completed. This isn't extremely easy to determine. We need to find all
  // the Tilesets and ActivatedRasterOverlays and ask them if any loads are in
  // progress.
  int32_t sceneCount = UnityEngine::SceneManagement::SceneManager::sceneCount();
  for (int32_t i = 0; i < sceneCount; ++i) {
    System::Array1<UnityEngine::GameObject> gameObjects =
        UnityEngine::SceneManagement::SceneManager::GetSceneAt(i)
            .GetRootGameObjects();
    for (int32_t j = 0; j < gameObjects.Length(); ++j) {
      System::Array1<CesiumForUnity::Cesium3DTileset> tilesets =
          gameObjects[j]
              .GetComponentsInChildren<CesiumForUnity::Cesium3DTileset>();
      for (int32_t k = 0; k < tilesets.Length(); ++k) {
        Tileset* pTileset = tilesets[k].NativeImplementation().getTileset();
        if (pTileset) {
          if (!pTileset->waitForAllLoadsToComplete(1000.0)) {
            UnityEngine::Debug::LogWarning(System::String(fmt::format(
                "Waiting up to 30 seconds for '{}' loads to "
                "complete so that the AppDomain can be unloaded.",
                tilesets[k].name().ToStlString())));
            if (!pTileset->waitForAllLoadsToComplete(30000.0)) {
              UnityEngine::Debug::LogError(System::String(fmt::format(
                  "Timed out waiting for '{}' loads to complete.",
                  tilesets[k].name().ToStlString())));
            }
          }
        }
      }
    }
  }

#if UNITY_EDITOR
  // We also need to wait for in-progress CesiumIonSessions to finish.
  System::Collections::Generic::IReadOnlyList1<CesiumForUnity::CesiumIonServer>
      serverList = CesiumForUnity::CesiumIonServerManager::instance().servers();
  System::Collections::Generic::IReadOnlyCollection1<
      CesiumForUnity::CesiumIonServer>
      serverCollection = serverList;
  for (int32_t i = 0; i < serverCollection.Count(); ++i) {
    CesiumForUnity::CesiumIonSession session =
        CesiumForUnity::CesiumIonServerManager::instance().GetSession(
            serverList[i]);
    while (session.IsBusy()) {
      pAccessor->tick();
      asyncSystem->dispatchMainThreadTasks();
    }
  }

  // IsBusy does not track token edits. The next domain cannot wait for
  // continuations on the async system we are about to discard.
  resetTokenAuthorizations();
#endif

  pWebRequestAccessor.reset();
  pAccessor.reset();
  pTaskProcessor.reset();
  asyncSystem.reset();
}

} // namespace

const std::shared_ptr<IAssetAccessor>& getAssetAccessor() {
  if (pAccessor == nullptr) {
    initializeExternals();
  }
  return pAccessor;
}

const std::shared_ptr<ITaskProcessor>& getTaskProcessor() {
  if (pTaskProcessor == nullptr) {
    initializeExternals();
  }
  return pTaskProcessor;
}

AsyncSystem& getAsyncSystem() {
  if (!asyncSystem) {
    initializeExternals();
  }
  return *asyncSystem;
}

} // namespace CesiumForUnityNative
