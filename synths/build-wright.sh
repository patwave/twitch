#!/bin/bash
# Compile des instruments de Wright Instruments, chacun seul dans son plugin, et les installe dans les plugins de l'utilisateur (macOS).
#   synths/build-wright.sh [instrument…]     sans nom : tous ; environ 2 min la première fois, puis 10 à 30 s par instrument
#   VST3_DIR=<dossier>                       par défaut ~/Library/Audio/Plug-Ins/VST3
set -euo pipefail
HERE="$(cd "$(dirname "$0")/wright" && pwd)"
DEST="${VST3_DIR:-$HOME/Library/Audio/Plug-Ins/VST3}"
[ $# -gt 0 ] || set -- pipewright ensemblewright wheelwright hammerwright analogwright beatwright drumwright circuitdrums
cd "$HERE"
./fetch.sh
VERSION="$(sed -n 's/^version = "\(.*\)"/\1/p' Cargo.toml | head -1)"
mkdir -p "$DEST"
cargo build --release --locked --bin wright-sounds
for NAME in "$@"; do
  cargo build --release --locked --lib --features "$NAME"
  BUNDLE="$HERE/target/$NAME.vst3"
  rm -rf "$BUNDLE"
  mkdir -p "$BUNDLE/Contents/MacOS"
  cp target/release/libwright.dylib "$BUNDLE/Contents/MacOS/$NAME"
  printf 'BNDL????' > "$BUNDLE/Contents/PkgInfo"
  cat > "$BUNDLE/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>$NAME</string>
  <key>CFBundleIdentifier</key><string>io.github.diellirexhaj.wright.$NAME.vst3</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>CFBundleName</key><string>$NAME</string>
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
  rm -rf "$DEST/$NAME.vst3"
  cp -R "$BUNDLE" "$DEST/"
  echo "installed: $DEST/$NAME.vst3"
done
