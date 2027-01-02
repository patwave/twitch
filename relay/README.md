# Relais SRT → Twitch

Étape 1 du stream depuis le téléphone : OBS envoie en SRT à un serveur, qui pousse vers Twitch.
Si la connexion du téléphone tombe, le serveur passe **en fondu croisé, image et son ensemble**, sur
son propre secours : une boucle vidéo (le carton) et une playlist. Twitch continue de recevoir un flux
sans coupure, et la musique ne s'arrête pas. Au retour de la connexion, le direct reprend tout seul,
en fondu croisé lui aussi.

```
OBS (partage de connexion) ──SRT, chiffré──► relais ──RTMP──► Twitch
                                              │
                    coupure : fondu croisé d'1 s vers carton + playlist, sans silence
                    retour  : fondu croisé de 3 s vers le direct, après 5 s sans trou
```

- **SRT** plutôt que RTMP sur le lien fragile : il retransmet les paquets perdus dans une fenêtre de
  latence (2 s par défaut) et survit aux trous de réseau courts.
- **Entrée** : `fallbacksrc` (gst-plugins-rs) relance seul l'écoute SRT. Il garde la boucle comme
  secours interne, jamais visible ni audible (opacité et volume du direct à zéro pendant les
  coupures) : sans secours, il relançait sa source toutes les 2 s environ et l'entrée n'arrivait plus
  que par paquets (mesuré sur Oracle).
- **Mélange** : le programme `relay` (Rust, `src/main.rs`) lit lui-même la boucle et la playlist, en
  continu, et les mélange au direct :

  ```
  noir continu ──────────────────────┐
  boucle vidéo ──────────────────────┼─► compositor ─► x264 ─┐
  direct (image), opacité réglée ────┘                       ├─► flvmux ─► RTMP
  direct (son), volume réglé ───────┐                        │
  playlist, volume réglé ───────────┼─► audiomixer ─► AAC ───┘
  silence continu ──────────────────┘
  ```

  Opacité et volumes sont des propriétés des pads des mélangeurs, pilotées par des contrôleurs
  GStreamer sur l'horloge du flux : chaque tampon reçoit la valeur prévue pour son horodatage, donc le
  son et l'image changent au même instant (posées directement, les valeurs tombaient à 2 à 3 s d'écart,
  les deux mélangeurs ne traitant pas leurs tampons avec le même retard).
- **Détection** : présence du direct lue à l'arrivée des tampons sur les entrées de priorité 0 des
  `fallbackswitch` internes de `fallbacksrc` (mesuré : 0 = SRT, 1 = boucle, 2 = noir), plus rapide que
  l'état de `fallbacksrc`, qui ne quitte `running` que 5 s après une coupure.
- **Retard du direct, pour un vrai fondu à la coupure** : la perte n'est constatée qu'après `LOSS_MS`
  (1 s) sans données, quand cette fin du direct est déjà partie. Le direct est donc retardé de
  `LIVE_DELAY_MS` (2,5 s) : les horodatages de son image et de son son sont décalés d'autant à l'entrée
  des mélangeurs, qui gardent cette réserve en attente. À la coupure, le fondu croisé est placé sur la
  dernière seconde reçue (`FADE_IN_MS`) : le direct s'efface pendant que boucle et playlist montent.
  Prix : 2,5 s de latence en plus sur Twitch.
