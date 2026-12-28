#!/bin/bash
# Compile un synthé pour le serveur, Linux arm64, dans Docker : environ 3 min sur un Mac.
#   server/build-synth.sh moog|wurlitzer [dossier de travail]     → server/vst3/<plugin>.vst3 (hors du dépôt)
# Moog : CA-72 (Idle Foundry, GPL 3) ; Wurlitzer : OpenWurli (hal0zer0, GPL 3).
# Sources non modifiées, à la version installée sur le Mac : les presets de la banque sont faits pour elle.
set -euo pipefail
case "${1:-}" in
    moog) URL=https://github.com/idlefoundry/ca-72 VERSION=v0.3.2 PACKAGE=ca72-plugin PLUGIN=CA-72 ;;
    wurlitzer) URL=https://github.com/hal0zer0/openwurli VERSION=v0.10.0 PACKAGE=openwurli PLUGIN=openwurli ;;
    *) echo "usage: server/build-synth.sh moog|wurlitzer [work folder]" >&2; exit 2 ;;
esac
HERE="$(cd "$(dirname "$0")" && pwd)"
WORK="${2:-$(mktemp -d)}"
[ -d "$WORK/src" ] || git clone --depth 1 --branch "$VERSION" "$URL" "$WORK/src"
docker run --rm --platform linux/arm64 -e PACKAGE="$PACKAGE" -e PLUGIN="$PLUGIN" -v "$WORK:/w" rust:1.97.1-bookworm bash -c '
    set -e
    apt-get update -qq
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends git pkg-config python3 cmake clang \
        libasound2-dev libjack-jackd2-dev libgl-dev libx11-dev libx11-xcb-dev libxcb1-dev libxcb-dri2-0-dev libxcb-icccm4-dev \
        libxcb-ewmh-dev libxcb-keysyms1-dev libxcursor-dev libxkbcommon-dev libxkbcommon-x11-dev libfontconfig-dev \
        libdbus-1-dev libudev-dev >/dev/null
    cd /w/src && CARGO_TARGET_DIR=/w/target cargo xtask bundle "$PACKAGE" --release
    strip --strip-debug "/w/target/bundled/$PLUGIN.vst3/Contents/aarch64-linux/$PLUGIN.so"'
mkdir -p "$HERE/vst3"
rm -rf "$HERE/vst3/$PLUGIN.vst3"
cp -R "$WORK/target/bundled/$PLUGIN.vst3" "$HERE/vst3/"
echo "built: $HERE/vst3/$PLUGIN.vst3"
