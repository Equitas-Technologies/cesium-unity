#pragma once

#include <DotNet/Reinterop/ReinteropNativeException.h>
#include <DotNet/System/Exception.h>
#include <DotNet/System/Object.h>
#include <DotNet/System/String.h>
#include <DotNet/UnityEngine/Debug.h>

#include <exception>
#include <string>

namespace CesiumForUnityNative {

// Logging for noexcept callbacks invoked by Cesium Native. Every call into
// managed code can throw, including the log call itself while the AppDomain
// is reloading, so a failure to log is swallowed rather than escaping into
// std::terminate.

/**
 * @brief Logs a message to the Unity console. Never throws.
 */
inline void logNoThrow(const char* message) noexcept {
  try {
    DotNet::UnityEngine::Debug::Log(DotNet::System::String(message));
  } catch (...) {
  }
}

/**
 * @brief Logs the exception currently being handled as an error, preceded by
 * `context`. Must be called from inside a catch block. Never throws.
 *
 * A managed exception is logged as the exception object itself, so the Unity
 * console shows its type, message and stack trace.
 */
inline void logCaughtExceptionNoThrow(const char* context) noexcept {
  try {
    try {
      throw;
    } catch (const DotNet::Reinterop::ReinteropNativeException& e) {
      DotNet::UnityEngine::Debug::LogError(DotNet::System::String(context));
      DotNet::UnityEngine::Debug::LogError(e.GetDotNetException());
    } catch (const std::exception& e) {
      DotNet::UnityEngine::Debug::LogError(
          DotNet::System::String(std::string(context) + ": " + e.what()));
    } catch (...) {
      DotNet::UnityEngine::Debug::LogError(DotNet::System::String(context));
    }
  } catch (...) {
  }
}

} // namespace CesiumForUnityNative
