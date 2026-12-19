#!/bin/sh
# Essai local du relais, sans Twitch : un ffmpeg sur le Mac joue le serveur RTMP et enregistre ce
# que Twitch recevrait. Un conteneur émetteur imite OBS (mire + 400 Hz) ; on lui coupe le réseau
# brutalement, comme une coupure du partage de connexion, puis un nouvel émetteur se reconnecte.
# Sons : 400 Hz = émetteur (live), 1000 puis 1600 Hz = les deux fichiers de la playlist du serveur,
# 2500 Hz = son de la boucle vidéo, qui ne doit jamais s'entendre (fréquences écartées : le filtre d'analyse
# laisse passer une voisine à 100 Hz à environ -20 dB).
#   test/local-test.sh          coupure de 15 s puis retour
#   test/local-test.sh flap     connexion instable : 2 s branché, 2 s coupé, plusieurs fois
# Image : mire ~121 de luminance, boucle (gris uni) ~98, noir 16.
#   IMAGE=<image> essaie une image déjà construite ; RELAY_ENV="-e VAR=valeur" règle le relais.
# Résultat dans test/out/ : received.flv, relay.log, niveau de chaque son et luminance par demi-seconde.
set -eu
cd "$(dirname "$0")/.."
scenario=${1:-cut}
out=test/out
rm -rf "$out"; mkdir -p "$out/loop" "$out/music"
pass=localtest0123456789
net=relay-test-net

cleanup() {
  docker rm -f relay-test-relay relay-test-sender >/dev/null 2>&1 || true
  docker network rm "$net" >/dev/null 2>&1 || true
  [ -n "${rec:-}" ] && kill "$rec" 2>/dev/null || true
}
trap cleanup EXIT
cleanup

image=${IMAGE:-twitch-relay}
[ -n "${IMAGE:-}" ] || docker build -q -t twitch-relay . >/dev/null
docker network create "$net" >/dev/null

echo "== loop file and server playlist"
gst() { docker run --rm --entrypoint gst-launch-1.0 -v "$PWD/$out:/out" twitch-relay -q -e "$@"; }
gst videotestsrc pattern=solid-color foreground-color=0xff606060 num-buffers=3600 ! video/x-raw,width=640,height=360,framerate=30/1 \
    ! x264enc ! h264parse ! mp4mux name=m ! filesink location=/out/loop/loop.mp4 \
  audiotestsrc freq=2500 num-buffers=5630 ! audioconvert ! avenc_aac ! aacparse ! m.
# 20 s chacun (1024 échantillons par tampon à 44,1 kHz)
gst audiotestsrc freq=1000 num-buffers=862 ! audioconvert ! wavenc ! filesink location=/out/music/a-1000.wav
gst audiotestsrc freq=1600 num-buffers=862 ! audioconvert ! wavenc ! filesink location=/out/music/b-1600.wav

echo "== fake Twitch (ffmpeg listening on rtmp://localhost:1935)"
ffmpeg -hide_banner -loglevel error -y -listen 1 -i rtmp://0.0.0.0:1935/app/key -c copy "$out/received.flv" &
rec=$!
sleep 1

echo "== relay"
docker run -d --name relay-test-relay --network "$net" \
  -e RTMP_URL=rtmp://host.docker.internal:1935/app/key -e SRT_PASSPHRASE=$pass \
  -e SRT_LATENCY_MS=500 -e GST_DEBUG="${GST_DEBUG:-1}" ${RELAY_ENV:-} \
  -v "$PWD/$out/loop:/loop:ro" -v "$PWD/$out/music:/music:ro" "$image" >/dev/null

start_sender() {
  docker run -d --name relay-test-sender --network "$net" --entrypoint gst-launch-1.0 twitch-relay -e \
    videotestsrc is-live=true pattern=smpte ! video/x-raw,width=640,height=360,framerate=30/1 \
      ! x264enc tune=zerolatency speed-preset=ultrafast bitrate=1000 key-int-max=60 ! h264parse ! mpegtsmux name=m alignment=7 \
      ! srtsink uri="srt://relay-test-relay:9000?mode=caller&passphrase=$pass&latency=500" \
    audiotestsrc is-live=true freq=400 ! audioconvert ! avenc_aac ! aacparse ! m. >/dev/null
}
net_cut() { docker network disconnect "$net" relay-test-sender; }
net_back() { docker network connect "$net" relay-test-sender; }

