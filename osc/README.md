# Twitch → OSC (Pure Data)

Serveur F# (.NET 10, ASP.NET Core) qui reçoit EventSub + chat Twitch et envoie tout en OSC vers Pure Data.

---

## Démarrage rapide

```bash
cp .env.example .env   # remplir les variables ci-dessous
dotnet run
```

Pour un live (serveur + tunnel ngrok, URL du webhook affichée) :

```bash
bash scripts/start-live.sh
```

- **EventSub** : exposer l'app en HTTPS (ngrok, etc.) et configurer les abonnements EventSub (URL webhook = `https://ton-tunnel/webhooks/twitch`, secret = `TWITCH_WEBHOOK_SECRET`).
- **Page locale** : `http://localhost:3000` → liste des followers, rafraîchir la liste, renouveler le token.

---

## Musique : le serveur joue la banque

Le serveur fait aussi jouer la banque musicale par Pd, avec le moteur de `bank play`
(`bank/lib/Player.fs`, partagé avec l'outil `bank`). Il trouve la banque comme `bank` (`BANK`, sinon
le dépôt voisin `stream-midi`) ; sans banque, le reste du pont marche sans musique.

- **Dans OBS** : le script `obs/scripts/music-server.lua` (OBS > Outils > Scripts) ouvre Pd (`bank pd`)
  puis lance ce serveur au démarrage d'OBS, s'ils ne tournent pas déjà ; journal dans
  `$TMPDIR/music-server.log`.
- **Dock** : *Docks > Docks de navigateur personnalisés*, `http://127.0.0.1:3000/music.html`. La banque
  (filtrable), lecture d'une suite (`28-39 1 12`, `Winter`, mots-clés,
  comme `bank play`), pause, suivant, arrêt, volume général, morceau et mesure en cours.
- **Partition** : source Navigateur d'OBS sur `http://127.0.0.1:9180` (mesure jouée surlignée), ivoire sur noir ;
  `http://127.0.0.1:9180/?theme=light` pour un papier crème. Au démarrage,
  le serveur grave d'avance, une à une, les partitions qui manquent (une minute environ chacune, LilyPond ;
  cache durable dans `~/Library/Caches/bank-score`). Une lecture n'attend jamais : si sa partition manque,
  elle part quand même, la gravure passe devant et la page l'affiche dès qu'elle est prête.
- **Présentation** : source Navigateur sur `http://127.0.0.1:3000/stage.html` (1280 × 720, la taille que le relais envoie à Twitch ;
  la page suit toute autre taille), à la place de la partition, qu'elle contient :
  dessous, le morceau, le passage en cours, ce qui vient et ce que le chat a retenu. Thème sombre ou clair (papier crème) : dans le dock, ou
  les points de chaîne (récompense dont le titre contient « thème »), `!theme` dans le chat (modérateurs et chaîne) ; `?theme=light` dans l'adresse l'impose.
- **Alertes**, sur la même page : follow, abonnement, abonnements offerts, raid, don Ko-fi. Un nom, jamais de montant ; image seule, en fondu lent.
  Elles viennent du serveur qui tient le chat (`server/README.md`) ; la ligne « Alert test » du dock en montre une fausse.
- **Son** : source « Capture audio macOS » sur l'application Pd.
- **La musique ne s'arrête pas** : au démarrage, la musique de fond part en boucle (mouvements dont la
  partition est gravée, sinon tous ceux qui sont prêts) ; une sélection jouée une fois enchaîne dessus ; une erreur de
  lecture (Pd absent…) devient un silence de `SILENCE_SECONDS`, puis le mouvement suivant. Seul Stop fait taire.
- **Onglets du dock** : *Stream* (serveur, délais, chat, thème, alertes), *Practice* (tempo, passages, partition) et *Sounds*
  (sons et mixage par voix). Lecture, volume et liste des morceaux restent toujours visibles ; un point rouge sur *Stream* signale un problème.
  Les morceaux sont rangés par compositeur, puis par œuvre ; un clic ouvre ou replie, un filtre ouvre tout ce qu’il trouve.
  La même liste sert à la partition (bouton « Pieces ») et à la page des spectateurs : un seul code, `bank/cli/src/tree.js` et `tree.css` ;
  chaque page n'y ajoute que ses lignes et ses couleurs (`--tree-hover`, `--tree-soft`, `--tree-playing`).
