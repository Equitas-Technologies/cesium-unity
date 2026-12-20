#include "UnityProfiler.h"

// Unity's headers use size_t and NULL without including what declares them,
// so <cstddef> must come first.
// clang-format off
#include <cstddef>
#include <IUnityInterface.h>
#include <IUnityProfiler.h>
// clang-format on

#include <atomic>
#include <cstdint>
#include <cstring>
#include <new>
#include <string>
#include <string_view>

namespace CesiumForUnityNative::UnityProfiler {
namespace {

std::atomic<IUnityProfilerV2*> g_pProfiler{nullptr};
std::atomic<UnityProfilerCategoryId> g_category{kUnityProfilerCategoryScripts};

void load(IUnityInterfaces* pInterfaces) noexcept {
  if (!pInterfaces)
    return;
  IUnityProfilerV2* pProfiler = pInterfaces->Get<IUnityProfilerV2>();
  if (!pProfiler || !pProfiler->IsAvailable())
    return;

  UnityProfilerCategoryId category = kUnityProfilerCategoryScripts;
  if (pProfiler->CreateCategory(&category, "Cesium", 0) != 0)
    category = kUnityProfilerCategoryScripts;
  g_category.store(category);
  g_pProfiler.store(pProfiler, std::memory_order_release);
}

void unload() noexcept { g_pProfiler.store(nullptr); }

} // namespace

namespace {
// Copies a name into storage that lives until the process exits.
const char* keepName(std::string_view view) noexcept {
  char* copy = new (std::nothrow) char[view.size() + 1];
  if (copy) {
    std::memcpy(copy, view.data(), view.size());
    copy[view.size()] = '\0';
  }
  return copy;
}
} // namespace

Marker::Marker(const char* name) noexcept : _name(nullptr), _pDesc(nullptr) {
  std::string_view view(name ? name : "");
  // Drop a trailing size such as " 256x256x4x1".
  const size_t space = view.rfind(' ');
  if (space != std::string_view::npos && space + 1 < view.size() &&
      view.find_first_not_of("0123456789x", space + 1) ==
          std::string_view::npos) {
    view = view.substr(0, space);
  }
  // Never freed: markers live until the process exits.
  _name = keepName(view);
}

Marker::Marker(FromSignature, const char* signature) noexcept
    : _name(nullptr), _pDesc(nullptr) {
  std::string_view view(signature ? signature : "");
  // The parameter list starts at the first '(' outside template arguments.
  size_t open = std::string_view::npos;
  int depth = 0;
  for (size_t i = 0; i < view.size(); ++i) {
    const char c = view[i];
    if (c == '<')
      ++depth;
    else if (c == '>' && depth > 0)
      --depth;
    else if (c == '(' && depth == 0 && i > 0 && view[i - 1] != ' ') {
      open = i;
      break;
    }
  }
  if (open != std::string_view::npos)
    view = view.substr(0, open);
  // The name starts after the last space outside template arguments, which
  // ends the return type, if there is one.
  depth = 0;
  for (size_t i = view.size(); i > 0; --i) {
    const char c = view[i - 1];
    if (c == '>')
      ++depth;
    else if (c == '<' && depth > 0)
      --depth;
    else if (c == ' ' && depth == 0) {
      view = view.substr(i);
      break;
    }
  }
  // A pointer or reference return type leaves its '*' or '&' on the name.
  while (!view.empty() && (view.front() == '*' || view.front() == '&'))
    view.remove_prefix(1);

  std::string name = "C# ";
  constexpr std::string_view dotNet = "DotNet::";
  for (size_t i = 0; i < view.size();) {
    if (view.compare(i, dotNet.size(), dotNet) == 0) {
      i += dotNet.size();
      if (name.size() >= 2 && name[name.size() - 1] == ':' &&
          name[name.size() - 2] == ':')
        name.resize(name.size() - 2);
      continue;
    }
    name += view[i++];
  }
  _name = keepName(name);
}

const UnityProfilerMarkerDesc* Marker::get() const noexcept {
  IUnityProfilerV2* pProfiler = g_pProfiler.load(std::memory_order_acquire);
  if (!pProfiler || !_name)
    return nullptr;

  // Two threads may both create the marker the first time; either result is
  // kept, and both name the same marker in the Profiler.
  std::atomic_ref<const UnityProfilerMarkerDesc*> desc(_pDesc);
  const UnityProfilerMarkerDesc* pDesc = desc.load(std::memory_order_acquire);
  if (pDesc)
    return pDesc;

  if (pProfiler->CreateMarker(
          &pDesc,
          _name,
          g_category.load(),
          kUnityProfilerMarkerFlagDefault,
          0) != 0) {
    return nullptr;
  }
  desc.store(pDesc, std::memory_order_release);
  return pDesc;
}

Scope::Scope(const Marker& marker) noexcept : _pDesc(nullptr) {
  IUnityProfilerV2* pProfiler = g_pProfiler.load(std::memory_order_acquire);
  // Not gated on IsEnabled(): a ProfilerRecorder in C# can record a marker
  // while the Profiler itself isn't capturing.
  if (!pProfiler)
    return;
  _pDesc = marker.get();
  if (_pDesc)
    pProfiler->BeginSample(_pDesc);
}

Scope::~Scope() noexcept {
  if (!_pDesc)
    return;
  IUnityProfilerV2* pProfiler = g_pProfiler.load(std::memory_order_acquire);
  if (pProfiler)
    pProfiler->EndSample(_pDesc);
}

Counter::Counter(const char* name, Unit unit) noexcept
    : _name(name), _unit(unit), _total(0), _pValue(nullptr) {}

void* Counter::value() noexcept {
  std::atomic_ref<void*> value(_pValue);
  void* pValue = value.load(std::memory_order_acquire);
  if (pValue)
    return pValue;
  IUnityProfilerV2* pProfiler = g_pProfiler.load(std::memory_order_acquire);
  if (!pProfiler)
    return nullptr;
  // Two threads may both create the counter the first time; Unity returns the
  // same value for the same name, and either result is kept.
  pValue = pProfiler->CreateCounterValue(
      kUnityProfilerCategoryMemory,
      _name,
      kUnityProfilerMarkerFlagCounter,
      kUnityProfilerMarkerDataTypeInt64,
      _unit == Unit::Bytes ? kUnityProfilerMarkerDataUnitBytes
                           : kUnityProfilerMarkerDataUnitCount,
      sizeof(std::int64_t),
      kUnityProfilerCounterFlushOnEndOfFrame | kUnityProfilerCounterFlagAtomic,
      nullptr,
      nullptr,
      nullptr);
  if (pValue)
    value.store(pValue, std::memory_order_release);
  return pValue;
}

void Counter::add(long long delta) noexcept {
  const long long total =
      std::atomic_ref<long long>(_total).fetch_add(delta) + delta;
  if (void* pValue = value())
    std::atomic_ref<std::int64_t>(*static_cast<std::int64_t*>(pValue))
        .store(total, std::memory_order_relaxed);
}

bool isAvailable() noexcept { return g_pProfiler.load() != nullptr; }

} // namespace CesiumForUnityNative::UnityProfiler

