#!/bin/sh
# Relais : reçoit le stream en SRT, le réencode et le pousse en RTMP vers Twitch.
# Si l'entrée se tait plus de FALLBACK_TIMEOUT_MS, fallbacksrc bascule sur la boucle (ou du noir
# et du silence sans boucle) ; la sortie ne s'interrompt jamais, Twitch voit un flux continu.
# Le réencodage est voulu : il garantit des paramètres et des horodatages constants côté Twitch,
# quelle que soit la source qui alimente le relais.
set -eu

: "${RTMP_URL:?RTMP_URL is required (e.g. rtmp://live.twitch.tv/app/<stream key>)}"
: "${SRT_PASSPHRASE:?SRT_PASSPHRASE is required (10 to 79 letters or digits)}"

SRT_PORT=${SRT_PORT:-9000}
SRT_LATENCY_MS=${SRT_LATENCY_MS:-2000}
LOOP_FILE=${LOOP_FILE:-/loop/loop.mp4}
WIDTH=${WIDTH:-1280}
HEIGHT=${HEIGHT:-720}
FPS=${FPS:-30}
VIDEO_KBPS=${VIDEO_KBPS:-2500}
AUDIO_KBPS=${AUDIO_KBPS:-160}
FALLBACK_TIMEOUT_MS=${FALLBACK_TIMEOUT_MS:-2000}
# Attente du multiplexeur : à la bascule, les données arrivent en retard (délai de bascule +
# latence) ; sans marge, flvmux les jette pour garder des horodatages croissants.
MUX_LATENCY_MS=${MUX_LATENCY_MS:-3000}
# Délai sans données avant de relancer la source : doit couvrir la poignée de main SRT et la
# première image clé. À 1 s, la connexion était coupée avant d'avoir produit ; à 5 s, OBS en
# intervalle d'images clés automatique (8 à 10 s) était coupé en boucle toutes les 6 s.
RESTART_TIMEOUT_MS=${RESTART_TIMEOUT_MS:-10000}

# La phrase passe dans l'URI : on la restreint aux caractères qui n'ont pas besoin d'échappement.
case "$SRT_PASSPHRASE" in
  *[!A-Za-z0-9]*) echo "SRT_PASSPHRASE must contain only letters and digits" >&2; exit 1 ;;
esac
len=${#SRT_PASSPHRASE}
if [ "$len" -lt 10 ] || [ "$len" -gt 79 ]; then
  echo "SRT_PASSPHRASE must be 10 to 79 characters long (SRT limit), got $len" >&2; exit 1
fi

fallback=""
if [ -f "$LOOP_FILE" ]; then
  fallback="fallback-uri=file://$LOOP_FILE"
  echo "fallback: $LOOP_FILE"
else
  echo "fallback: no loop file at $LOOP_FILE, black and silence instead"
fi

ms() { echo "$(( $1 * 1000000 ))"; }
gop=$(( FPS * 2 ))   # Twitch demande une image clé toutes les 2 s

# Masque la clé de stream dans le journal.
echo "output: $(echo "$RTMP_URL" | sed 's#/[^/]*$#/****#')"
echo "input: srt listener on udp/$SRT_PORT, latency ${SRT_LATENCY_MS} ms"

# Le son passe par un mélangeur avec un silence continu : pendant les secondes que dure la bascule,
# fallbacksrc ne sort rien, et Twitch recevrait un trou de son au lieu d'un silence.
acaps="audio/x-raw,format=S16LE,layout=interleaved,rate=48000,channels=2"

# retry-timeout au maximum : sans lui, fallbacksrc cesse d'attendre la source après 60 s d'échecs.
while :; do
  gst-launch-1.0 -e \
    fallbacksrc name=src \
      uri="srt://:$SRT_PORT?mode=listener&passphrase=$SRT_PASSPHRASE&latency=$SRT_LATENCY_MS" \
      $fallback \
      immediate-fallback=true restart-on-eos=true \
      timeout="$(ms "$FALLBACK_TIMEOUT_MS")" \
      restart-timeout="$(ms "$RESTART_TIMEOUT_MS")" \
      retry-timeout=18446744073709551614 \
    src.video_0 ! queue ! videoconvert ! videoscale ! videorate \
      ! "video/x-raw,format=I420,width=$WIDTH,height=$HEIGHT,framerate=$FPS/1,pixel-aspect-ratio=1/1" \
      ! x264enc tune=zerolatency speed-preset=veryfast bitrate="$VIDEO_KBPS" key-int-max="$gop" \
      ! video/x-h264,profile=main ! h264parse ! queue ! mux. \
    src.audio_0 ! queue ! audioconvert ! audioresample ! "$acaps" ! amix. \
    audiotestsrc is-live=true wave=silence ! "$acaps" ! amix. \
    audiomixer name=amix latency="$(ms "$MUX_LATENCY_MS")" \
      ! avenc_aac bitrate="$(( AUDIO_KBPS * 1000 ))" ! aacparse ! queue ! mux. \
    flvmux name=mux streamable=true latency="$(ms "$MUX_LATENCY_MS")" ! rtmp2sink location="$RTMP_URL" \
    || true
  echo "pipeline stopped, restarting in 2 s" >&2
  sleep 2
done
