#pragma once

// This header is force-included into every C++ file of the build (see
// CesiumUnityTracing.h), so it includes nothing. Including standard headers
// here would put them ahead of each file's own configuration, such as
// _USE_MATH_DEFINES, which MSVC's <cmath> reads only the first time.

struct UnityProfilerMarkerDesc;

namespace CesiumForUnityNative {
namespace UnityProfiler {

// A Unity Profiler marker for native code. Create one per call site, as a
// function-local static, so that it is set up only once. CESIUM_TRACE does
// this (see CesiumUnityTracing.h). Markers are never destroyed, so a thread
// still running during shutdown can't use one after it's gone.
//
// Markers and scopes do nothing until Unity has handed the plugin its
// profiler interface, and nothing in players that have no profiler.
class Marker {
public:
  // A few cesium-native traces append the image size to their name ("copy
  // image 256x256x4x1"). That suffix is dropped so that each call site is
  // one marker.
  explicit Marker(const char* name) noexcept;

  // A marker named after a function, from its signature as the compiler
  // gives it (__PRETTY_FUNCTION__ or MSVC's __FUNCTION__). The name keeps the
  // qualified function name without the return type, parameters or the
  // DotNet:: namespace, and is prefixed with "C# ".
  struct FromSignature {};
  Marker(FromSignature, const char* signature) noexcept;
  const UnityProfilerMarkerDesc* get() const noexcept;

  Marker(const Marker&) = delete;
  Marker& operator=(const Marker&) = delete;

private:
  const char* _name;
  // Accessed atomically (std::atomic_ref) in UnityProfiler.cpp.
  mutable const UnityProfilerMarkerDesc* _pDesc;
};

class Scope {
public:
  explicit Scope(const Marker& marker) noexcept;
  ~Scope() noexcept;

  Scope(const Scope&) = delete;
  Scope& operator=(const Scope&) = delete;

private:
  const UnityProfilerMarkerDesc* _pDesc;
};

// A Unity Profiler counter in the Memory category, for values Unity can't
// see itself, such as memory the plugin allocates directly from the graphics
// API. Create one per value, as a static; it is never destroyed. The plugin
// keeps the running total, so changes made before Unity hands over its
// profiler still show up once it does. Readable with a ProfilerRecorder.
class Counter {
public:
  enum class Unit { Bytes, Count };
  Counter(const char* name, Unit unit) noexcept;
  void add(long long delta) noexcept;

  Counter(const Counter&) = delete;
  Counter& operator=(const Counter&) = delete;

private:
  void* value() noexcept;

  const char* _name;
  Unit _unit;
  // Accessed atomically (std::atomic_ref) in UnityProfiler.cpp.
  long long _total;
  void* _pValue;
};

// A trace name as a C string, from a string literal or a std::string (or
// anything else with c_str()), without naming std::string here.
inline const char* traceName(const char* name) noexcept { return name; }
template <typename T> const char* traceName(const T& name) noexcept {
  return name.c_str();
}

// Whether Unity provided the profiler interface.
bool isAvailable() noexcept;

} // namespace UnityProfiler
} // namespace CesiumForUnityNative
