cmake_minimum_required(VERSION 3.20)
project(cesium-cache-sim LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

set(LIBCACHESIM_SRC "${CMAKE_CURRENT_LIST_DIR}/_deps/libCacheSim"
    CACHE PATH "libCacheSim source tree (built by fetch-libcachesim.sh)")
set(LIBCACHESIM_BUILD "${LIBCACHESIM_SRC}/_build"
    CACHE PATH "libCacheSim build tree")

find_library(LIBCACHESIM_LIB
  NAMES libCacheSim_shared
  PATHS "${LIBCACHESIM_BUILD}"
  NO_DEFAULT_PATH
  REQUIRED)

find_package(PkgConfig REQUIRED)
pkg_check_modules(GLIB REQUIRED glib-2.0)

add_executable(tilesim src/tilesim.cpp)
target_include_directories(tilesim PRIVATE
  "${LIBCACHESIM_BUILD}/libCacheSim/include"
  "${LIBCACHESIM_SRC}/libCacheSim/include"
  ${GLIB_INCLUDE_DIRS})
target_link_libraries(tilesim PRIVATE "${LIBCACHESIM_LIB}" ${GLIB_LINK_LIBRARIES})
set_target_properties(tilesim PROPERTIES BUILD_RPATH "${LIBCACHESIM_BUILD}")
