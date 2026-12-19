#!/bin/sh
# Essai local du relais, sans Twitch : un ffmpeg sur le Mac joue le serveur RTMP et enregistre ce
# que Twitch recevrait. Un conteneur émetteur imite OBS (mire + 440 Hz), puis on lui coupe le réseau
# brutalement, comme une coupure du partage de connexion, et un nouvel émetteur se reconnecte.
# La boucle de secours est une balle + 880 Hz, pour distinguer les deux sources à l'image et au son.
# Résultat dans test/out/ : received.flv, et une image par phase.
set -eu
cd "$(dirname "$0")/.."
out=test/out
rm -rf "$out"; mkdir -p "$out/loop"
pass=localtest0123456789
net=relay-test-net

cleanup() {
  docker rm -f relay-test-relay relay-test-sender >/dev/null 2>&1 || true
  docker network rm "$net" >/dev/null 2>&1 || true
  [ -n "${rec:-}" ] && kill "$rec" 2>/dev/null || true
}
trap cleanup EXIT
cleanup

docker build -q -t twitch-relay . >/dev/null
docker network create "$net" >/dev/null

echo "== loop file"
docker run --rm --entrypoint gst-launch-1.0 -v "$PWD/$out/loop:/out" twitch-relay -q -e \
  videotestsrc pattern=ball num-buffers=3600 ! video/x-raw,width=640,height=360,framerate=30/1 \
    ! x264enc ! h264parse ! mp4mux name=m ! filesink location=/out/loop.mp4 \
  audiotestsrc freq=880 num-buffers=5630 ! audioconvert ! avenc_aac ! aacparse ! m.

echo "== fake Twitch (ffmpeg listening on rtmp://localhost:1935)"
ffmpeg -hide_banner -loglevel error -y -listen 1 -i rtmp://0.0.0.0:1935/app/key -c copy "$out/received.flv" &
rec=$!
sleep 1

echo "== relay"
docker run -d --name relay-test-relay --network "$net" \
  -e RTMP_URL=rtmp://host.docker.internal:1935/app/key -e SRT_PASSPHRASE=$pass \
  -e SRT_LATENCY_MS=500 -e GST_DEBUG="${GST_DEBUG:-1}" -v "$PWD/$out/loop:/loop:ro" twitch-relay >/dev/null

start_sender() {
  docker run -d --name relay-test-sender --network "$net" --entrypoint gst-launch-1.0 twitch-relay -e \
    videotestsrc is-live=true pattern=smpte ! video/x-raw,width=1280,height=720,framerate=30/1 \
      ! x264enc tune=zerolatency bitrate=2000 key-int-max=60 ! h264parse ! mpegtsmux name=m alignment=7 \
      ! srtsink uri="srt://relay-test-relay:9000?mode=caller&passphrase=$pass&latency=500" \
    audiotestsrc is-live=true freq=440 ! audioconvert ! avenc_aac ! aacparse ! m. >/dev/null
}

t0=$(date +%s)
mark() { echo "t=$(( $(date +%s) - t0 ))s $1"; }
mark "relay started, no sender yet: loop expected"
sleep 10
start_sender; mark "sender connected: bars expected"
sleep 15
docker network disconnect "$net" relay-test-sender; mark "sender network cut: loop expected"
sleep 15
docker rm -f relay-test-sender >/dev/null; start_sender; mark "new sender connected: bars expected"
sleep 15
mark "stop"
docker logs relay-test-relay > "$out/relay.log" 2>&1; docker logs relay-test-sender > "$out/sender.log" 2>&1 || true
docker rm -f relay-test-relay relay-test-sender >/dev/null
sleep 2; kill "$rec" 2>/dev/null || true; wait "$rec" 2>/dev/null || true; rec=""

echo "== received stream (what Twitch would get)"
f="$out/received.flv"
ffprobe -hide_banner -v error -show_entries format=duration -of default=nw=1 "$f"
# Trous d'horodatage de plus de 100 ms : Twitch verrait une image figée ou un silence.
for s in v a; do
  ffprobe -v error -select_streams $s -show_entries packet=pts_time -of csv=p=0 "$f" | tr -d , |
    awk -v s=$s 'NR>1 && ($1-p>0.1 || $1<p) {printf "%s gap: %.2f -> %.2f s\n", s, p, $1; n++} {p=$1}
                 END {printf "%s: %d packets, %d gaps\n", s, NR, n}'
done
# Source à l'écoute, toutes les 2 s : loop = 880 Hz (boucle), live = 440 Hz (émetteur), - = silence.
printf "audio:"
for t in $(seq 1 2 53); do
  z=$(ffmpeg -hide_banner -ss "$t" -t 1 -i "$f" -vn -af astats=metadata=1 -f null - 2>&1 |
      grep -m1 "Zero crossings rate" | awk '{print $NF}')
  printf " %s:%s" "$t" "$(echo "${z:-0}" | awk '{hz=$1*24000; print (hz<100 ? "-" : (hz>660 ? "loop" : "live"))}')"
done
echo
for t in 5 18 33 48; do
  ffmpeg -hide_banner -loglevel error -y -ss "$t" -i "$f" -frames:v 1 -vf scale=320:-1 "$out/t$t.png"
done
echo "frames: $out/t5.png (loop) t18.png (bars) t33.png (loop) t48.png (bars)"
