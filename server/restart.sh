#!/bin/bash
# Redémarre le conteneur de musique entre deux morceaux, dans le silence ; le cerveau prévient le chat avant et après, et reprend ensuite le
# morceau suivant et les demandes. À lancer sur le serveur, tout étant déjà copié à côté (rien de long ne se fait pendant le silence) :
#   ./restart.sh                                             redémarre
#   ./restart.sh 'mv brain brain.old; mv brain.next brain'   fait cet échange pendant que le conteneur est arrêté
set -euo pipefail
cd "$(dirname "$0")"
API=localhost:3000/api/music
ask() { curl -sf -m 3 -X POST -H 'Content-Type: application/json' -d "{\"wanted\":$1}" "$API/restart"; }

ask true > /dev/null || { echo "this server does not know /api/music/restart: nothing done"; exit 1; }
trap 'ask false > /dev/null 2>&1 || true' EXIT
echo "waiting for the end of the piece"
for _ in $(seq 6000); do
    state=$(curl -s -m 2 "$API/restart" || true)
    case "$state" in
        *'"ready":true'*) ready=1; break ;;
        *'"asked":false'*) break ;;
    esac
    sleep 0.3
done
[ -n "${ready:-}" ] || { echo "the piece did not end within half an hour: nothing done"; exit 1; }
sleep 1.5   # le message part dans le chat
trap - EXIT
# quoi qu'il arrive à l'échange, la musique repart
docker compose stop -t 2 music
bash -euc "${1:-true}" || echo "the swap failed: the music starts again with what is there"
docker compose up -d --no-build music
for _ in $(seq 90); do
    curl -s -m 2 "$API/state" | grep -q '"bar":[1-9]' && { echo "the music is back"; exit 0; }
    sleep 1
done
echo "no music after 90 s: see docker logs"; exit 1
