# server — la musique sur le serveur (Oracle)

Le serveur Oracle diffuse en continu (relais `relay/`). Ce dossier y ajoute la musique : **Pd sans interface**
qui joue la banque (`pd/stream.pd`), piloté par le **cerveau F#** (`osc/`, le serveur de musique), dans un seul
conteneur. Pendant une coupure du direct, le relais fait entendre ce Pd au lieu de sa playlist.

```
conteneur music :  cerveau F# ──OSC──► Pd (stream.pd) ──JACK (dummy)──► ffmpeg ──RTP L16──┐
                   (port 3000, sur 127.0.0.1)                                              │ :5004
relais (réseau de l'hôte) :  direct SRT ─┐                                                 ▼
                                         ├─► fondu ─► Twitch  ◄── son de secours (MUSIC_RTP_PORT)
```

- **Sons libres** : pas de VST sur Linux. `BANK_VST=false` fait jouer à chaque son VST son repli
  (`fallback` dans `instrumentation.toml` : le Ravel devient le Salamander).
- **Pas de gravure** (`ENGRAVE=false`) : LilyPond n'est pas installé ; la partition reste sur le Mac.
- **ELSE** compilé dans l'image (Ubuntu ne l'empaquette pas, la version deken n'a pas de binaires Linux
  arm64), version 1.0 rc14 comme sur le Mac ; son ffmpeg embarqué ne se construit pas et ne sert pas.
- **JACK, pilote dummy** : l'horloge audio de Pd sans carte son. ffmpeg lit JACK et envoie en RTP
  (GStreamer d'Ubuntu 26.04 n'a pas d'élément JACK). Si le conteneur s'arrête, le relais ne reçoit plus de
  paquets et le secours se tait, sans couper la diffusion.
- **Deux cœurs au plus** (`cpus: 2.0`) : l'encodage vidéo du relais garde les siens.

## Installer

Disposition sur le serveur, comme sous `~/repo` sur le Mac : `~/twitch` (ce dépôt : `bank`, `osc`, `pd`,
`server`) et `~/stream-midi` (la banque).

1. Code, depuis le Mac :
   `COPYFILE_DISABLE=1 tar --exclude bin --exclude obj --exclude .env -czf - bank osc pd server | ssh -x opc@<ip> 'mkdir -p twitch && tar -xzf - -C twitch'`
2. Banque sans ses gros fichiers audio (quelques dizaines de Mo), depuis `~/repo/stream-midi` :
   `rsync -a --bwlimit=500 -e "ssh -x" --include='soundfonts/halls/***' --exclude='.git*' --exclude='Detmold-SRIR/' --exclude='*.wav' --exclude='*.flac' --exclude='*.sf2' --exclude='*.ogg' --exclude='*.doc' ./ opc@<ip>:stream-midi/`
3. Échantillons, téléchargés par le serveur lui-même depuis leurs sources (voir
   `stream-midi/soundfonts/README.md`) : VSCO-2-CE (branche SFZ), SalamanderGrandPiano, GeneralUser-GS,
   FluidR3. Les SFZ dérivés (`*-xfade.sfz`, `salamander.sfz`) viennent de l'étape 2.
4. Image et conteneur, sur le serveur (`--cpuset-cpus` : la construction laisse deux cœurs au relais) :
   `cd ~/twitch && DOCKER_BUILDKIT=0 docker build --cpuset-cpus=2,3 -f server/Dockerfile -t twitch-music .`
   puis `cd server && docker compose up -d`.
5. Relais : `MUSIC_RTP_PORT=5004` dans `~/relay/.env`, puis reconstruire le relais.

`ssh -x` partout : sans lui, le renvoi X11 du Mac (xauth de XQuartz) bloque la session.

## Piloter

Tunnel depuis le Mac, puis le dock comme en local : `ssh -x -N -L 3000:127.0.0.1:3000 opc@<ip>`
(le dock d'OBS sur `http://127.0.0.1:3000/music.html`, après avoir arrêté le serveur de musique du Mac).
