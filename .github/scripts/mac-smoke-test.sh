#!/usr/bin/env bash

# Checks the disk image <dmg> as a user would install it: copies the app out of it, checks its signature, and that it
# starts and keeps running (a native library it can't load, or a bad signature, ends it at once). Saves a picture of the
# screen in <screenshot>, to look at: nothing checks what the window shows, or converts a song.
#
# Usage: mac-smoke-test.sh <dmg> <screenshot>

set -euo pipefail

dmg=$1
screenshot=$2

temp=$(mktemp -d)

hdiutil attach "$dmg" -nobrowse -readonly -mountpoint "$temp/mount"

[ "$(readlink "$temp/mount/Applications")" = "/Applications" ] || { echo "::error::No Applications shortcut"; exit 1; }

ditto "$temp/mount/ChartConverter.app" "$temp/ChartConverter.app"

hdiutil detach "$temp/mount" || echo "::warning::Couldn't detach the disk image"

app="$temp/ChartConverter.app"

codesign --verify --deep --strict --verbose=2 "$app"

# Finder starts apps in /
cd /

"$app/Contents/MacOS/ChartConverter" > "$temp/output.txt" 2>&1 &
pid=$!

sleep 20

if ! kill -0 $pid 2> /dev/null; then
  status=0
  wait $pid || status=$?

  cat "$temp/output.txt"
  echo "::error::ChartConverter ended by itself (exit $status)"
  exit 1
fi

screencapture -x "$screenshot" || echo "::warning::Couldn't take a screenshot"

kill $pid
wait $pid 2> /dev/null || true

cat "$temp/output.txt"
echo "::notice::ChartConverter started and kept running"
