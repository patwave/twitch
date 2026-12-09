#!/bin/sh
# Sert la page sur http://localhost:<port> (contexte sûr requis pour la caméra).
cd "$(dirname "$0")" || exit 1
PORT="${1:-8000}"
echo "→ http://localhost:$PORT/   (Ctrl+C pour arrêter)"
exec python3 -m http.server "$PORT" --bind 127.0.0.1
