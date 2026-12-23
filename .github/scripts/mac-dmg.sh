#!/usr/bin/env bash

# Publishes ChartConverter for macOS and makes its disk image: ChartConverter.app, and a shortcut to Applications to drag
# it to. The app is self-contained (no .NET install needed), as a single file: a folder of .NET libraries in
# Contents/MacOS would have to be signed one by one.
#
# It's signed ad hoc: that seals it, so that macOS doesn't call the download damaged, but isn't a Developer ID, so macOS
# still asks the user to approve it the first time.
#
# Usage: mac-dmg.sh <rid> <version> <dmg>      (rid: osx-arm64 or osx-x64)

set -euo pipefail

rid=$1
version=$2
dmg=$3

root=$(mktemp -d)
app="$root/ChartConverter.app"
code="$app/Contents/MacOS"
resources="$app/Contents/Resources"

mkdir -p "$code" "$resources"

dotnet publish ChartConverter/ChartConverter.csproj -c Release -r "$rid" --self-contained true -o "$code" \
  -p:PublishSingleFile=true -p:DebugType=None -p:Version="$version" -p:ContinuousIntegrationBuild=true

# BnkExtractor's Windows libraries, which it copies on every platform
rm -f "$code/ogg.dll" "$code/vorbis.dll"

cp LICENSE ChartConverter/Icon.icns "$resources/"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleIdentifier</key>
	<string>org.nostatic.chartconverter</string>
	<key>CFBundleName</key>
	<string>ChartConverter</string>
	<key>CFBundleDisplayName</key>
	<string>ChartConverter</string>
	<key>CFBundleExecutable</key>
	<string>ChartConverter</string>
	<key>CFBundleIconFile</key>
	<string>Icon</string>
	<key>CFBundlePackageType</key>
	<string>APPL</string>
	<key>CFBundleInfoDictionaryVersion</key>
	<string>6.0</string>
	<key>CFBundleShortVersionString</key>
	<string>$version</string>
	<key>CFBundleVersion</key>
	<string>$version</string>
	<key>LSApplicationCategoryType</key>
	<string>public.app-category.music</string>
	<key>NSHighResolutionCapable</key>
	<true/>
</dict>
</plist>
PLIST

plutil -lint "$app/Contents/Info.plist"

echo "In the app:"
ls -l "$code"

# Only programs and native libraries belong in Contents/MacOS: anything else breaks the signature
for file in "$code"/*; do
  file -b "$file" | grep -q '^Mach-O' || { echo "::error::Not a program or library: $file"; exit 1; }
done

# From the inside out: the libraries, then the app itself (with its program)
for file in "$code"/*.dylib; do
  codesign --force --sign - "$file"
done

codesign --force --sign - "$app"
codesign --verify --deep --strict --verbose=2 "$app"

ln -s /Applications "$root/Applications"

mkdir -p "$(dirname "$dmg")"

# hdiutil sometimes fails with "Resource busy" on build servers: try again
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "ChartConverter" -srcfolder "$root" -fs HFS+ -format UDZO -ov "$dmg"; then
    ls -l "$dmg"
    exit 0
  fi

  echo "hdiutil failed (attempt $attempt)"
  sleep 5
done

echo "::error::Couldn't make $dmg"
exit 1
