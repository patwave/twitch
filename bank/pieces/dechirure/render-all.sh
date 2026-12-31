# Tout le clip en 720p, par tranches de 15 s ; relancer pour reprendre où il s'est arrêté.
#   sh render-all.sh <dossier de travail>
cd "$(dirname "$0")" || exit 1
mkdir -p "$1"
from=0
while [ $from -lt 210 ]; do
  part="$1/part-$(printf %03d $from)"
  if [ ! -f "$part.mkv" ]; then
    caffeinate -i dotnet fsi --optimize+ render.fsx "$part.tmp.mkv" 1280x720 24 $from $((from + 15)) 12 1.5 | tail -1
    frames=$(ffprobe -v error -count_packets -show_entries stream=nb_read_packets -of csv=p=0 "$part.tmp.mkv" | tr -d ',')
    [ "$frames" = 360 ] || { echo "part $from: $frames frames"; exit 1; }
    mv "$part.tmp.mkv" "$part.mkv"
  fi
  from=$((from + 15))
done
echo complete
