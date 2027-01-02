#!/bin/bash
# Démarre le serveur de musique dans son conteneur : JACK (pilote dummy, horloge sans carte son), Pd sur
# stream.pd, ffmpeg qui envoie le son de Pd en RTP au relais, puis le cerveau F#. Si l'un d'eux s'arrête,
# tout s'arrête et Docker relance le conteneur (restart: unless-stopped).
set -euo pipefail

RATE="${JACK_RATE:-48000}"
RTP="${MUSIC_RTP:-rtp://host.docker.internal:5004}"
# réserve de son de Pd, en ms : ouvrir un instrument bloque Pd (jusqu'à 0,5 s d'affilée, plusieurs fois de suite), et
# avec les 25 ms par défaut le son coupait à chaque changement de morceau. Elle retarde d'autant le son du serveur :
# la changer demande de corriger le décalage du relais (dock, « Server music delay ») de la même durée, en sens inverse
BUFFER="${AUDIO_BUFFER_MS:-1000}"

# temps réel (-R, priorité 70) : droits donnés par compose.yaml (SYS_NICE, rtprio, memlock)
jackd -R -P 70 -d dummy -r "$RATE" -p 1024 &
until jack_lsp >/dev/null 2>&1; do sleep 0.2; done

# écran virtuel : sans écran, le Moog (CA-72) ne s'ouvre pas ; le verrou reste d'un arrêt à l'autre du même conteneur
VST=()
if command -v Xvfb >/dev/null; then
    rm -f /tmp/.X9-lock /tmp/.X11-unix/X9
    Xvfb :9 -screen 0 640x480x24 -nolisten tcp &
    export DISPLAY=:9
    VST=(-path /usr/lib/pd/extra/vstplugin~ -lib vstplugin~)
fi

# client JACK nommé « pd » (sinon « Pure Data », avec une espace)
pd -rt -nogui -jack -jackname pd -nojackconnect -r "$RATE" -audiobuf "$BUFFER" -lib else "${VST[@]}" -open /srv/twitch/pd/stream.pd &
PD=$!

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

# le fil principal de Pd (celui qui calcule le son) en temps réel : Pd ne le fait pas lui-même sans pd-watchdog, absent du
# paquet ; le noyau garde 5 % du temps aux autres tâches. À 92, comme les fils de calcul de vstplugin~ : ils partagent un verrou à
# attente active, et plus bas qu'eux, Pd interrompu en le tenant ne repartait jamais (ils occupaient les deux cœurs à l'attendre)
chrt -f -p 92 "$PD" || echo "music: no real-time priority for Pd" >&2

cd /srv/brain && ./TwitchOsc &

wait -n
echo "music: a process stopped, restarting the container" >&2
kill 0
