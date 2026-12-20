cmake_minimum_required(VERSION 3.18)
set(CMAKE_EXPORT_COMPILE_COMMANDS ON)

project(CesiumForUnityNative
    VERSION 0.1.0
    LANGUAGES CXX C
)

# By default, vcpkg (or is it cmake?) will try to link against the Debug version
# of the vcpkg libraries when we build the RelWithDebInfo configuration. Tell it
# to prefer Release instead. vcpkg Release builds DO have debug symbols, just like
# RelWithDebInfo.
SET(CMAKE_MAP_IMPORTED_CONFIG_RELWITHDEBINFO "RelWithDebInfo;Release;")
set(CMAKE_MAP_IMPORTED_CONFIG_MINSIZEREL "MinSizeRel;Release;")

# When building for the Editor, both Runtime and Editor assemblies are
# written to the Editor directory so that Unity won't load them in
# a standalone build.
if (CMAKE_INSTALL_PREFIX_INITIALIZED_TO_DEFAULT)
  set(CMAKE_INSTALL_PREFIX "${CMAKE_CURRENT_LIST_DIR}/../Editor" CACHE PATH "Installed to the Editor directory." FORCE)
endif()

option(CESIUM_TRACING_ENABLED "Whether to enable the Cesium performance tracing framework (CESIUM_TRACE_* macros)." OFF)
option(EDITOR "Whether to build with Editor support." ON)
set(REINTEROP_GENERATED_DIRECTORY "generated-Editor" CACHE STRING "The subdirectory of each native library in which the Reinterop-generated code is found.")

get_filename_component(REINTEROP_GENERATED_DIRECTORY "${REINTEROP_GENERATED_DIRECTORY}" ABSOLUTE)
include("${CMAKE_CURRENT_SOURCE_DIR}/CheckReinterop.cmake")
reinterop_snapshot("${REINTEROP_GENERATED_DIRECTORY}" REINTEROP_SNAPSHOT)
# Remove the old Unity WebGL include path before any subproject inherits it.
list(REMOVE_ITEM CMAKE_CXX_STANDARD_INCLUDE_DIRECTORIES "${REINTEROP_GENERATED_DIRECTORY}/include")
if(NOT EXISTS "${REINTEROP_SNAPSHOT}/src/initializeReinterop.cpp" OR
   NOT EXISTS "${REINTEROP_SNAPSHOT}/include/DotNet/CesiumForUnity/Cesium3DTileset.h")
  message(FATAL_ERROR "Missing generated Reinterop bindings in ${REINTEROP_GENERATED_DIRECTORY}. "
    "Run ReinteropGenerate on the compiled Unity assembly for this target first, "
    "or set REINTEROP_GENERATED_DIRECTORY to their generated directory.")
endif()

# Unity Profiler markers are for the Editor and Development players. A
# Release or MinSizeRel player build leaves them out unless asked for.
if(EDITOR OR NOT CMAKE_BUILD_TYPE MATCHES "^(Release|MinSizeRel)$")
  set(_cesiumUnityProfilerDefault ON)
else()
  set(_cesiumUnityProfilerDefault OFF)
endif()
option(CESIUM_UNITY_PROFILER "Whether CESIUM_TRACE scopes, in cesium-native and here, become Unity Profiler samples." ${_cesiumUnityProfilerDefault})

if (CESIUM_TRACING_ENABLED)
    add_compile_definitions(CESIUM_TRACING_ENABLED=1)
elseif (CESIUM_UNITY_PROFILER)
    # Replace cesium-native's tracing macros with Unity Profiler markers in
    # every C++ file, cesium-native's included (see CesiumUnityTracing.h).
    set(CESIUM_UNITY_TRACING_HEADER "${CMAKE_CURRENT_SOURCE_DIR}/src/UnityProfiler/CesiumUnityTracing.h")
    add_compile_definitions(CESIUM_OVERRIDE_TRACING=1)
    if (MSVC)
        add_compile_options("$<$<COMPILE_LANGUAGE:CXX>:/FI${CESIUM_UNITY_TRACING_HEADER}>")
    else()
        add_compile_options("$<$<COMPILE_LANGUAGE:CXX,OBJCXX>:SHELL:-include \"${CESIUM_UNITY_TRACING_HEADER}\">")
    endif()
