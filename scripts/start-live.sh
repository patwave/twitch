#!/usr/bin/env bash
# Lance le serveur F# et un tunnel ngrok ensemble pour un live.
# Affiche l'URL publique ngrok (webhook EventSub) et arrête les deux
# processus proprement sur Ctrl+C.
set -euo pipefail

cd "$(dirname "$0")/.."

if [[ ! -f .env ]]; then
  echo "Aucun fichier .env trouvé. Copie .env.example vers .env et remplis les variables." >&2
  exit 1
fi

if ! command -v ngrok >/dev/null 2>&1; then
  echo "ngrok n'est pas installé ou pas dans le PATH." >&2
  exit 1
fi

PORT="$(grep -E '^PORT=' .env | cut -d= -f2 | tr -d '[:space:]')"
PORT="${PORT:-3000}"

NGROK_LOG="$(mktemp -t ngrok-live-log)"

SERVER_PID=""
NGROK_PID=""

cleanup() {
  echo ""
  echo "Arrêt en cours..."
  [[ -n "$NGROK_PID" ]] && kill "$NGROK_PID" 2>/dev/null || true
  [[ -n "$SERVER_PID" ]] && kill "$SERVER_PID" 2>/dev/null || true
  wait 2>/dev/null || true
  rm -f "$NGROK_LOG"
  exit 0
}
trap cleanup INT TERM

echo "Compilation..."
dotnet build -c Release --nologo -v q

echo "Démarrage du serveur (port $PORT)..."
dotnet bin/Release/net10.0/TwitchOsc.dll &
SERVER_PID=$!

echo "Démarrage de ngrok..."
ngrok http "$PORT" --log=stdout --log-format=logfmt > "$NGROK_LOG" 2>&1 &
NGROK_PID=$!

echo "Attente de l'URL publique ngrok..."
PUBLIC_URL=""
for _ in $(seq 1 30); do
  PUBLIC_URL="$(curl -s http://127.0.0.1:4040/api/tunnels 2>/dev/null \
    | grep -o '"public_url":"https:[^"]*"' | head -1 | cut -d'"' -f4 || true)"
  [[ -n "$PUBLIC_URL" ]] && break
  sleep 1
done

if [[ -z "$PUBLIC_URL" ]]; then
  echo "Impossible de récupérer l'URL ngrok (voir $NGROK_LOG)." >&2
else
  echo ""
  echo "=================================================="
  echo "URL publique ngrok : $PUBLIC_URL"
  echo "Webhook EventSub   : $PUBLIC_URL/webhooks/twitch"
  echo "OAuth callback     : $PUBLIC_URL/oauth/callback"
  echo "=================================================="
  echo ""
  echo "Si cette URL a changé depuis la dernière fois, mets à jour :"
  echo "  - tes abonnements EventSub sur dev.twitch.tv/console"
  echo "  - OAUTH_REDIRECT_URI dans .env et dans la console Twitch (si tu utilises l'OAuth via ngrok)"
fi

echo ""
echo "Serveur + ngrok actifs. Ctrl+C pour tout arrêter."
echo "Logs ngrok : $NGROK_LOG"
echo ""

wait "$SERVER_PID" "$NGROK_PID"