- **Retard de l'entrée** : après une connexion hachée, les tampons peuvent arriver plusieurs secondes
  après leur horodatage (mesuré jusqu'à 4,7 s), au-delà de la marge des mélangeurs, qui les jettent.
  Le plus grand retard est mesuré pendant la période de stabilité et ajouté au décalage au passage au
  direct (image et son du même écart : la synchronisation est conservée).
- **Retour** : image et son reçus tous les deux, sans trou de plus de `MAX_GAP_MS` (300 ms), pendant
  `STABLE_MS` (5 s) → fondu croisé de `CROSSFADE_MS` (3 s),
  qui part quand le direct retardé arrive. L'attente de stabilité évite le va-et-vient.
- **Playlist** : les fichiers audio de `music/` (mp3, flac, ogg, wav, m4a…), dans l'ordre alphabétique,
  en boucle. Elle joue en permanence, à volume nul pendant le direct : à une coupure, elle reprend là
  où elle en est. Un dossier vide donne du silence pendant les coupures.
- **Partition du secours** (`src/score.rs`, seulement si `SCORE_DIR` est donné) : à la place de la boucle, la ligne jouée par la
  musique du serveur, avec surlignage, curseur et bandeau. Aucun navigateur ici : les images sont préparées sur le Mac par
  `bank/scoreframes.fsx` à partir des vraies pages, avec un `layout.json` qui donne la place de chaque mesure. Le module lit le
  morceau, la mesure et la fraction sur le serveur de musique et dessine trois rectangles. L'image suit le même retard que le son de
  Pd (`MUSIC_DELAY_MS` compris). Morceau sans images préparées, ou musique arrêtée depuis 10 s : la boucle, en fondu. Pas encore montrés :
  ce que le chat a demandé (« Entendu dans le chat »), l'auteur d'un arrangement et les alertes.
- **Lecteurs de fichiers** : un pipeline par fichier (`uridecodebin` → `appsink` synchronisé), poussé
  dans un `appsrc` du pipeline principal. Le flux inutilisé (son du mp4, pochette d'un mp3) part dans
  un `fakesink` : laissé sans sortie, sa file se remplissait et bloquait le décodage (la boucle restait
  noire).
- **Réencodage sur le serveur** (x264 + AAC) : Twitch reçoit toujours les mêmes paramètres et des
  horodatages continus, quelle que soit la source. Coût mesuré sur Oracle : environ 0,6 cœur.
- **Image Docker sur Ubuntu 26.04** : premier LTS qui empaquette `fallbacksrc`. La même image tourne
  sur le Mac (arm64) et sur les serveurs Ampere d'Oracle (arm64).

## Fichiers

| Fichier | Rôle |
|---|---|
| `src/main.rs`, `Cargo.toml` | le programme : pipeline GStreamer, détection, fondus, playlist |
| `src/score.rs` | la partition du secours, d'après des images préparées |
| `relay.sh` | vérifie les variables, lance le programme et le relance s'il s'arrête |
| `Dockerfile`, `compose.yaml` | l'image (compilation Rust, puis Ubuntu 26.04) et le service |
| `.env.example` | modèle de `.env` (clé de stream, phrase SRT) ; `.env` n'est jamais commité |
| `loop/loop.mp4` | boucle vidéo de secours, à fournir (hors dépôt) |
| `maintenance.yaml` | mode maintenance ; son carton, `loop/maintenance.mp4`, est à fournir aussi |
| `score/` | images de la partition préparées sur le Mac (`bank/scoreframes.fsx`), hors dépôt ; vide = la boucle seule |
| `music/` | playlist de secours, à fournir (hors dépôt) ; musique libre de droits pour Twitch |
| `test/local-test.sh` | essai complet sur le Mac, sans Twitch |

## Essai local

Il faut Docker Desktop et le `ffmpeg` de Homebrew.

```bash
./test/local-test.sh        # coupure de 15 s puis nouvel émetteur
./test/local-test.sh flap   # connexion instable : 4 fois 2 s coupé, 2 s branché
```

Un `ffmpeg` sur le Mac joue le serveur RTMP de Twitch et enregistre ce qu'il reçoit. Un conteneur
imite OBS (mire en 640×360, 400 Hz, x264 `ultrafast` : plus lourd, il saturait le Docker du Mac et
l'entrée arrivait par à-coups), puis on lui coupe le réseau sans prévenir, comme une coupure du
partage de connexion. La playlist de test a deux fichiers (1000 puis 1600 Hz) ; la boucle vidéo est
un gris uni (luminance ~98, distincte du noir à 16 et de la mire à 121) qui sonne à 2500 Hz (ce son ne
doit jamais s'entendre). Le script affiche les bascules du journal, les trous d'horodatage du flux
reçu, et par demi-seconde le niveau de chaque fréquence et la luminance de l'image.

`IMAGE=<image>` essaie une image déjà construite (par exemple une ancienne version, pour comparer) ;
`RELAY_ENV="-e VAR=valeur"` passe des réglages au relais.

Résultats mesurés le 2026-12-19 :

- **Coupure** : vrai fondu croisé d'1 s, sans silence ; le son du direct passe de −7 à −39 dB pendant
  que la playlist monte de −18 à −5 dB, et l'image va de la mire (121) au carton (98) dans la même
  seconde.
- **Retour** : fondu croisé de 3 s, son et image ensemble, sans creux.
- Aucun trou d'horodatage, ni image ni son.
- **Connexion instable** : la playlist reste pendant toute la phase, sans va-et-vient ; le direct
  revient une fois l'entrée stable.

## Déploiement sur Oracle Cloud (offre gratuite)

### 1. Compte et serveur (à la main, dans la console Oracle)

1. Créer le compte « Always Free ». Une carte bancaire est demandée pour vérifier l'identité ; rien
   n'est débité tant qu'on ne passe pas le compte en paiement à l'usage (ne jamais cliquer *Upgrade*).
   **La région d'origine est définitive** : Paris (`eu-paris-1`) ou Marseille (`eu-marseille-1`).
2. Créer une instance : *Compute > Instances > Create instance*.
   - Image : celle proposée par défaut, **Oracle Linux 9**, convient (utilisateur `opc`) ; le relais
     tourne dans Docker, le système de l'hôte importe peu.
   - Shape : choisir **VM.Standard.A1.Flex** (série Ampere, arm64) **avant** de toucher à l'image ;
     4 OCPU et 24 Go, gratuits pendant l'essai de 30 jours ; ensuite 2 OCPU et 12 Go pour un compte resté gratuit, ou
     4 OCPU et 24 Go pour un compte en paiement à l'usage (tarif lu le 2026-12-24) ; avec l'étiquette *Always Free-eligible*. La forme par défaut
     (E2.1.Micro, x86) est trop petite pour réencoder et refuse les images ARM.
   - Réseau : *Create new public subnet*. L'option d'adresse publique peut rester grisée dans ce
     formulaire : l'ajouter après la création (point 3).
   - *Paste public keys* : sa clé SSH publique (`pbcopy < ~/.ssh/id_ed25519.pub`).
   - Si la console répond *Out of capacity*, réessayer plus tard, ou avec 2 OCPU et 12 Go.
3. Adresse publique, une fois l'instance créée : page de l'instance > *Networking* > la VNIC >
   *IP administration* > ⋯ *Edit* sur l'adresse privée > **Ephemeral public IP**.
4. Ouvrir le port SRT dans le réseau Oracle : *Networking > Virtual cloud networks > (le VCN) >
   Security Lists > Default* (ou la liste du sous-réseau) → *Add Ingress Rules* : source `0.0.0.0/0`,
   protocole **UDP**, port de destination **9000**. La phrase SRT empêche quiconque d'autre d'envoyer.

### 2. Préparer le serveur

Le système a son propre pare-feu (`firewalld`) qui ne laisse passer que SSH, en plus de la règle du
réseau Oracle : il faut ouvrir le port aux deux endroits. Puis Docker, depuis le dépôt de Docker.

```bash
ssh opc@<ip>
```

```bash
sudo firewall-cmd --permanent --add-port=9000/udp && sudo firewall-cmd --reload
```

```bash
sudo dnf -y install dnf-plugins-core && sudo dnf config-manager --add-repo https://download.docker.com/linux/rhel/docker-ce.repo && sudo dnf -y install docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin && sudo systemctl enable --now docker && sudo usermod -aG docker opc
```

Se déconnecter et se reconnecter pour que le groupe `docker` soit pris en compte.

### 3. Envoyer et lancer le relais

Depuis le Mac, à la racine du dépôt (`COPYFILE_DISABLE` évite les fichiers `._*` de macOS) :

```bash
COPYFILE_DISABLE=1 tar --exclude test/out --exclude .env -czf - -C relay . | ssh opc@<ip> 'mkdir -p relay && tar -xzf - -C relay'
```

Sur le serveur : copier `.env.example` en `.env`, y mettre la clé de stream Twitch et une phrase
SRT (10 à 79 lettres ou chiffres), déposer la boucle dans `relay/loop/loop.mp4` et la musique de
secours dans `relay/music/` (depuis le Mac : `tar -czf - *.mp3 | ssh opc@<ip> 'tar -xzf - -C relay/music'`),
puis :

```bash
cd relay && docker compose up -d --build && docker compose logs -f
```

**Maintenance** : carton `loop/maintenance.mp4` et playlist de `music/`, sans tenir compte d'OBS (chaque passage
relance le relais, Twitch perd l'image quelques secondes) :

```bash
docker compose -f compose.yaml -f maintenance.yaml up -d   # entrer
docker compose up -d                                       # sortir
```

**Dès que le relais tourne, la chaîne est en direct** (sur la boucle). L'arrêter après le stream :

```bash
cd relay && docker compose down
```

L'arrêt et le démarrage automatiques viendront à l'étape 2 (`stream-up.fsx` / `stream-down.fsx`).

### 4. OBS

*Paramètres > Stream* : service **Personnalisé**, serveur :

```
srt://<ip>:9000?mode=caller&passphrase=<phrase>&latency=2000000
```

Clé de stream vide. Dans l'URL d'OBS, `latency` est en **microsecondes** (2 s ici) ; côté relais,
`SRT_LATENCY_MS` est en millisecondes. Réglages vidéo conseillés : 720p30, 2000 à 2500 kbps,
image clé toutes les 2 s.

### 5. Le test qui compte

Lancer un stream de test, le regarder sur Twitch depuis un autre appareil, puis couper le partage de
connexion du téléphone pendant 20 s et le rétablir. Attendu : la boucle apparaît environ 3 s après la
coupure, Twitch ne passe jamais hors ligne, et OBS se reconnecte seul (il retente de lui-même ; sinon,
cocher la reconnexion automatique dans *Paramètres > Avancé*).

Mesuré le 2026-12-19 sur Oracle, OBS depuis le Mac avec une playlist VLC :

- un raté réseau de 1,9 s : la playlist du serveur est montée en fondu, mêlée un instant au direct,
  puis le direct est revenu en fondu 4 s plus tard ;
- une coupure de 63 s du partage de connexion : fondu vers la playlist 1 s après, OBS reconnecté seul,
  entrée propre dès la reconnexion et fondu croisé vers le direct 3 s après ;
- la sortie vers Twitch ne s'est jamais relancée.

Puis, le même jour, la version avec le fondu de l'image et le retard du direct : à la coupure, fondu
croisé fluide du direct vers le carton et la playlist ; au retour, fondu croisé vers le direct.

Le journal (`docker compose logs -f`) horodate chaque événement : `input lost`, `input back`,
`input gap of … ms` (trou dans l'entrée), `input delay` (retard mesuré et décalage appliqué),
`crossfade to rescue in … ms`, `music: playing …`, et les changements d'état de `fallbacksrc`
(relances et leur raison).

## Réglages

Variables de `.env` (valeurs par défaut entre parenthèses) :

| Variable | Rôle |
|---|---|
| `RTMP_URL` | `rtmp://live.twitch.tv/app/<clé>` (obligatoire) |
| `SRT_PASSPHRASE` | phrase de chiffrement SRT, la même dans OBS (obligatoire) |
| `SRT_PORT` | port UDP d'écoute (9000) |
| `SRT_LATENCY_MS` | fenêtre de retransmission SRT (2000) ; à monter si l'image saute sur un réseau mauvais |
| `WIDTH`, `HEIGHT`, `FPS` | format envoyé à Twitch (1280, 720, 30) |
| `VIDEO_KBPS`, `AUDIO_KBPS` | débits envoyés à Twitch (2500, 160) |
| `FALLBACK_TIMEOUT_MS` | silence de l'entrée avant que `fallbacksrc` passe sur son secours interne, caché (2000) |
| `RESTART_TIMEOUT_MS` | délai sans image décodée avant de relancer l'écoute SRT (10000) ; plus court, il coupe une connexion avant sa première image clé (OBS en intervalle automatique en espace 8 à 10 s) |
| `MUX_LATENCY_MS` | marge des mélangeurs (3000) : les données arrivent en retard à la bascule ; sans marge, elles sont jetées. Retarde d'autant l'image sur Twitch |
| `MUSIC_DIR` | dossier de la playlist dans le conteneur (`/music`) |
| `MUSIC_RTP_PORT` | port RTP (L16) du son de secours venu du serveur de musique (`server/`, Pd) ; il remplace alors la playlist ; 0 = la playlist (0) |
| `LOSS_MS` | délai sans données du direct avant le fondu vers la playlist (1000) |
| `STABLE_MS` | durée de direct sans trou, image et son, exigée avant d'y revenir (5000) |
| `MAX_GAP_MS` | trou de l'image ou du son qui remet cette attente à zéro (300) |
| `FADE_IN_MS` | fondu croisé direct → secours à la coupure (1000) |
| `CROSSFADE_MS` | fondu croisé secours → direct au retour (3000) |
| `LIVE_DELAY_MS` | retard volontaire du direct, réserve du fondu à la coupure (`LOSS_MS` + `FADE_IN_MS` + 500, soit 2500) ; plus court, le fondu est écourté ; s'ajoute à la latence sur Twitch |
| `MUSIC_GAIN` | volume de la playlist, 1.0 = tel quel (1.0) |
| `MUSIC_DELAY_MS` | retard du son de Pd du serveur, en plus du décalage du direct : encodage d’OBS et transport SRT, pour qu’il tombe à la même mesure que le son du Mac ; à peu près la latence SRT d’OBS (2000 pour `latency=2000000`) ; valeur de départ, voir `MUSIC_DELAY_FILE` (0) |
| `SCORE_DIR` | dossier des images préparées par `bank/scoreframes.fsx` ; vide = la boucle seule (vide) |
| `SCORE_URL`, `MUSIC_URL` | page de la partition et serveur de musique (`http://127.0.0.1:9180`, `http://127.0.0.1:3000`) |
| `SCORE_DELAY_MS` | temps que met le son de Pd à arriver au relais (150 ; 950 dans `compose.yaml`, à cause de la réserve d'une seconde de Pd, `-audiobuf` dans `server/music.sh` : changer l'une demande de remesurer l'autre) |
| `MUSIC_DELAY_FILE` | fichier relu chaque seconde qui remplace `MUSIC_DELAY_MS` en marche, sans redémarrer (défaut `/state/music-delay-ms`, monté depuis `./state` ; écrit par le dock du Mac par SSH). En direct, la valeur est posée tout de suite (son de Pd muet) ; pendant le secours, au retour suivant au direct |

## Points à surveiller

- **Ne pas laisser tourner le relais** hors des streams : il diffuse la boucle et la playlist en continu.
- **Droits de la playlist** : pour une musique protégée, Twitch coupe le son des VOD ou envoie un
  avertissement DMCA ; ne mettre dans `music/` que de la musique dont on a les droits.
- Oracle peut récupérer une instance gratuite restée **inactive** (processeur sous 20 % pendant 7 jours) ;
  sans gravité ici, l'étape 2 créera et détruira le serveur à chaque stream.
- Trafic sortant : ~1,2 Go par heure de stream à 2,7 Mbit/s, loin des 10 To mensuels gratuits.
