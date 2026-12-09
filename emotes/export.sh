#!/usr/bin/env bash
# Exporte une image carrée (PNG ou GIF, idéalement 448 px ou plus) aux tailles Twitch.
# Usage : emotes/export.sh emotes/<nom>/<nom>.png
# Produit <nom>-112.png, <nom>-56.png, <nom>-28.png à côté de l'image (macOS : sips).
# Les petites tailles gagnent souvent à être retouchées à la main ensuite.
set -euo pipefail

src="${1:?Usage : $0 chemin/vers/image.png}"
[[ -f "$src" ]] || { echo "Fichier introuvable : $src" >&2; exit 1; }

dir="$(dirname "$src")"
base="$(basename "${src%.*}")"
read -r w h < <(sips -g pixelWidth -g pixelHeight "$src" | awk '/pixel(Width|Height)/{printf "%s ", $2} END{print ""}')
[[ "$w" == "$h" ]] || echo "Attention : image non carrée (${w}×${h}), elle sera déformée." >&2

for size in 112 56 28; do
  out="$dir/$base-$size.png"
  sips -s format png -z "$size" "$size" "$src" --out "$out" >/dev/null
  echo "$out ($(( $(stat -f%z "$out") / 1024 )) Ko)"
done
