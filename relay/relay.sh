#!/bin/sh
# Relais : vérifie la configuration, puis lance le programme `relay` (src/main.rs) et le relance s'il
# s'arrête. Le pipeline, les bascules et les fondus sont dans le programme ; voir README.md.
set -eu

: "${RTMP_URL:?RTMP_URL is required (e.g. rtmp://live.twitch.tv/app/<stream key>)}"
: "${SRT_PASSPHRASE:?SRT_PASSPHRASE is required (10 to 79 letters or digits)}"

# La phrase passe dans l'URI : on la restreint aux caractères qui n'ont pas besoin d'échappement.
case "$SRT_PASSPHRASE" in
  *[!A-Za-z0-9]*) echo "SRT_PASSPHRASE must contain only letters and digits" >&2; exit 1 ;;
esac
len=${#SRT_PASSPHRASE}
if [ "$len" -lt 10 ] || [ "$len" -gt 79 ]; then
  echo "SRT_PASSPHRASE must be 10 to 79 characters long (SRT limit), got $len" >&2; exit 1
fi

LOOP_FILE=${LOOP_FILE:-/loop/loop.mp4}
if [ -f "$LOOP_FILE" ]; then
  echo "video fallback: $LOOP_FILE"
else
  echo "video fallback: no loop file at $LOOP_FILE, black instead"
fi

while :; do
  relay || true
  echo "relay stopped, restarting in 2 s" >&2
  sleep 2
done
