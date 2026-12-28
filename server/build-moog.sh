#!/bin/bash
# Compile le Moog (CA-72, Idle Foundry, GPL 3) pour le serveur, Linux arm64, dans Docker : environ 3 min sur un Mac.
#   server/build-moog.sh [dossier de travail]     → server/vst3/CA-72.vst3 (hors du dépôt)
# Sources non modifiées, à la version installée sur le Mac : les presets de la banque sont faits pour elle.
set -euo pipefail
VERSION=v0.3.2
HERE="$(cd "$(dirname "$0")" && pwd)"
WORK="${1:-$(mktemp -d)}"
[ -d "$WORK/src" ] || git clone --depth 1 --branch "$VERSION" https://github.com/idlefoundry/ca-72 "$WORK/src"
docker run --rm --platform linux/arm64 -v "$WORK:/w" rust:1.97.1-bookworm bash -c '
    set -e
    apt-get update -qq
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends git pkg-config python3 cmake clang \
        libasound2-dev libjack-jackd2-dev libgl-dev libx11-dev libx11-xcb-dev libxcb1-dev libxcb-dri2-0-dev libxcb-icccm4-dev \
        libxcb-ewmh-dev libxcb-keysyms1-dev libxcursor-dev libxkbcommon-dev libxkbcommon-x11-dev libfontconfig-dev \
        libdbus-1-dev libudev-dev >/dev/null
    cd /w/src && CARGO_TARGET_DIR=/w/target cargo xtask bundle ca72-plugin --release
    strip --strip-debug /w/target/bundled/CA-72.vst3/Contents/aarch64-linux/CA-72.so'
mkdir -p "$HERE/vst3"
rm -rf "$HERE/vst3/CA-72.vst3"
cp -R "$WORK/target/bundled/CA-72.vst3" "$HERE/vst3/"
echo "built: $HERE/vst3/CA-72.vst3"