t0=$(date +%s)
mark() { echo "t=$(( $(date +%s) - t0 ))s $1"; }
mark "relay started, no sender: playlist expected"
sleep 8
start_sender; mark "sender connected: live expected after ~3 s of stable input"
sleep 14
if [ "$scenario" = flap ]; then
  for i in 1 2 3 4; do
    net_cut; mark "cut $i"; sleep 2
    net_back; mark "back $i"; sleep 2
  done
  mark "unstable phase over: live expected once stable"
  sleep 22
else
  net_cut; mark "sender network cut: playlist expected ~1 s later"
  sleep 15
  docker rm -f relay-test-sender >/dev/null; start_sender; mark "new sender: crossfade to live after ~3 s"
  sleep 22
fi
mark "stop"
docker logs relay-test-relay > "$out/relay.log" 2>&1
docker rm -f relay-test-relay relay-test-sender >/dev/null
sleep 2; kill "$rec" 2>/dev/null || true; wait "$rec" 2>/dev/null || true; rec=""

echo "== relay log (switching)"
grep -E "\] (mode|input|music|switch pad.*priority 0)" "$out/relay.log" || true

echo "== received stream (what Twitch would get)"
f="$out/received.flv"
ffprobe -hide_banner -v error -show_entries format=duration -of default=nw=1 "$f"
# Trous d'horodatage de plus de 100 ms : Twitch verrait une image figée ou un silence.
for s in v a; do
  ffprobe -v error -select_streams $s -show_entries packet=pts_time -of csv=p=0 "$f" | tr -d , |
    awk -v s=$s 'NR>1 && ($1-p>0.1 || $1<p) {printf "%s gap: %.2f -> %.2f s\n", s, p, $1; n++} {p=$1}
                 END {printf "%s: %d packets, %d gaps\n", s, NR, n}'
done

# Niveau efficace (dB) de chaque son, par tranche de 0,5 s, dans le flux reçu.
cd "$out"; f=received.flv
graph="[0:a]aresample=48000,asplit=4[s1][s2][s3][s4]"
i=1
for hz in 400 1000 1600 2500; do
  graph="$graph;[s$i]bandpass=f=$hz:width_type=q:w=8,bandpass=f=$hz:width_type=q:w=8,bandpass=f=$hz:width_type=q:w=8,asetnsamples=24000,astats=metadata=1:reset=1,ametadata=print:key=lavfi.astats.Overall.RMS_level:file=level-$hz.txt[o$i]"
  i=$((i+1))
done
ffmpeg -nostdin -hide_banner -loglevel error -i "$f" -filter_complex "$graph" \
  -map '[o1]' -f null - -map '[o2]' -f null - -map '[o3]' -f null - -map '[o4]' -f null -
# Luminance moyenne de l'image (0 à 255) par demi-seconde : mire de l'émetteur claire, boucle (balle sur
# fond noir) sombre ; un fondu passe par les valeurs intermédiaires.
ffprobe -v error -f lavfi -i "movie=$f,fps=2,signalstats" -show_entries frame_tags=lavfi.signalstats.YAVG \
  -of csv=p=0 > col-luma.txt
for hz in 400 1000 1600 2500; do
  grep -o "RMS_level=.*" "level-$hz.txt" | cut -d= -f2 > "col-$hz.txt"
done
echo "time    live400  pl1000  pl1600 loop2500   luma   (dB, '.' below -45; luma: bars ~121, loop ~90, black 16)"
paste col-400.txt col-1000.txt col-1600.txt col-2500.txt col-luma.txt |
  awk '{printf "%5.1f", (NR-1)*0.5; for (i=1;i<=4;i++) { v=$i; if (v=="-inf" || v+0 < -45) printf "%8s", "."; else printf "%8.0f", v } printf "%7.0f\n", $5}'
