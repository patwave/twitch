#!/bin/bash
# Démarre le serveur de musique dans son conteneur : JACK (pilote dummy, horloge sans carte son), Pd sur
# stream.pd, ffmpeg qui envoie le son de Pd en RTP au relais, puis le cerveau F#. Si l'un d'eux s'arrête,
# tout s'arrête et Docker relance le conteneur (restart: unless-stopped).
set -euo pipefail

RATE="${JACK_RATE:-48000}"
RTP="${MUSIC_RTP:-rtp://host.docker.internal:5004}"

jackd --no-realtime -d dummy -r "$RATE" -p 1024 &
until jack_lsp >/dev/null 2>&1; do sleep 0.2; done

# client JACK nommé « pd » (sinon « Pure Data », avec une espace)
pd -nogui -jack -jackname pd -nojackconnect -r "$RATE" -lib else -open /srv/twitch/pd/stream.pd &

# client JACK « relay » de ffmpeg, deux entrées ; PCM 16 bits en RTP (L16), lu par le relais
ffmpeg -nostdin -hide_banner -loglevel warning -f jack -channels 2 -i relay \
       -c:a pcm_s16be -ar "$RATE" -ac 2 -f rtp "$RTP" &

# relier les sorties de Pd à ffmpeg, dès que les deux clients sont là
for i in $(seq 1 100); do
    if jack_lsp | grep -q "^pd:output_1$" && jack_lsp | grep -q '^relay:input_1$'; then break; fi
    sleep 0.2
done
jack_connect pd:output_1 relay:input_1
jack_connect pd:output_2 relay:input_2

cd /srv/brain && ./TwitchOsc &

wait -n
echo "music: a process stopped, restarting the container" >&2
kill 0
