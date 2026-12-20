#pragma once

// Cesium's tracing macros for Cesium for Unity. The build force-includes this
// header into every C++ file, including cesium-native's, and defines
// CESIUM_OVERRIDE_TRACING so that CesiumUtility/Tracing.h defines nothing.
//
// CESIUM_TRACE becomes a Unity Profiler sample on the calling thread. Each
// call site creates its marker once, the first time it runs, so the name
// expression is evaluated only then.
//
// The other macros measure operations that may begin and end on different
// threads. Unity's samples must begin and end on the same thread, so they do
// nothing here.

#include "UnityProfiler.h"

// Code that publishes its own Profiler counters checks this.
#define CESIUM_UNITY_PROFILER_COUNTERS 1

#define CESIUM_UNITY_TRACE_NAME_AUX1(A, B) A##B
#define CESIUM_UNITY_TRACE_NAME_AUX2(A, B) CESIUM_UNITY_TRACE_NAME_AUX1(A, B)

#define CESIUM_TRACE(name)                                                     \
  static const ::CesiumForUnityNative::UnityProfiler::Marker                   \
      CESIUM_UNITY_TRACE_NAME_AUX2(cesiumTraceMarker, __LINE__)(               \
          ::CesiumForUnityNative::UnityProfiler::traceName(name));             \
  const ::CesiumForUnityNative::UnityProfiler::Scope                           \
  CESIUM_UNITY_TRACE_NAME_AUX2(cesiumTraceScope, __LINE__)(                    \
      CESIUM_UNITY_TRACE_NAME_AUX2(cesiumTraceMarker, __LINE__))

// With CESIUM_UNITY_TRACE_INTEROP, every call that Reinterop's generated code
// makes into C# is a marker too, named "C# Namespace::Type::Member".
#ifdef CESIUM_UNITY_TRACE_INTEROP
#if defined(_MSC_VER) && !defined(__clang__)
#define CESIUM_UNITY_FUNCTION_SIGNATURE __FUNCTION__
#else
#define CESIUM_UNITY_FUNCTION_SIGNATURE __PRETTY_FUNCTION__
#endif
#define REINTEROP_TRACE()                                                      \
  static const ::CesiumForUnityNative::UnityProfiler::Marker                   \
      cesiumInteropMarker(                                                     \
          ::CesiumForUnityNative::UnityProfiler::Marker::FromSignature{},      \
          CESIUM_UNITY_FUNCTION_SIGNATURE);                                    \
  const ::CesiumForUnityNative::UnityProfiler::Scope cesiumInteropScope(       \
      cesiumInteropMarker)
#endif

#define CESIUM_TRACE_INIT(filename)
#define CESIUM_TRACE_SHUTDOWN()
#define CESIUM_TRACE_BEGIN(name)
#define CESIUM_TRACE_END(name)
#define CESIUM_TRACE_BEGIN_IN_TRACK(name)
#define CESIUM_TRACE_END_IN_TRACK(name)
#define CESIUM_TRACE_DECLARE_TRACK_SET(id, name)
#define CESIUM_TRACE_USE_TRACK_SET(id)
#define CESIUM_TRACE_LAMBDA_CAPTURE_TRACK() tracingTrack = false
#define CESIUM_TRACE_USE_CAPTURED_TRACK()