endif()

# In Debug builds on Windows, the default _ITERATOR_DEBUG_LEVEL=2 makes things _really_ slow,
# for little benefit. Use a more reasonable debug level.
if(WIN32)
  set(CMAKE_CXX_FLAGS_DEBUG "${CMAKE_CXX_FLAGS_DEBUG} /D_ITERATOR_DEBUG_LEVEL=1")
endif()

# Static libraries are eventually built into shared libraries, so we need
# position independent code.
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

if(NOT ${CMAKE_SYSTEM_NAME} MATCHES "WindowsStore")
  # Link with MSVC static runtime library. This is not supported on UWP / WindowsStore.
  set(CESIUM_MSVC_STATIC_RUNTIME_ENABLED ON)
  set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

  # This setting applies to tidy-html5
  set(USE_STATIC_RUNTIME ON)
endif()

set(CMAKE_POLICY_VERSION_MINIMUM "3.5")
function(add_tidy)
  set(CMAKE_POLICY_DEFAULT_CMP0077 NEW)
  set(BUILD_SHARED_LIB OFF)
  set(SUPPORT_CONSOLE_APP OFF)
  set(ENABLE_CONFIG_FILES OFF)
  add_subdirectory(extern/tidy-html5 EXCLUDE_FROM_ALL)
endfunction()
add_tidy()

if (${CMAKE_SYSTEM_NAME} STREQUAL "Emscripten")
  # Make sure we use the same compiler options as cesium-native. Yes, this is like
  # using a giant sledgehammer to pound in a tack. Watch your fingers.
  set(CESIUM_TARGET_WASM ON)
  include(extern/cesium-native/cmake/compiler.cmake)

  # The version of Emscripten included with Unity doesn't include sys/utime.h,
  # so tell tidy-html5 not to use it.
  target_compile_definitions(
    tidy-static
    PUBLIC
      HAS_FUTIME=0
  )

  target_compile_options(
    tidy-static
    PRIVATE
      -pthread
      -msimd128
      -mnontrapping-fptoint
      -mbulk-memory
      -fwasm-exceptions
      -sSUPPORT_LONGJMP=wasm
  )

  if (CESIUM_WASM64)
    target_compile_options(
      tidy-static
      PRIVATE
        -sMEMORY64=1
    )
  endif()
endif()

# Patch tidy-html5's sprtf.c to work on UWP. UWP doesn't have lstrlen, but
# it's totally unnecessary because simply passing -1 as the length will do the same thing.
# So just swap in the -1.
if (${CMAKE_SYSTEM_NAME} MATCHES "WindowsStore")
  get_target_property(tidySources tidy-static "SOURCES")
  list(REMOVE_ITEM tidySources "src/sprtf.c")
  file(READ "extern/tidy-html5/src/sprtf.c" sprtSource)
  string(REPLACE "int len = (int)lstrlen(ps);" "int len = -1;" sprtSource "${sprtSource}")
  file(CONFIGURE OUTPUT "${CMAKE_CURRENT_BINARY_DIR}/extern/tidy-html5/sprtf.c" CONTENT "${sprtSource}")
  list(APPEND tidySources "${CMAKE_CURRENT_BINARY_DIR}/extern/tidy-html5/sprtf.c")
  set_target_properties(tidy-static PROPERTIES "SOURCES" "${tidySources}")
endif()

if (${CMAKE_SYSTEM_NAME} STREQUAL "Android")
  set(HTTPLIB_USE_OPENSSL_IF_AVAILABLE OFF)
  set(ANDROID_ABI ${CMAKE_ANDROID_ARCH_ABI})
  set(ANDROID_NDK ${CMAKE_ANDROID_NDK})
endif()

