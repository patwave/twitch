#!/bin/bash
# Compile l'orgue Pipewright seul et l'installe dans les plugins de l'utilisateur (macOS) : environ 2 min la première fois.
#   synths/build-organ.sh [dossier des VST3]     par défaut ~/Library/Audio/Plug-Ins/VST3
set -euo pipefail
HERE="$(cd "$(dirname "$0")/pipewright" && pwd)"
DEST="${1:-$HOME/Library/Audio/Plug-Ins/VST3}"
cd "$HERE"
cargo build --release --locked
VERSION="$(sed -n 's/^version = "\(.*\)"/\1/p' Cargo.toml | head -1)"
BUNDLE="$HERE/target/pipewright.vst3"
rm -rf "$BUNDLE"
mkdir -p "$BUNDLE/Contents/MacOS"
cp target/release/libpipewright.dylib "$BUNDLE/Contents/MacOS/pipewright"
printf 'BNDL????' > "$BUNDLE/Contents/PkgInfo"
cat > "$BUNDLE/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>pipewright</string>
  <key>CFBundleIdentifier</key><string>io.github.diellirexhaj.wright.pipewright.vst3</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>CFBundleName</key><string>pipewright</string>
  <key>CFBundlePackageType</key><string>BNDL</string>
  <key>CFBundleSignature</key><string>????</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
codesign --force --sign - "$BUNDLE"
mkdir -p "$DEST"
rm -rf "$DEST/pipewright.vst3"
cp -R "$BUNDLE" "$DEST/"
echo "installed: $DEST/pipewright.vst3"
