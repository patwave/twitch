#!/bin/sh
# Recompile l'app macOS et son zip à partir de lancer-obs-mac.applescript.
cd "$(dirname "$0")" || exit 1
APP="Lancer OBS Face Props.app"
rm -rf "$APP" lancer-obs-mac.zip
osacompile -o "$APP" lancer-obs-mac.applescript
ditto -c -k --keepParent "$APP" lancer-obs-mac.zip
rm -rf "$APP"
echo "→ launchers/lancer-obs-mac.zip"
