#!/usr/bin/env bash
# Clones libCacheSim at a pinned commit into _deps/ and builds it.
# Needs: cmake, ninja, pkg-config, glib, argp-standalone, zstd
#   brew install cmake ninja pkgconf glib argp-standalone zstd
set -euo pipefail

COMMIT=7f5efb5930ddb339cb72cc51ec31687b5ad172b2
HERE="$(cd "$(dirname "$0")" && pwd)"
SRC="$HERE/_deps/libCacheSim"

if [ ! -d "$SRC/.git" ]; then
  git clone https://github.com/1a1a11a/libCacheSim.git "$SRC"
fi
git -C "$SRC" fetch --depth 1 origin "$COMMIT"
git -C "$SRC" checkout --quiet "$COMMIT"

cmake -S "$SRC" -B "$SRC/_build" -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DENABLE_TESTS=OFF \
  -DUSE_HUGEPAGE=OFF
ninja -C "$SRC/_build"

echo "libCacheSim built at $SRC/_build"
