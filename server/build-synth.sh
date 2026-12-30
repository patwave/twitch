#!/bin/bash
# Compile un synthé pour le serveur, Linux arm64, dans Docker : environ 3 min sur un Mac.
#   server/build-synth.sh moog|wurlitzer|wright [dossier de travail]     → server/vst3/<plugin>.vst3 (hors du dépôt)
# Moog : CA-72 (Idle Foundry, GPL 3) ; Wurlitzer : OpenWurli (hal0zer0, GPL 3).
# wright : les instruments de Wright Instruments (MIT) décrits dans synths/wright, un plugin chacun.
# Sources non modifiées (sauf celles de wright, synths/wright/*.patch, et le glide du Moog, ca72-glide.patch, proposé dans idlefoundry/ca-72#244), à la version installée sur le Mac : les presets de la banque sont faits pour elle.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
PACKAGES="git pkg-config python3 cmake clang libasound2-dev libjack-jackd2-dev libgl-dev libx11-dev libx11-xcb-dev libxcb1-dev
    libxcb-dri2-0-dev libxcb-icccm4-dev libxcb-ewmh-dev libxcb-keysyms1-dev libxcursor-dev libxkbcommon-dev libxkbcommon-x11-dev
    libfontconfig-dev libdbus-1-dev libudev-dev libwayland-dev"
if [ "${1:-}" = wright ]; then
    WORK="${2:-$(mktemp -d)}"
    "$HERE/../synths/wright/fetch.sh"
    docker run --rm --platform linux/arm64 -e PACKAGES="$PACKAGES" -v "$HERE/../synths/wright:/src:ro" -v "$WORK:/w" rust:1.97.1-bookworm bash -c '
        set -e
        apt-get update -qq
        DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends $PACKAGES >/dev/null
        cd /src
        for NAME in $(sed -n "s/^\([a-z]*wright\) = \[\]/\1/p" Cargo.toml); do
            CARGO_TARGET_DIR=/w/target CARGO_HOME=/w/cargo cargo build --release --locked --lib --features "$NAME"
            mkdir -p "/w/out/$NAME.vst3/Contents/aarch64-linux"
            cp /w/target/release/libwright.so "/w/out/$NAME.vst3/Contents/aarch64-linux/$NAME.so"
        done'
    mkdir -p "$HERE/vst3"
    for PLUGIN in "$WORK"/out/*.vst3; do
        rm -rf "$HERE/vst3/$(basename "$PLUGIN")"
        cp -R "$PLUGIN" "$HERE/vst3/"
        echo "built: $HERE/vst3/$(basename "$PLUGIN")"
    done
    exit 0
fi
case "${1:-}" in
    moog) URL=https://github.com/idlefoundry/ca-72 VERSION=v0.3.2 PACKAGE=ca72-plugin PLUGIN=CA-72 ;;
    wurlitzer) URL=https://github.com/hal0zer0/openwurli VERSION=v0.10.0 PACKAGE=openwurli PLUGIN=openwurli ;;
    *) echo "usage: server/build-synth.sh moog|wurlitzer|wright [work folder]" >&2; exit 2 ;;
esac
WORK="${2:-$(mktemp -d)}"
if [ ! -d "$WORK/src" ]; then
    git clone --depth 1 --branch "$VERSION" "$URL" "$WORK/src"
    if [ "$1" = moog ]; then git -C "$WORK/src" apply "$HERE/ca72-glide.patch"; fi
fi
docker run --rm --platform linux/arm64 -e PACKAGE="$PACKAGE" -e PLUGIN="$PLUGIN" -e PACKAGES="$PACKAGES" -v "$WORK:/w" rust:1.97.1-bookworm bash -c '
    set -e
    apt-get update -qq
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends $PACKAGES >/dev/null
    cd /w/src && CARGO_TARGET_DIR=/w/target cargo xtask bundle "$PACKAGE" --release
    strip --strip-debug "/w/target/bundled/$PLUGIN.vst3/Contents/aarch64-linux/$PLUGIN.so"'
mkdir -p "$HERE/vst3"
rm -rf "$HERE/vst3/$PLUGIN.vst3"
cp -R "$WORK/target/bundled/$PLUGIN.vst3" "$HERE/vst3/"
echo "built: $HERE/vst3/$PLUGIN.vst3"