- **Lire une partition sans jouer** : bouton « Score » de la liste (onglet *Practice*), ou `http://127.0.0.1:9180/?read=<fichier .mid>`.
  Pd n'est pas nécessaire et la vue du stream ne change pas. Les morceaux suivants s'ouvrent dans la même page, même déplacée dans une
  autre fenêtre ; Cmd-clic en ouvre une autre.
- **Changer de son** (onglet *Sounds*) : un clic sur le nom du son ouvre l'arborescence, repliée. *Samples* (sfz, soundfont, piano Ravel) est rangé
  par famille, *Synths* par synthé et catégorie. Le champ au-dessus cherche dans les noms, les dossiers et les étiquettes (`category`, `tags` du catalogue). ◀ ▶ passent au voisin de la même famille ou du même synthé. Si le morceau joue, on l'entend à une mesure suivante ; l'ancien son continue pendant que le plugin s'ouvre.
  La page des spectateurs a le même choix (`soundPicker`, dans `bank/cli/src/tree.js`) ; chaque page n'y met que ses mots.
  Les réglages d’une voix sont des boutons rotatifs, au dock comme dans l’atelier : une classe commune, `Knob` (`bank/cli/src/knob.js`, `knob.css`, `knob.svg`), posée sur un vrai `<input type="range">`.
  Le Moog ne joue qu'une note à la fois : il n'est proposé qu'aux voix sans accords (5 % de notes en accord au plus, `Midi.monophonique`), et le
  serveur le refuse ailleurs. Une version qui l'avait déjà sur une telle voix le garde.
- **Mettre de côté** : un morceau est joué et demandé dès qu'il est prêt (version jouée, licence notée, un son par voix) ; s'il ne l'est
  pas, la liste dit ce qui manque. « Hold », sous la souris, le met de côté : la musique de fond et le chat ne le jouent plus, même s'il
  attendait déjà son tour ; « Release » le reprend. Le dock, lui, peut toujours le jouer. Comme `bank hold` : écrit dans la banque de ce poste, puis
  recopié chez le cerveau. Le commit dans la banque reste à faire. Le bouton n'apparaît que si la banque est un dépôt git.
- **Orchestration par défaut** : « Make default », sous une version ou un essai, en fait celle que le morceau joue quand personne n'en a
  choisi d'autre. Ses auteurs restent cités, au dock et sur le stream (`orchestrated_by` dans le descriptif). L'orchestration d'avant reste
  dans la liste sous « Before », avec la date : la choisir et cliquer de nouveau la remet. Seul le dock la voit, pas le chat ni la page des
  spectateurs. Le bot annonce le changement. Le bouton n'apparaît que si la banque du poste est un dépôt git. En suiveur, le changement s'écrit ici puis
  chez le cerveau ; si le morceau n'est pas le même des deux côtés, ou si le cerveau ne répond pas, rien ne change. S'il l'a fait juste avant une
  coupure, ce poste se remet d'accord avec lui à son retour. Le commit dans la banque reste à faire.
- **Relais** : le dock montre si le relais du serveur diffuse, et l'arrête ou le relance (Stop demande une
  confirmation : la chaîne passe hors ligne). Par SSH, avec `-x` (sans renvoi X11 : sinon `xauth` de
  XQuartz bloque la session et aucune commande ne part).