# vcpkg setup
set(ENV{VCPKG_OVERLAY_PORTS} "${CMAKE_CURRENT_LIST_DIR}/vcpkg/ports")
set(ENV{VCPKG_OVERLAY_TRIPLETS} "${CMAKE_CURRENT_LIST_DIR}/vcpkg/triplets")

include(${CMAKE_CURRENT_SOURCE_DIR}/extern/cesium-native/cmake/detect-vcpkg-triplet.cmake)

if (NOT VCPKG_TRIPLET)
    if (DEFINED ENV{VCPKG_TRIPLET})
        set(VCPKG_TRIPLET "$ENV{VCPKG_TRIPLET}")
    elseif(DETECTED_VCPKG_TRIPLET_ERROR)
        message(FATAL_ERROR "${DETECTED_VCPKG_TRIPLET_ERROR}")
    elseif(DETECTED_VCPKG_TRIPLET STREQUAL "x64-osx" AND CMAKE_OSX_DEPLOYMENT_TARGET VERSION_GREATER_EQUAL "11.0")
        # Keep libraries built for newer macOS releases out of the Catalina cache.
        set(VCPKG_TRIPLET x64-osx-unity11)
    elseif(CESIUM_WASM64 AND "${DETECTED_VCPKG_TRIPLET}" STREQUAL "wasm32-emscripten")
        set(VCPKG_TRIPLET wasm64-emscripten-unity)
    else()
        set(VCPKG_TRIPLET "${DETECTED_VCPKG_TRIPLET}-unity")
    endif()
endif()

# We never need any of cesium-native's header files to be installed.
set(CESIUM_INSTALL_HEADERS OFF)

# We only need cesium-native's static lib files to be installed on iOS, visionOS and Wasm.
if (NOT CMAKE_SYSTEM_NAME MATCHES "^(iOS|visionOS|Emscripten)$")
    set(CESIUM_INSTALL_STATIC_LIBS OFF)
endif()

add_subdirectory(extern/swl-variant)

# We don't need cesium-native's Curl-based asset accessor, because Cesium for Unity supplies
# its own built on .NET libraries.
set(CESIUM_DISABLE_CURL ON)

# The request cache is cesium-native's TieredCacheDatabase, so SQLite isn't
# needed, except on the web, where SqliteCache stays available.
# TieredCacheDatabase's LMDB disk tier is left out on the web and UWP.
if (NOT ${CMAKE_SYSTEM_NAME} STREQUAL "Emscripten")
  set(CESIUM_DISABLE_SQLITE ON)
endif()

# In Emscripten builds _only_, using libjpeg-turbo leads to multiply-defined symbols because
# Unity itself appears to include this library. So disable it for Wasm builds.
if (${CMAKE_SYSTEM_NAME} STREQUAL "Emscripten")
  set(CESIUM_DISABLE_LIBJPEG_TURBO ON)
endif()

# The pinned dependency tests EZVCPKG_PACKAGES_DIR even for manual vcpkg
# installs when deciding whether to stage its public static dependencies.
if(DEFINED CESIUM_USE_EZVCPKG AND NOT CESIUM_USE_EZVCPKG AND DEFINED ENV{VCPKG_ROOT} AND NOT EZVCPKG_PACKAGES_DIR)
  set(EZVCPKG_PACKAGES_DIR "$ENV{VCPKG_ROOT}/packages")
  set(EZVCPKG_DIR "${VCPKG_INSTALLED_DIR}/${VCPKG_TRIPLET}")
endif()
add_subdirectory(extern/cesium-native)

# Don't build the cesium-native tests by default.
set_target_properties(cesium-native-tests PROPERTIES EXCLUDE_FROM_ALL 1 EXCLUDE_FROM_DEFAULT_BUILD 1)