// Unity calls these when it loads and unloads a native plugin library. A
// static library (iOS, visionOS, Web) is linked into the app together with
// other plugins, which may define the same names, so it uses prefixed names.
// On iOS and visionOS, CesiumForUnity_RegisterUnityPlugin passes them to
// Unity.
#if CESIUM_FOR_UNITY_STATIC_PLUGIN
#define CESIUM_UNITY_PLUGIN_LOAD CesiumForUnity_UnityPluginLoad
#define CESIUM_UNITY_PLUGIN_UNLOAD CesiumForUnity_UnityPluginUnload
#else
#define CESIUM_UNITY_PLUGIN_LOAD UnityPluginLoad
#define CESIUM_UNITY_PLUGIN_UNLOAD UnityPluginUnload
#endif

extern "C" {

void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API
CESIUM_UNITY_PLUGIN_LOAD(IUnityInterfaces* pInterfaces) {
  CesiumForUnityNative::UnityProfiler::load(pInterfaces);
}

void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API CESIUM_UNITY_PLUGIN_UNLOAD() {
  CesiumForUnityNative::UnityProfiler::unload();
}

#if CESIUM_FOR_UNITY_REGISTER_PLUGIN
// Provided by the Unity player (UnityFramework or UnityRuntime). Unity 6
// renamed it UnityRegisterPlugin, but keeps this name, and Unity 2022.3 has
// only this one.
typedef void(UNITY_INTERFACE_API* CesiumUnityPluginLoadFunc)(IUnityInterfaces*);
typedef void(UNITY_INTERFACE_API* CesiumUnityPluginUnloadFunc)();
void UnityRegisterRenderingPluginV5(
    CesiumUnityPluginLoadFunc loadPlugin,
    CesiumUnityPluginUnloadFunc unloadPlugin);

// Called from C# at startup (NativePluginRegistration.cs). Unity calls
// CesiumForUnity_UnityPluginLoad from inside this call when the engine is
// already running.
void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API
CesiumForUnity_RegisterUnityPlugin() {
  UnityRegisterRenderingPluginV5(
      &CesiumForUnity_UnityPluginLoad,
      &CesiumForUnity_UnityPluginUnload);
}
#endif
}