| Route | Rôle |
|---|---|
| `GET /api/music/bank` | mouvements, numérotés comme `bank list` (`file` : leur nom pour les deux routes des sons) |
| `GET /api/music/state` | état : lecture, mouvement, rang, mesure, pause, volume, erreur |
| `GET /api/music/events` | le même état en SSE, à chaque changement |
| `POST /api/music/play` | `{ "what": "28-39 1 12" }` : remplace la lecture en cours |
| `POST /api/music/pause`, `/next`, `/stop` | pause / reprise, mouvement suivant, arrêt |
| `POST /api/music/play-engraved` | en boucle, la musique de fond (mouvements prêts à partition gravée, sinon tous ceux qui sont prêts) |
| `POST /api/music/volume` | `{ "value": 85 }` : volume général (0-100) |
| `GET /api/music/voices` | voix d'un mouvement (`?movement=<fichier>`, sinon celui qui joue) dans une version (`&arrangement=<n>`, 0 : le morceau de la banque) : son d'origine, entendu, choisi, notes extrêmes ; sons du catalogue et leur étendue |
| `POST /api/music/sound` | `{ "movement": "spring-2-largo.mid", "arrangement": 0, "voice": "solo:", "sound": "flute", "author": "Léo" }` : change une voix (`""` : son d'origine) ; c'est un essai, en mémoire seulement, que `arrangements/keep` enregistre. Au dock, « Keep » et « Discard » restent en haut de l'onglet Sounds tant qu'un essai attend ; « Discard » remet chaque voix comme dans la version de départ, et l'essai s'efface ; « Replace » garde l'essai à la place de la version dont il part, si on en est le seul auteur. « Arrangements » liste toutes les versions gardées |
| `POST /api/music/mix` | `{ "movement", "arrangement", "voice", "level", "reverb", "pan", "echo", "echoType", "echoTime", "echoFeedback", "echoMix", "author", "preview" }` : mixage d'une voix, en écarts avec l'origine : dB (-12 à +6), envoi vers la salle (sur 127), place (-100 à gauche, 100 à droite), écho (sur 100 ; une voix qui le rejoint prend les réglages des autres). `slurOnset`, `slurGap`, `repeatGap` (facultatifs, 0 à 50) : intentions de jeu, en % de la note, pour une voix qui a `play` dans son descriptif ; absents : celles du morceau. Elles s'entendent au départ suivant ou en passant à la version. `preview` : l'entendre sans l'enregistrer. Entendu tout de suite si c'est la version qui joue ; un essai, comme un son. `tone` (facultatif, voix jouées par le synthé Moog, `synth` dans `voices`) : réglages de son autour du preset, `brightness`, `attack`, `length` (-100 à 100), `dynamics`, `glide`, `lfoRate`, `lfoDepth`, `lfoRamp`, `movement` (0 à 100 ; `movement` : le filtre s'ouvre pendant les notes longues, 0 par défaut), `lfoTarget` (`pitch`, `brightness`, `volume`) ; `null` : le preset. Le preset n'est jamais modifié (`bank/SynthTone.fs`) ; un autre son les remet à zéro |
| `POST /api/music/speed` | `{ "value": 80 }` : tempo du mouvement joué, en % (50 à 150) ; gardé quand il se rejoue ou qu'un passage tourne en boucle, le morceau suivant reprend le sien (100, ou celui gardé avec l'arrangement), jamais enregistré. Les coups d'archet restent ceux du tempo normal |
| `POST /api/music/live-tuning` | `{ "on": false }` : autorise ou bloque le réglage en direct par les auteurs (case « Live tuning by authors » du dock, gardée d'un démarrage à l'autre) ; bloquer remet le morceau qui passe comme il est enregistré. `state` donne `liveTuning` et `liveAuthor` |
| `GET /api/music/tempos?movement=spring-1-allegro.mid` | indications de tempo telles qu'on les entend : mesure, temps, texte, valeur dans la battue de la mesure, écrite ou non dans le descriptif (`own`) |
| `POST /api/music/tempos` | `{ "movement", "marks": [{ "bar": 28, "beat": 1, "bpm": 106 }] }` : écrit ces `[[tempo]]` dans un morceau et refait sa version jouée ; `bpm` `null` rend la mesure à la partition. En cas d'écart à la relecture, rien n'est changé |
| `POST /api/music/arrangements/keep` | `{ "id", "author" }` : garde l'essai : il devient un arrangement signé et entre dans la playlist (sauf s'il joue déjà) |
| `POST /api/music/arrangements/make-default` | `{ "id" }` : cette version, ou cet essai, devient l'orchestration par défaut du morceau ; ses auteurs restent cités (poste où est le dépôt de la banque, tempo inchangé). L'ancienne devient une version « Before » (`before` dans la liste). Un suiveur ajoute `sheet`, la trace du morceau chez lui (refusé si elle diffère), et `until`, l'heure après laquelle il a renoncé. Les autres versions du morceau gardent leurs sons et leur mixage ; celle-ci s'en va si elle vient du dock, reste si elle est à un spectateur |
| `GET /api/music/arrangements/default-draft?id=12` | ce que « Make default » écrirait pour cette version : sons, mixage, auteurs, trace du morceau ; lu par le suiveur |
| `GET /api/music/arrangements/sheet?movement=<fichier>` | trace du morceau (descriptif et version jouée), pour comparer deux copies de la banque |
| `POST /api/music/reverb` | `{ "movement", "arrangement", "change", "author", "preview" }` : la réverbération de toutes les voix, de `change` en plus ou en moins (sur 127) ; les écarts entre les voix restent |
| `POST /api/music/echo` | `{ "movement", "arrangement", "type", "time", "feedback", "mix", "author" }` : l'écho de toutes les voix qui en ont, chaque champ facultatif : type (0 digital, 1 analogique, 2 à bande), durée (`"1/8d"` : une division, d pointée, t triolet ; `"350"` : des ms, de 30 à 3000), feedback (0 à 90 %), niveau (0 à 100 %) |
| `GET /api/music/arrangements` | arrangements signés (auteurs, origine, crédits, nombre de lectures), playlist, et l'essai en cours (`trial`, `null` s'il n'y en a pas) |
| `GET /api/music/passages` | passages du descriptif d'un mouvement (`?movement=`, sinon celui qui joue) : rang, mesures, mots, intention, vers ; `state.passage` donne celui qu'on entend |
| `GET /api/music/search?q=` | ce que des mots trouvent (`bank/lib/Meaning.fs`) : morceaux entiers, passages (mesures, durée), arrangements par leurs mots clés |
| `POST /api/music/passage/play` | `{ "movement", "rank", "now", "words" }` : ce passage, tout de suite ou après le morceau en cours. Seul si `words` est vide ; trouvé par ces mots, il continue jusqu'à la fin du morceau et les autres choix suivent, jusqu'à une autre demande |
| `POST /api/music/unask` | `{ "id" }` : retire une demande de la file ; 0 : les autres choix de la dernière demande |
| `POST /api/music/passage/loop` | `{ "movement", "rank", "arrangement" }` : rejoue ce passage sans fin, dans cette version (0 : le morceau de la banque ; un essai convient) ; les changements s'entendent au tour suivant. `rank` 0 : arrête la boucle |
| `POST /api/music/conversation` | `{ "on": true }` : suivre ou non la conversation du chat. Ce qu'elle prépare est dans `GET /api/music/arrangements` (`conversation`) |
| `POST /api/music/conversation/drop` | `{ "movement" }` : pas ce morceau, pendant 30 minutes |
| `POST /api/music/conversation/allow` | `{ "words" }` : lever un refus (« pas de piano »), par ses mots, tels que les donne `conversation.refused` |
| `POST /api/music/conversation/say` | `{ "text" }` : essayer une phrase comme si elle venait du chat |
| `POST /api/music/keywords` | `{ "id", "keywords" }` : mots clés d'un arrangement |
| `POST /api/music/passage` | `{ "rank": 2 }` : aller à ce passage du morceau qui joue, au début d'une mesure |
| `POST /api/music/arrangements/switch` | `{ "id": 1 }` : continuer le morceau qui joue dans cette version (0 : celle de la banque), à une mesure à venir |
| `POST /api/music/arrangements/play`, `/queue`, `/unqueue`, `/remove` | `{ "id": 1 }` : jouer tout de suite, mettre dans la playlist, l'en sortir, supprimer l'arrangement (il n'est plus montré ni joué ; ses auteurs restent cités par ceux qui en descendent) |
| `GET /api/relay/state` | le relais du stream diffuse-t-il ? (par SSH) |
| `POST /api/relay/stop`, `/start` | arrête le relais (chaîne hors ligne) / le relance |
| `POST /api/relay/music-delay?ms=2250` | règle le retard du son de Pd du serveur à la coupure (relais : `MUSIC_DELAY_FILE`), sans redémarrer le relais |
| `GET /api/audio-delay`, `POST /api/audio-delay?ms=300` | tampon audio du Pd de ce poste : gardé dans `state/audio-delay-ms`, donné à Pd par le script OBS à son ouverture (`-audiobuf`), et la partition est retardée d'autant |
| `GET /api/applause`, `POST /api/applause?on=true&volume=50`, `POST /api/applause/test?people=5` | applaudissements (ligne « Applause » du dock) : marche, volume, nombre de viewers lu, essai |
| `GET /api/radio`, `POST /api/radio?on=true&volume=50`, `POST /api/radio/test?kind=comment` | la radio (ligne « Radio » du dock) : marche, volume de la voix, essai (`comment`, `aside` ou `announcement`) |
| `GET /api/pieces`, `POST /api/pieces?volume=70`, `POST /api/pieces/play?id=…`, `POST /api/pieces/stop` | les pièces audio et les clips, joués par `stage.html` (ligne « Audio pieces » du dock) |
| `GET /api/limiter`, `POST /api/limiter?on=false` | limiteur de sortie du Pd de ce poste (case « Limiter » du dock) : coupé, le ratio passe à 1 tout de suite et le reste aux morceaux suivants, choix gardé dans `state/limiter` ; l'écrêtage à −0,2 dB de `pd/sortie.pd` ne se coupe pas |

Applaudissements (`src/Applause.fs`) : après une œuvre jouée jusqu'au bout (toujours si au moins deux de ses mouvements viennent de se suivre, sinon une fois sur trois), autant de personnes qu'il y a de viewers (au plus 60), une seconde après la
dernière note, 3 à 6 secondes ; le morceau suivant attend qu'elles se taisent. Rien hors direct, à zéro viewer, entre les mouvements d'une même œuvre, ni après
un passage ou une voix seule. Le nombre vient de Twitch chaque minute (`/helix/streams`, avec `TWITCH_CLIENT_ID`, `TWITCH_CLIENT_SECRET` et `CHAT_CHANNEL`,
même chat éteint). Les mains sont de vrais claps (`voices/claps` de la banque, découpés d'un enregistrement par `bank/claps.fsx`),
mélangés à chaque fois dans `state/applause` ; sans eux, personne n'applaudit ; réglages dans `state/applause.json`. Un suiveur (`MUSIC_BRAIN`) applaudit en même temps que le cerveau, qui lui dit quand et à combien ; son dock règle ceux du cerveau.

Radio (`src/Radio.fs`) : quand une œuvre a été jouée jusqu'au bout, après les applaudissements, une voix enregistrée dit un commentaire ou un petit fait (une pause
sur deux), puis l'annonce de l'œuvre suivante si elle en a une ; la musique attend qu'elle se taise. Une phrase ne revient qu'après toutes les autres, une annonce
pas avant trois heures. Rien entre les mouvements d'une œuvre, après un passage ou une voix seule, ni pendant une sélection en boucle ; pas d'annonce avant un passage.
Un GO ou un `!next` ne coupe pas la voix ; Stop la coupe, et la case « Radio » coupe la voix sans la musique. Elle parle aussi à zéro viewer.
Les phrases viennent de `voices/voices.toml` dans la banque (dossiers `comments`, `asides`, `asides-cheerful` et `announcements`, les autres ne sont pas lus) ; `before`
y dit quels morceaux une annonce peut précéder : `"Bach/Air"` pour toute l'œuvre, `"Vivaldi/Spring/spring-1-allegro"` pour un seul mouvement.
`ffmpeg` prépare chaque phrase dans `state/radio` (moins de graves et d'aigus, un écho discret, un peu de salle : `sound` dans `Radio.fs`), et Pd la joue avec le lecteur des applaudissements (`/applause/play`). Réglages et phrases déjà dites dans
`state/radio.json`. Un suiveur (`MUSIC_BRAIN`) dit la même phrase que le cerveau, à la même heure, avec les fichiers de sa propre banque ; son dock règle la radio du cerveau.

Pièces audio (`src/Pieces.fs`) : un MP3 (ou FLAC, OGG, AAC) ou un clip (MP4 H.264), décrit par `originals/<dossier>/piece.toml` dans la banque (`title`, `composer`,
`rights`, `sound`, `clip`). C'est `stage.html`, dans OBS, qui le joue, pas Pd : le clip couvre l'écran, un son seul montre le titre. Demandée au dock, une pièce passe
dans la pause entre deux œuvres (après les applaudissements et la voix, qui l'annonce si `voices.toml` a une annonce `before = ["originals/<dossier>"]`), ou tout de
suite si la musique est arrêtée. Elle est applaudie, puis la musique reprend. Next et Stop la coupent ; si la page ne répond plus, la musique repart au bout de 10 s.
Dans OBS, cocher « Contrôler l'audio via OBS » sur la source de `stage.html`. Un suiveur (`MUSIC_BRAIN`) n'en joue pas.

Volume d'ensemble des morceaux (`src/Levels.fs`) : une version jouée du début à la fin, sans pause ni réglage en route, est mesurée (EBU R128, `ffmpeg`) ; à partir de
la lecture suivante elle part à un volume fixe, de −15 à +10 dB. Moyenne visée : de −24 LUFS pour la partition la plus calme à −19 pour la plus forte, sans que ses 400 ms
les plus fortes dépassent −20 à −12 LUFS (même échelle) ni sa crête 0 dB. Changer un son, un volume ou la salle la fait mesurer de nouveau ; en attendant, elle prend le volume d'une version
déjà mesurée du même morceau. Mesures dans `state/levels.json`, un fichier WAV provisoire dans `state/takes` ; un suiveur les lit sans en faire.

---

## Créer l'application sur dev.twitch.tv

1. Aller sur **[dev.twitch.tv/console](https://dev.twitch.tv/console)** et se connecter.
2. **Applications** → **Create Application** (ou **Register your application**).
3. Renseigner :
   - **Name** : un nom sans le mot « Twitch » (ex. `stream2osc`, `osc-trashooters`). Twitch refuse les noms contenant la marque.
   - **OAuth Redirect URL(s)** : l'URL de callback, ex. `http://localhost:3000/oauth/callback` (à reprendre dans `OAUTH_REDIRECT_URI` du `.env`). Si tu utilises ngrok pour la page, mettre la même URL ngrok + `/oauth/callback`.
   - **Category** : « Other » convient.
   - **Client type** : choisir **Confidential** (pas Public), sinon pas de Client Secret.
4. Accepter les conditions (case à cocher) puis **Create**.
5. **Double authentification (2FA)** : Twitch l'exige pour créer ou gérer des applications. L'activer dans les paramètres du compte si ce n'est pas déjà fait.
6. Une fois l'app créée :
   - **Client ID** : visible sur la fiche de l'app → à mettre dans `TWITCH_CLIENT_ID`.
   - **Client Secret** : cliquer sur **Manage** (ou **New secret**) à côté de « Client secret », valider en 2FA si demandé, copier la valeur une seule fois → à mettre dans `TWITCH_CLIENT_SECRET`.

Ensuite : configurer les abonnements EventSub (webhook) et, pour le chat + followers, générer un token OAuth avec les scopes nécessaires (ou utiliser le bouton « Renouveler le token » sur la page locale).

---

## Exposer l'app avec ngrok

Twitch EventSub envoie les webhooks sur une URL **publique en HTTPS**. Ngrok crée un tunnel : une URL publique pointe vers ton serveur local (ex. `http://localhost:3000`).

1. **Compte** : s'inscrire sur [ngrok.com](https://ngrok.com) (offre gratuite suffit).
2. **Authtoken** : dans le dashboard, récupérer ton authtoken puis l'installer une fois :
   ```bash
   ngrok config add-authtoken TON_TOKEN
   ```
3. **Lancer le tunnel** : avec l'app déjà démarrée (`dotnet run`) sur le port 3000 (ou `PORT`) :
   ```bash
   ngrok http 3000
   ```
4. Ngrok affiche une URL du type `https://xxxx-xx-xx-xx.ngrok-free.app`. C'est l'URL de base à utiliser pour Twitch :
   - **Webhook EventSub** : `https://xxxx-xx-xx-xx.ngrok-free.app/webhooks/twitch` (à mettre dans la config de chaque abonnement EventSub).
   - **OAuth** (optionnel) : si tu veux renouveler le token via la page en passant par ngrok, mettre dans la console Twitch et dans `OAUTH_REDIRECT_URI` : `https://xxxx-xx-xx-xx.ngrok-free.app/oauth/callback`.
5. **Note** : en gratuit, ngrok affiche parfois une page « Visit Site » avant d'atteindre ton app. Les serveurs Twitch qui envoient les webhooks peuvent recevoir cette page au lieu du JSON. Si les événements EventSub n'arrivent pas, essayer un autre tunnel (ex. [localtunnel](https://github.com/localtunnel/localtunnel) : `npx localtunnel --port 3000`) ou un plan ngrok qui supprime cette page.

**Le dock n'est pas visible par ngrok** : il n'a pas de mot de passe. Ce qui arrive par un tunnel ne trouve que `/webhooks/twitch` et `/oauth/…`, tout le reste répond 404.

En résumé : `dotnet run` dans un terminal (ou `bash scripts/start-live.sh` qui fait les deux), `ngrok http 3000` dans un autre, puis utiliser l'URL HTTPS ngrok pour les webhooks (et éventuellement OAuth).

---

## Variables d'environnement (.env)

| Variable | Rôle |
|----------|------|
| `TWITCH_CLIENT_ID` | Console Twitch → ton application |
| `TWITCH_CLIENT_SECRET` | Idem (client confidentiel) |
| `TWITCH_WEBHOOK_SECRET` | Tu le génères (ex. `openssl rand -hex 32`), même valeur dans l'abonnement EventSub |
| `PORT` | Port HTTP (défaut 3000) |
| `OSC_HOST` | Où Pd écoute (défaut 127.0.0.1) |
| `OSC_PORT` | Port OSC (défaut 9000) |
| `CHAT_ENABLED` | `true` pour activer le chat |
| `CHAT_CHANNEL` | Nom du canal (sans #) |
| `CHAT_USERNAME` | Optionnel (sinon = canal) |
| `CHAT_OAUTH_TOKEN` | Token OAuth (scopes `chat:read` + `moderator:read:followers`) |
| `CHAT_TOKEN_FILE` | Tokens obtenus par « Connect » dans le dock et renouvelés par le serveur (défaut `state/chat-token.json`) ; passe avant `CHAT_OAUTH_TOKEN`, qui n'est pas renouvelé et expire en 4 h environ |
| `CHAT_COMMAND_PREFIX` | Préfixe des commandes (défaut `!`) |
| `OAUTH_REDIRECT_URI` | URL de callback pour « Renouveler le token » (ex. `http://localhost:3000/oauth/callback`), à déclarer dans la console Twitch |
| `BANK` | Dossier de la banque musicale (défaut : le dépôt voisin `stream-midi`) |
| `PD_REPLY_PORT` | Port où Pd répond (`/lecteur/fin`, `/lecteur/pret`), défaut 9011 |
| `SCORE_PORT` | Port de la vue de la partition, défaut 9180 |
| `ENGRAVE` | `false` : aucune gravure de partition (pendant un stream, LilyPond prend le processeur à Pd) ; défaut `true` |
| `MUSIC_GAP_MS` | Respiration entre deux morceaux, de la dernière note au départ du suivant (défaut 5000 ; 0 : aucune). Un morceau quitté en route garde son fondu |
| `SILENCE_SECONDS` | Silence après une erreur de lecture, avant le mouvement suivant (défaut 10) |
| `MUSIC_AUTOSTART` | `false` : pas de musique de fond au démarrage (défaut `true`) |
| `MUSIC_BRAIN` | Séance avec un cerveau distant (ex. `ws://127.0.0.1:3100/api/music/session`) : ce serveur devient suiveur, son Pd joue ce que joue le cerveau, à la même mesure, et le dock parle au cerveau à travers lui. Vide : ce serveur est le cerveau |
| `MUSIC_TUNNEL` | Suiveur : tunnel SSH vers le cerveau, ouvert et rouvert tout seul (argument de `ssh -L`, ex. `3100:127.0.0.1:3000`, vers `RELAY_SSH`) |
| `MUSIC_BRAIN_BANK` | Suiveur : dossier de la copie de la banque chez le cerveau, sur l'hôte `RELAY_SSH` (défaut `stream-midi`), où le dock recopie une œuvre mise de côté ou reprise |
| `MUSIC_SYNC_WAIT` | Cerveau : attente maximale des suiveurs avant un départ commun, en secondes (défaut 5) ; un suiveur plus lent rejoint en cours de route |
| `MUSIC_MONITOR` | Cerveau : `true` pour mesurer la charge du serveur et les décrochages du son de Pd, montrés dans le dock (Linux seulement ; défaut `false`) |
| `RELAY_SSH` | Hôte SSH du relais du stream (`opc@…`), pour le bouton Stop/Start du dock ; vide = pas de bouton |
| `RELAY_DIR` | Dossier du relais sur cet hôte (défaut `relay`) |

---

## Réception dans Pure Data

L'app envoie en **UDP** vers `OSC_HOST:OSC_PORT` (défaut **127.0.0.1:9000**). Dans Pd : ouvrir une réception OSC sur ce port (ex. `[oscparse]` / `[udpreceive 9000]` selon ton setup).

### Adresses OSC envoyées

| Adresse | Arguments (types) | Quand |
|---------|-------------------|------|
| `/twitch/follow` | `s` user_name | Nouveau follower (EventSub) |
| `/twitch/sub` | `s` user_name `s` tier | Abonnement (EventSub) |
| `/twitch/bits` | `s` user_name `i` bits | Cheer / bits (EventSub) |
| `/twitch/raid` | `s` from_broadcaster `i` viewers | Raid (EventSub) |
| `/twitch/event` | `s` type `s` JSON (payload `event` brut) | Autre événement EventSub |
| `/twitch/chat` | `s` username `s` message | Chaque message du chat |
| `/twitch/command` | `s` username `s` command `s` args | Message du chat commençant par `!` **et** auteur dans la liste des followers |

- **Types** : `s` = string, `i` = integer.
- **Commandes** : un viewer envoie `!bass 80` → Pd reçoit `/twitch/command` avec username, `bass`, `80`. Seuls les **followers** déclenchent `/twitch/command`.

### Résumé pour le patch Pd

- Écouter le port **9000** (ou `OSC_PORT`).
- Routes utiles : `/twitch/follow`, `/twitch/sub`, `/twitch/bits`, `/twitch/raid`, `/twitch/chat`, `/twitch/command`.
- Chaque route a 1 à 3 arguments (strings et/ou int selon le tableau ci-dessus).

---

## Structure du projet

```
twitch/
├── TwitchOsc.fsproj
├── src/
│   ├── Config.fs          # .env + variables d'environnement
│   ├── Osc.fs             # encodage OSC (s, i) + envoi UDP
│   ├── Signature.fs       # vérif HMAC EventSub
│   ├── Events.fs          # EventSub → événement typé → adresse OSC
│   ├── Helix.fs           # API Helix (broadcaster, followers)
│   ├── Token.fs           # token du chat : connexion par code, renouvellement
│   ├── Followers.fs       # liste followers (viewers autorisés)
│   ├── Chat.fs            # chat IRC (TLS) → OSC
│   ├── Alerts.fs          # follows, abonnements, raids (EventSub par WebSocket) et dons Ko-fi, pour la présentation
│   ├── OAuth.fs           # « Renouveler le token »
│   ├── Music.fs           # musique : la banque jouée par Pd (moteur de bank play)
│   ├── Commands.fs        # commandes du chat : !rules, !wishes, !list, !more, !play, !next, !change, !annule (voir server/README.md)
│   ├── Rotation.fs        # musique de fond : ce qui a été joué et ce qui reste, gardés d'une relance à l'autre (state/rotation.json)
│   └── Program.fs         # serveur HTTP, routes
├── wwwroot/               # UI (index.html), dock de musique (music.html), présentation (stage.html)
├── scripts/start-live.sh  # serveur + ngrok
└── pd/                    # tes patches
```

---

## Reprise plus tard

1. `bash scripts/start-live.sh` (ou `dotnet run` + ngrok) pour EventSub.
2. Ouvrir `http://localhost:3000` pour followers + renouveler le token si expiré.
3. Dans Pd : réception OSC sur le port configuré (`OSC_PORT`), brancher les adresses ci-dessus.
