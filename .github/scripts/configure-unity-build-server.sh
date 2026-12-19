#!/usr/bin/env bash
# Points Unity at a Unity Build Server (floating license server).
#
# UNITY_SERVICES_CONFIG holds the services-config.json that the licensing
# server generates for its clients. This writes it where Unity looks for it on
# the current OS, then checks that the server answers before any Unity step
# needs a seat. Unity takes a floating seat when it starts and returns it when
# it exits.
set -euo pipefail

if [ -z "${UNITY_SERVICES_CONFIG:-}" ]; then
  echo "::error::UNITY_SERVICES_CONFIG is empty."
  exit 1
fi

case "$(uname -s)" in
  Darwin) dir="/Library/Application Support/Unity/config"; sudo=sudo ;;
  Linux) dir=/usr/share/unity3d/config; sudo=sudo ;;
  MINGW* | MSYS* | CYGWIN*) dir="$(cygpath -u "$PROGRAMDATA")/Unity/config"; sudo= ;;
  *) echo "::error::Unsupported OS $(uname -s)"; exit 1 ;;
esac

base_url=$(printf '%s' "$UNITY_SERVICES_CONFIG" | jq -er .licensingServiceBaseUrl) || {
  echo "::error::UNITY_SERVICES_CONFIG is not JSON with a licensingServiceBaseUrl."
  exit 1
}

$sudo mkdir -p "$dir"
printf '%s' "$UNITY_SERVICES_CONFIG" | $sudo tee "$dir/services-config.json" >/dev/null
echo "Wrote $dir/services-config.json for $base_url"

# The same status endpoint the CesiumGS setup checks through its tunnel.
for attempt in 1 2 3; do
  if curl -fsS --max-time 20 "${base_url%/}/v1/admin/status"; then
    echo
    exit 0
  fi
  sleep $((attempt * 5))
done
echo "::error::The Unity Build Server at $base_url did not answer. GitHub-hosted runners must be able to reach it."
exit 1
