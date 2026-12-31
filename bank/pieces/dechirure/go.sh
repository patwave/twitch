M=/Applications/mandelbulber2.app/Contents/MacOS/mandelbulber2
for f in s*.fract; do i=${f%.fract}; $M -n -C -g -f png -r ${1:-640x360} -o $PWD/$i.png $f > $i.log 2>&1; tr '\r' '\n' < $i.log | /usr/bin/grep -h 'inconnu' ; done | sort | uniq -c
ffmpeg -v error -y -pattern_type glob -i 's??.png' -vf "scale=560:-1,tile=3x4:padding=3" -frames:v 1 -update 1 sheet.png
