# assemble la lecture : MAN et WOMAN, vitesse de chacun (la hauteur ne change pas) ; les silences sont en secondes
MAN=1.13; WOMAN=1.08
lv() { ffmpeg -hide_banner -nostats -i $1 -af "apad=pad_dur=1,ebur128" -f null - 2>&1 | awk '/I:/{v=$2} END{print v}'; }
rm -rf cut; mkdir cut; n=10
p() { ffmpeg -v error -y -i $1 -af "atrim=$4:$5,asetpts=PTS-STARTPTS,atempo=$3,volume=$2dB,afade=in:d=0.03,areverse,afade=in:d=0.05,areverse${7:+,$7},apad=pad_dur=$6,aresample=48000" cut/$n.wav; n=$((n+1)); }
h() { g=$(awk "BEGIN{print -24-($(lv man/$1.wav))}"); ffmpeg -v error -y -i man/$1.wav -af "silenceremove=start_periods=1:start_threshold=-48dB:start_silence=0.08,areverse,silenceremove=start_periods=1:start_threshold=-48dB:start_silence=0.12,areverse,atempo=$MAN,volume=${g}dB,apad=pad_dur=$2,aresample=48000" cut/$n.wav; n=$((n+1)); }
w() { p lines-woman.wav 0.5 $WOMAN $1 $2 $3; }
wall="lowpass=f=170,lowpass=f=170,lowpass=f=170,aecho=0.8:0.9:47|89|131|190:0.5|0.45|0.4|0.3,volume=8dB"
p lines-man.wav 2.1 $MAN 0.30 2.86 2.0 "$wall"
w 0.70 1.08 0.45; w 1.84 2.42 0.45; h quoi-29 0.5; w 2.80 4.64 2.0
p lines-man.wav 2.1 $MAN 3.61 5.20 2.0 "$wall"
h near-3 0.5; w 5.00 7.22 0.55; h moinsfort-29 0.4; w 7.50 7.98 0.55; h savoir-shaped 2.5
p low-woman-42.wav 4.2 $WOMAN 0 9.28 3.5
h petit-3 0.6; w 8.08 8.40 0.65; h near-lumiere-2 0.7; w 8.90 10.25 2.5; w 0.70 1.08 0.45; w 1.84 2.42 1.5
ls cut/*.wav | sed "s/.*/file '&'/" > l.txt
ffmpeg -v error -y -f concat -i l.txt -ac 1 -b:a 192k lecture-4.mp3