if (CESIUM_UNITY_PROFILER AND NOT CESIUM_TRACING_ENABLED)
  # Unity's native plugin API headers (IUnityInterface.h, IUnityProfiler.h) ship
  # with every Unity Editor, in its PluginAPI folder. The Editor and Build~ pass
  # their own; otherwise ask the Unity CLI for the installed Editors.
  include("${CMAKE_CURRENT_SOURCE_DIR}/FindUnityPluginAPI.cmake")

  # The bridge to Unity's profiler. CesiumUtility links it because the
  # CESIUM_TRACE macros in every cesium-native library refer to it.
  add_library(CesiumUnityProfiler STATIC src/UnityProfiler/UnityProfiler.cpp src/UnityProfiler/UnityProfiler.h src/UnityProfiler/CesiumUnityTracing.h)
  target_include_directories(CesiumUnityProfiler PUBLIC src/UnityProfiler)
  target_include_directories(CesiumUnityProfiler SYSTEM PRIVATE "${UNITY_PLUGIN_API_DIR}")
  set_target_properties(CesiumUnityProfiler PROPERTIES CXX_STANDARD 20 CXX_STANDARD_REQUIRED YES CXX_EXTENSIONS NO)
  if (CMAKE_SYSTEM_NAME MATCHES "^(iOS|visionOS|Emscripten)$")
    target_compile_definitions(CesiumUnityProfiler PRIVATE CESIUM_FOR_UNITY_STATIC_PLUGIN=1)
  endif()
  if (CMAKE_SYSTEM_NAME MATCHES "^(iOS|visionOS)$")
    target_compile_definitions(CesiumUnityProfiler PRIVATE CESIUM_FOR_UNITY_REGISTER_PLUGIN=1)
  endif()
  target_link_libraries(CesiumUtility PUBLIC CesiumUnityProfiler)
endif()

