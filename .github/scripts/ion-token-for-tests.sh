#!/usr/bin/env bash
# Chooses the Cesium ion token for the tests and exports it as
# CESIUM_ION_TOKEN_FOR_TESTS for the rest of the job.
#
# The CESIUM_ION_TOKEN_FOR_TESTS secret is used when it is set. Otherwise, as
# in a fork without that secret, this uses the default token from the latest
# CesiumJS release. Cesium replaces that token with every monthly release and
# deletes old ones a few months later, so it is read on every run rather than
# stored.
#
# Usage: ion-token-for-tests.sh <asset ID>...
#   The ion assets the tests use; each must be reachable with the token.
# Environment:
#   ION_TOKEN_SECRET  The CESIUM_ION_TOKEN_FOR_TESTS secret, possibly empty.
#   GH_TOKEN          Optional; avoids GitHub API rate limits.
set -euo pipefail

if [ -n "${ION_TOKEN_SECRET:-}" ]; then
  token=$ION_TOKEN_SECRET
  source="the CESIUM_ION_TOKEN_FOR_TESTS secret"
else
  auth=()
  if [ -n "${GH_TOKEN:-}" ]; then auth=(-H "Authorization: Bearer $GH_TOKEN"); fi
  tag=$(curl -fsSL ${auth[@]+"${auth[@]}"} https://api.github.com/repos/CesiumGS/cesium/releases/latest | jq -er .tag_name)
  token=$(curl -fsSL "https://raw.githubusercontent.com/CesiumGS/cesium/$tag/packages/engine/Source/Core/Ion.js" |
    tr -d '\n' | sed -nE 's/.*const defaultAccessToken *= *"([^"]+)".*/\1/p')
  if [ -z "$token" ]; then
    echo "::error::Could not find the default ion token in CesiumJS $tag's Ion.js."
    exit 1
  fi
  source="the default token of CesiumJS $tag"
fi
echo "::add-mask::$token"
echo "Using $source."

unreachable=()
for asset in "$@"; do
  status=$(curl -s -o /dev/null -w '%{http_code}' --max-time 20 \
    -H "Authorization: Bearer $token" "https://api.cesium.com/v1/assets/$asset/endpoint")
  if [ "$status" != 200 ]; then unreachable+=("$asset (HTTP $status)"); fi
done

if [ ${#unreachable[@]} -gt 0 ]; then
  message="These ion assets are unreachable with $source: ${unreachable[*]}. Tests that use them will fail."
  if [ -n "${ION_TOKEN_SECRET:-}" ]; then
    echo "::warning::$message"
  else
    echo "::error::$message Cesium may have deleted this default token; the next CesiumJS release will have a new one."
    exit 1
  fi
fi

echo "CESIUM_ION_TOKEN_FOR_TESTS=$token" >> "$GITHUB_ENV"
