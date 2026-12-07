#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
MACOS_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
REPO_ROOT="$(cd "$MACOS_DIR/.." && pwd)"
SRC_DIR="$MACOS_DIR/src"
DIST_DIR="$REPO_ROOT/dist-macos"
APP_BUNDLE="$DIST_DIR/CampusNetwork.app"

rm -rf "$DIST_DIR"
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"

SOURCES=(
  "$SRC_DIR/PortalClient.swift"
  "$SRC_DIR/Storage.swift"
  "$SRC_DIR/AppUpdater.swift"
  "$SRC_DIR/AppModel.swift"
  "$SRC_DIR/MainView.swift"
  "$SRC_DIR/AppDelegate.swift"
  "$SRC_DIR/main.swift"
)

FRAMEWORKS=(
  -framework AppKit
  -framework SwiftUI
  -framework Foundation
  -framework Security
  -framework Network
  -framework CryptoKit
  -framework Combine
)

echo "Building arm64 slice..."
swiftc -O -target arm64-apple-macosx13.0 "${SOURCES[@]}" "${FRAMEWORKS[@]}" -o "$DIST_DIR/CampusNetwork-arm64"

echo "Building x86_64 slice..."
swiftc -O -target x86_64-apple-macosx13.0 "${SOURCES[@]}" "${FRAMEWORKS[@]}" -o "$DIST_DIR/CampusNetwork-x86_64"

echo "Creating Universal binary..."
lipo -create "$DIST_DIR/CampusNetwork-arm64" "$DIST_DIR/CampusNetwork-x86_64" -output "$APP_BUNDLE/Contents/MacOS/CampusNetwork"
chmod +x "$APP_BUNDLE/Contents/MacOS/CampusNetwork"
rm -f "$DIST_DIR/CampusNetwork-arm64" "$DIST_DIR/CampusNetwork-x86_64"

echo "Copying Info.plist and generating AppIcon.icns..."
cp "$MACOS_DIR/Info.plist" "$APP_BUNDLE/Contents/Info.plist"
ICONSET_DIR="$DIST_DIR/AppIcon.iconset"
swift "$SCRIPT_DIR/make-icns.swift" "$ICONSET_DIR"
iconutil -c icns "$ICONSET_DIR" -o "$APP_BUNDLE/Contents/Resources/AppIcon.icns"
rm -rf "$ICONSET_DIR"

echo "Ad-hoc signing app bundle..."
codesign --force --deep --sign - "$APP_BUNDLE"

echo "Packaging ZIP..."
(cd "$DIST_DIR" && ditto -c -k --sequesterRsrc --keepParent "CampusNetwork.app" "CampusNetwork-macOS.zip")

echo "Packaging DMG..."
DMG_STAGING="$DIST_DIR/dmg-staging"
mkdir -p "$DMG_STAGING"
cp -R "$APP_BUNDLE" "$DMG_STAGING/"
ln -s /Applications "$DMG_STAGING/Applications"
hdiutil create -volname "AHU CampusNetwork" -srcfolder "$DMG_STAGING" -ov -format UDZO "$DIST_DIR/CampusNetwork-macOS.dmg"
rm -rf "$DMG_STAGING"

echo "Done! Outputs in $DIST_DIR:"
ls -lh "$DIST_DIR"