# Enum flags is a header-only library without a CMakeLists.txt
file(GLOB ENUM_FLAGS_HEADERS ${CMAKE_CURRENT_LIST_DIR}/extern/enum-flags/include/*.hpp)
add_library(enum-flags INTERFACE ${ENUM_FLAGS_HEADERS})

get_filename_component(toolchainFile "${CMAKE_TOOLCHAIN_FILE}" NAME)
if(toolchainFile STREQUAL "Emscripten.cmake")
    set(CESIUM_TARGET_WASM ON)
    list(APPEND CMAKE_CXX_STANDARD_INCLUDE_DIRECTORIES "${REINTEROP_SNAPSHOT}/include")
endif()

file(GLOB_RECURSE CESIUMFORUNITYNATIVE_SOURCES CONFIGURE_DEPENDS src/Runtime/*.cpp ${REINTEROP_SNAPSHOT}/src/*.cpp)
file(GLOB_RECURSE CESIUMFORUNITYNATIVE_HEADERS CONFIGURE_DEPENDS src/Runtime/*.h ${REINTEROP_SNAPSHOT}/src/*.h)

if (CMAKE_SYSTEM_NAME MATCHES "^(iOS|visionOS)$" OR CESIUM_TARGET_WASM)
    add_library(CesiumForUnityNative STATIC)
else()
    add_library(CesiumForUnityNative SHARED)
endif()

reinterop_guard_publication(CesiumForUnityNative "${REINTEROP_SNAPSHOT_GENERATION}")

if (TARGET CesiumUnityProfiler)
  target_link_libraries(CesiumForUnityNative PRIVATE CesiumUnityProfiler)
elseif (CMAKE_SYSTEM_NAME MATCHES "^(iOS|visionOS)$")
  # NativePluginRegistration.cs calls this only in Development players, but a
  # Development player can use a library built without the profiler.
  target_sources(CesiumForUnityNative PRIVATE src/UnityProfiler/RegisterUnityPluginStub.cpp)
endif()

# Opt in to a Profiler marker for every call the generated Reinterop code makes
# into C#. Only the plugin's own sources change, so cesium-native isn't rebuilt.
option(CESIUM_UNITY_TRACE_INTEROP "Add a Unity Profiler marker to every call into C# (needs CESIUM_UNITY_PROFILER)" OFF)
if (CESIUM_UNITY_TRACE_INTEROP AND TARGET CesiumUnityProfiler)
  target_compile_definitions(CesiumForUnityNative PRIVATE CESIUM_UNITY_TRACE_INTEROP=1)
endif()

target_sources(
  CesiumForUnityNative
    PRIVATE
        ${CESIUMFORUNITYNATIVE_SOURCES}
        ${CESIUMFORUNITYNATIVE_HEADERS}
)

target_include_directories(
  CesiumForUnityNative
    PRIVATE
        src/Runtime
        ${REINTEROP_SNAPSHOT}/src
        ${REINTEROP_SNAPSHOT}/include
        # tidy-html5 doesn't use target_include_directories, so add it manually
        extern/tidy-html5/include
        # same with enum-flags
        extern/enum-flags/include)

target_link_libraries(
  CesiumForUnityNative
    PUBLIC
      Cesium3DTilesSelection
      CesiumAsync
      CesiumIonClient
      CesiumVectorOverlays
    PRIVATE
      tidy-static
      enum-flags
      swl-variant
)

# cpp-httplib, as of v0.26.0, seems to be missing a required dependency on CoreServices on macOS, so add it here.
if (${CMAKE_SYSTEM_NAME} STREQUAL "Darwin")
  target_link_libraries(
    CesiumForUnityNative
    PRIVATE
      "-framework CoreServices"
  )
endif()

set_target_properties(
  CesiumForUnityNative
    PROPERTIES
        CXX_STANDARD 20
        CXX_STANDARD_REQUIRED YES
        CXX_EXTENSIONS NO
)

if (MSVC)
  target_compile_options(
    CesiumForUnityNative
    PRIVATE
      /bigobj
  )
endif()

# Android 15+ devices may use 16 KB memory pages. Support them by aligning
# ELF segments to 16 KB. NDK r28+ does this by default; for older NDK versions
# we add the linker flags explicitly.
if (${CMAKE_SYSTEM_NAME} STREQUAL "Android")
  target_link_options(
    CesiumForUnityNative
    PRIVATE
      "-Wl,-z,max-page-size=16384"
      "-Wl,-z,common-page-size=16384"
  )
endif()

target_compile_definitions(
  CesiumForUnityNative
  PUBLIC
    TIDY_STATIC
    SWL_VARIANT_NO_CONSTEXPR_EMPLACE
)

if(NOT EDITOR)
  # Static players are linked by Unity. Only opt into bitcode archives when
  # the downstream linker and archive tools have also been verified.
  get_target_property(plugin_type CesiumForUnityNative TYPE)
  option(CESIUM_STATIC_PLAYER_IPO "Unity's final linker accepts IPO archives" OFF)
  if(plugin_type STREQUAL "SHARED_LIBRARY" OR CESIUM_STATIC_PLAYER_IPO)
    include(CheckIPOSupported)
    check_ipo_supported(RESULT has_ipo OUTPUT ipo_error LANGUAGES CXX)
    if(has_ipo)
      set_target_properties(CesiumForUnityNative PROPERTIES
        INTERPROCEDURAL_OPTIMIZATION_RELEASE TRUE
        INTERPROCEDURAL_OPTIMIZATION_MINSIZEREL TRUE)
    else()
      message(STATUS "Skipping player IPO: ${ipo_error}")
    endif()
  endif()

  set(final "$<OR:$<CONFIG:Release>,$<CONFIG:MinSizeRel>>")
  if(MSVC)
    target_compile_options(CesiumForUnityNative PRIVATE "$<${final}:/Gy;/Gw>")
    target_link_options(CesiumForUnityNative PRIVATE "$<${final}:/OPT:REF;/OPT:ICF>")
    install(FILES $<TARGET_PDB_FILE:CesiumForUnityNative> DESTINATION symbols
            CONFIGURATIONS RelWithDebInfo Debug OPTIONAL)
  elseif(APPLE)
    target_link_options(CesiumForUnityNative PRIVATE "$<${final}:-Wl,-dead_strip>")
    if(plugin_type STREQUAL "SHARED_LIBRARY")
      # Relink, and so rerun the script, when the script changes.
      set_property(TARGET CesiumForUnityNative APPEND PROPERTY
        LINK_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/ApplePlayerSymbols.cmake")
      add_custom_command(TARGET CesiumForUnityNative POST_BUILD
        COMMAND "${CMAKE_COMMAND}" "-Dprofile=$<CONFIG>"
                "-Dplugin=$<TARGET_FILE:CesiumForUnityNative>"
                -P "${CMAKE_CURRENT_SOURCE_DIR}/ApplePlayerSymbols.cmake"
        VERBATIM)
    endif()
  elseif(NOT CESIUM_TARGET_WASM)
    target_compile_options(CesiumForUnityNative PRIVATE
      "$<${final}:-ffunction-sections;-fdata-sections>")
    target_link_options(CesiumForUnityNative PRIVATE "$<${final}:-Wl,--gc-sections;-Wl,-s>")
  endif()
endif()

install(FILES $<TARGET_FILE:CesiumForUnityNative> DESTINATION ".")

if (EDITOR)
  # If we're building for the Unity Editor, set a #define accordingly.
  target_compile_definitions(CesiumForUnityNative PRIVATE UNITY_EDITOR)

  file(GLOB_RECURSE CESIUMFORUNITYNATIVEEDITOR_SOURCES CONFIGURE_DEPENDS src/Editor/*.cpp)
  file(GLOB_RECURSE CESIUMFORUNITYNATIVEEDITOR_HEADERS CONFIGURE_DEPENDS src/Editor/*.h)

  target_sources(
      CesiumForUnityNative
      PRIVATE
          ${CESIUMFORUNITYNATIVEEDITOR_SOURCES}
          ${CESIUMFORUNITYNATIVEEDITOR_HEADERS}
  )

  target_include_directories(
      CesiumForUnityNative
      PRIVATE
          src/Editor
  )
endif()

set(LIB_INSTALL_DIR ${CMAKE_INSTALL_LIBDIR})

# Install the additional static libraries needed at player link time.
if (CMAKE_SYSTEM_NAME MATCHES "^(iOS|visionOS|Emscripten)$")
  # The pinned Cesium Native install rules omit MinSizeRel. Only include
  # production libraries, excluding the tests and third-party subdirectories.
  get_property(native_dirs DIRECTORY extern/cesium-native PROPERTY SUBDIRECTORIES)
  foreach(dir IN LISTS native_dirs)
    get_filename_component(lib "${dir}" NAME)
    if(lib MATCHES "^Cesium" AND TARGET "${lib}" AND NOT lib STREQUAL "CesiumNativeTests")
      install(TARGETS "${lib}" CONFIGURATIONS MinSizeRel ARCHIVE DESTINATION lib)
    endif()
  endforeach()
  install(TARGETS tidy-static)
  if (TARGET CesiumUnityProfiler)
    install(TARGETS CesiumUnityProfiler ARCHIVE DESTINATION lib)
  endif()
  set_target_properties(tidy-static PROPERTIES EXCLUDE_FROM_ALL 0 EXCLUDE_FROM_DEFAULT_BUILD 0)
endif()

option(CESIUM_UNITY_TESTS "Build native bridge regression tests" OFF)
if(CESIUM_UNITY_TESTS OR (CESIUM_TARGET_WASM AND "$ENV{CESIUM_WEB_SMOKE}" STREQUAL "1"))
  enable_testing()
  add_executable(TestWeb tests/Web.cpp src/Runtime/UnityEmscriptenAssetAccessor.cpp)
  target_compile_features(TestWeb PRIVATE cxx_std_20)
  target_include_directories(TestWeb PRIVATE src/Runtime extern/cesium-native/CesiumNativeTests/include)
  target_compile_definitions(TestWeb PRIVATE CESIUM_TEST_WEB_ACCESSOR)
  target_link_libraries(TestWeb PRIVATE CesiumVectorData)
  if(CESIUM_TARGET_WASM)
    # Unlike the player, the Node test must exit after main returns.
    target_link_options(TestWeb PRIVATE -sEXIT_RUNTIME=1)
  endif()
  add_test(NAME BufferedWebUploadAndRequest COMMAND TestWeb)
  set_tests_properties(BufferedWebUploadAndRequest PROPERTIES TIMEOUT 10)
  if(CESIUM_TARGET_WASM AND "$ENV{CESIUM_WEB_SMOKE}" STREQUAL "1")
    add_custom_target(CheckWeb ALL
      COMMAND "${CMAKE_CTEST_COMMAND}" --output-on-failure -R "^BufferedWebUploadAndRequest$" --no-tests=error
      DEPENDS TestWeb VERBATIM)
  endif()
endif()

if(CESIUM_UNITY_TESTS)
  add_test(NAME ReinteropIncrementalPublication
    COMMAND "${CMAKE_COMMAND}" -P "${CMAKE_CURRENT_SOURCE_DIR}/tests/TestPublication.cmake")
  add_executable(TestWorker tests/Worker.cpp)
  target_compile_features(TestWorker PRIVATE cxx_std_20)
  target_include_directories(TestWorker PRIVATE src/Runtime extern/cesium-native/CesiumNativeTests/include)
  target_link_libraries(TestWorker PRIVATE CesiumAsync)
  add_test(NAME WorkerCleanup COMMAND TestWorker)
  set_tests_properties(WorkerCleanup PROPERTIES TIMEOUT 10)
  add_executable(TestToken tests/Token.cpp)
  target_compile_features(TestToken PRIVATE cxx_std_20)
  target_include_directories(TestToken PRIVATE src/Editor extern/cesium-native/CesiumNativeTests/include)
  target_link_libraries(TestToken PRIVATE CesiumIonClient)
  add_test(NAME TokenAuthorization COMMAND TestToken)
  add_executable(TestGeoJson tests/GeoJson.cpp)
  target_compile_features(TestGeoJson PRIVATE cxx_std_20)
  target_include_directories(TestGeoJson PRIVATE src/Runtime extern/cesium-native/CesiumNativeTests/include)
  target_link_libraries(TestGeoJson PRIVATE CesiumVectorData)
  add_test(NAME GeoJsonCompletion COMMAND TestGeoJson)
  set_tests_properties(GeoJsonCompletion PROPERTIES TIMEOUT 10)
  # Also replays a CESIUM_CACHE_TRACE trace: TestTieredCache --replay TRACE.csv
  add_executable(TestTieredCache tests/TieredCache.cpp)
  target_compile_features(TestTieredCache PRIVATE cxx_std_20)
  target_include_directories(TestTieredCache PRIVATE src/Runtime)
  target_link_libraries(TestTieredCache PRIVATE CesiumAsync)
  add_test(NAME TieredCache COMMAND TestTieredCache)
  set_tests_properties(TieredCache PROPERTIES TIMEOUT 30)
endif()

option(CESIUM_SHARED_METAL_TEXTURES "Prototype shared Metal texture uploads" OFF)
if(APPLE AND CESIUM_SHARED_METAL_TEXTURES AND CMAKE_OSX_ARCHITECTURES STREQUAL "arm64")
  enable_language(OBJCXX)
  target_sources(CesiumForUnityNative PRIVATE src/Runtime/SharedMetalTexture.mm)
  set_source_files_properties(src/Runtime/SharedMetalTexture.mm PROPERTIES COMPILE_OPTIONS "-fobjc-arc")
  set_target_properties(CesiumForUnityNative PROPERTIES OBJCXX_STANDARD 20 OBJCXX_STANDARD_REQUIRED YES)
  target_compile_definitions(CesiumForUnityNative PRIVATE CESIUM_SHARED_METAL_TEXTURES)
  target_link_libraries(CesiumForUnityNative PRIVATE "-framework Metal" "-framework Foundation")
endif()

option(CESIUM_PROFILE_UPLOADS "Log mesh, texture and tile main-thread CPU timings" OFF)
if(CESIUM_PROFILE_UPLOADS)
  target_compile_definitions(CesiumForUnityNative PRIVATE CESIUM_PROFILE_UPLOADS)
endif()
