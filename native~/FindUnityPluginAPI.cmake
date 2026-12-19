# Sets UNITY_PLUGIN_API_DIR to a Unity Editor's PluginAPI folder, which holds
# IUnityInterface.h and IUnityProfiler.h.
#
# Builds started by Unity (CompileCesiumForUnityNative) or by Build~ pass the
# folder of the Editor doing the build. A plain cmake configure asks the Unity
# CLI (`unity editors --installed`) and uses the default Editor, or else the
# newest installed final release.

function(_cesium_unity_plugin_api_from_editor location out)
  # macOS: <Editor>/Unity.app/Contents/Resources/PluginAPI
  # Windows, Linux: <Editor>/Editor/Data/PluginAPI (the CLI may list either
  # the install folder or its Editor folder).
  foreach(candidate
      "${location}/Contents/Resources/PluginAPI"
      "${location}/Editor/Data/PluginAPI"
      "${location}/Data/PluginAPI")
    if(EXISTS "${candidate}/IUnityProfiler.h")
      set(${out} "${candidate}" PARENT_SCOPE)
      return()
    endif()
  endforeach()
  set(${out} "" PARENT_SCOPE)
endfunction()

function(_cesium_unity_plugin_api_from_cli out)
  set(${out} "" PARENT_SCOPE)
  find_program(UNITY_CLI NAMES unity HINTS "$ENV{HOME}/.unity/bin" "$ENV{USERPROFILE}/.unity/bin")
  if(NOT UNITY_CLI)
    return()
  endif()
  execute_process(
    COMMAND "${UNITY_CLI}" editors --installed --json --no-banner --non-interactive
    OUTPUT_VARIABLE json
    RESULT_VARIABLE result
    ERROR_QUIET)
  if(NOT result EQUAL 0)
    return()
  endif()
  string(JSON count ERROR_VARIABLE error LENGTH "${json}" data items)
  if(error OR count EQUAL 0)
    return()
  endif()

  set(best_version "")
  set(best_location "")
  math(EXPR last "${count} - 1")
  foreach(i RANGE ${last})
    string(JSON version GET "${json}" data items ${i} version)
    string(JSON location GET "${json}" data items ${i} location)
    string(JSON is_default GET "${json}" data items ${i} default)
    if(is_default)
      set(best_location "${location}")
      break()
    endif()
    # Skip alpha and beta Editors. Final releases end in f<n> (or c<n> for
    # China releases).
    if(NOT version MATCHES "^[0-9]+\\.[0-9]+\\.[0-9]+[fc][0-9]+$")
      continue()
    endif()
    string(REGEX REPLACE "[fc]" "." comparable "${version}")
    if(best_version STREQUAL "" OR comparable VERSION_GREATER best_version)
      set(best_version "${comparable}")
      set(best_location "${location}")
    endif()
  endforeach()

  if(NOT best_location STREQUAL "")
    _cesium_unity_plugin_api_from_editor("${best_location}" dir)
    set(${out} "${dir}" PARENT_SCOPE)
  endif()
endfunction()

if(NOT UNITY_PLUGIN_API_DIR)
  _cesium_unity_plugin_api_from_cli(_unity_plugin_api_dir)
  set(UNITY_PLUGIN_API_DIR "${_unity_plugin_api_dir}" CACHE PATH
    "A Unity Editor's PluginAPI folder, which holds IUnityInterface.h and IUnityProfiler.h." FORCE)
endif()

if(NOT EXISTS "${UNITY_PLUGIN_API_DIR}/IUnityProfiler.h")
  message(FATAL_ERROR
    "Unity's native plugin headers were not found. Pass -DUNITY_PLUGIN_API_DIR=<Editor>/"
    "Unity.app/Contents/Resources/PluginAPI (macOS) or <Editor>/Editor/Data/PluginAPI "
    "(Windows, Linux), or install the Unity CLI so the build can find an installed Editor.")
endif()
message(STATUS "Unity plugin API: ${UNITY_PLUGIN_API_DIR}")
