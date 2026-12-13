#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
out=$(mktemp -d)
trap 'rm -f "$out/test"; rmdir "$out"' EXIT
for test in tests/Test*.cpp; do
  echo "$test"
  "${CXX:-c++}" -std=c++20 -DNDEBUG -O2 -Isrc/Runtime -Isrc/Editor \
    -Iextern/cesium-native/CesiumImage/include "$@" "$test" -o "$out/test"
  "$out/test"
done
