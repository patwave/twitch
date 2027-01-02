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

- **Sept plugins, libres : le Moog** (CA-72, GPL 3), **le Wurlitzer** (OpenWurli, GPL 3) **et cinq de Wright Instruments** (MIT, `synths/wright`). `BANK_VST` (`compose.yaml`) nomme les plugins du serveur ; tout autre son VST joue son repli
  (`fallback` dans `instrumentation.toml` : le Ravel devient le Salamander) ; `BANK_VST=false` : aucun plugin. Il leur faut un écran, même
  virtuel (Xvfb, lancé par `music.sh`). Mesuré sur Oracle le 2026-12-28 : quatre Moog, 42 % d'un cœur et 240 Mo ; huit, environ un cœur.
  Ils se compilent sur le Mac (Docker), `server/build-synth.sh moog`, `wurlitzer` ou `wright`, puis se recopient dans `~/twitch/server/vst3`.
- **Synthés par morceau** : quatre par cœur du conteneur (`cpuset`) en plus de celui de Pd, donc quatre avec deux cœurs, huit avec trois. Au-delà, les voix
  les moins en vue jouent leur repli ; la batterie ne compte pas. Le compte se fait au lancement ; `SYNTH_LIMIT` l'impose :
  huit sur Oracle depuis le 2027-01-02 (`compose.yaml`), pour rester plus près du son du Mac.
  Mesuré sur Oracle le 2026-12-29, relais arrêté, au tutti de la mesure 224 du concerto de Beethoven : douze synthés de quatre sortes, 63 % de charge et aucun trou une fois lancés.
  Les ouvrir a fait perdre 0,5 s, tenue par la réserve de son ; une fois, avec huit, 2 s : la réserve n'a pas suffi et le son s'est troué. Aucune limite sur un poste sans `BANK_VST` (le Mac).
- **Pas de gravure** (`ENGRAVE=false`) : LilyPond n'est pas installé ; la partition reste sur le Mac.
  Pour que la vue du serveur trouve les partitions : `bank scores <dossier>` sur le Mac (une dizaine de Mo pour 63 mouvements), copié dans
  `/root/.local/share/bank-score/svg` du conteneur (pas encore monté). Le serveur les reconnaît tant que sa banque a les mêmes sources.
- **ELSE** compilé dans l'image (Ubuntu ne l'empaquette pas, la version deken n'a pas de binaires Linux
  arm64), version 1.0 rc14 comme sur le Mac ; son ffmpeg embarqué ne se construit pas et ne sert pas.
- **JACK, pilote dummy** : l'horloge audio de Pd sans carte son. ffmpeg lit JACK et envoie en RTP
  (GStreamer d'Ubuntu 26.04 n'a pas d'élément JACK). Si le conteneur s'arrête, le relais ne reçoit plus de
  paquets et le secours se tait, sans couper la diffusion.
- **Temps réel, sur ses propres cœurs** : JACK (FIFO 70), ses clients (65) et le fil principal de Pd (92,
  posé par `chrt` dans `music.sh` : le paquet n'a pas `pd-watchdog` ; la même priorité que les fils de calcul de
  vstplugin~, avec qui il partage un verrou à attente active : à 60, il s'est bloqué pour de bon) passent devant tout le reste. Sans cela,
  le moindre concurrent faisait décrocher le son ; avec, ce sont eux qui affamaient le relais quand ils
  partageaient ses cœurs (entrée SRT par à-coups, direct qui ne revenait plus). D'où `cpuset: "0,1"` ici et
  `"2,3"` pour le relais. Le conteneur reçoit `SYS_NICE`, `rtprio`, `memlock` et 256 Mo de `/dev/shm` (avec les
  64 Mo par défaut de Docker, JACK plante en « Bus error »).
- **Une seconde de réserve de son** (`-audiobuf`, `AUDIO_BUFFER_MS`) : ouvrir un instrument bloque Pd, et le son
  coupait à chaque changement de morceau (jusqu'à 0,5 s d'affilée, 1,1 s en tout, avec les 25 ms par défaut). Le son du serveur
  sort d'autant plus tard : le décalage réglé dans le dock doit baisser de la même durée.
- **`music.sh` est monté**, pas copié dans l'image : le changer ne demande qu'un redémarrage.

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
4. Image et conteneur, sur le serveur, **hors direct** : même cantonnée aux cœurs 2 et 3, une construction fait
   décrocher le son (30 décrochages en 3 min le 2026-12-20, surtout au chargement de l'image) :
   `cd ~/twitch && DOCKER_BUILDKIT=0 docker build --cpuset-cpus=2,3 -f server/Dockerfile -t twitch-music .`
   puis `cd server && docker compose up -d`.
5. Relais : `MUSIC_RTP_PORT=5004` dans `~/relay/.env`, puis reconstruire le relais.

`ssh -x` partout : sans lui, le renvoi X11 du Mac (xauth de XQuartz) bloque la session.

## Piloter

Tunnel depuis le Mac, puis le dock comme en local : `ssh -x -N -L 3000:127.0.0.1:3000 opc@<ip>`
(le dock d'OBS sur `http://127.0.0.1:3000/music.html`, après avoir arrêté le serveur de musique du Mac).

## La page des spectateurs

« L'atelier des arrangements » : un spectateur se connecte avec Twitch, choisit un morceau, ses instruments et le mixage, puis enregistre ou envoie. Enregistré, l'arrangement va dans « Mes arrangements », sans file ni annonce Une page restée ouverte pendant une installation qui change l'atelier affiche un bandeau « Recharger » (en-tête `X-Page`, empreinte des fichiers de la page) ; le brouillon est gardé.
(une version modifiée garde la place de l'ancienne si elle attendait) ; il s'envoie plus tard, tel quel. Envoyé, il passe juste après le morceau en cours ; une ligne l'annonce dans le chat. Un seul en attente par personne (le nouveau passe ;
l'autre reste dans « Mes arrangements ») ; il faut suivre la chaîne. Une voix jouée au Moog a son volet « Minimoog » (brillance, attaque, durée, glissé, mouvement des notes longues ; vibration : force, vitesse, rampe, ce qui vibre),
gardé avec l'arrangement. Le compte de la chaîne (`CHAT_CHANNEL`) retrouve aussi ceux du dock dans « Mes arrangements » ; « Modifier » y rouvre un arrangement dans l'établi, enregistrer ou envoyer remplace alors l'ancien, qui s'en va avec son MP3 (partir d'une version par « Partir de » en crée une autre) ; les nuances ne se règlent qu'au dock. La photo du Minimoog (`osc/page/moog.webp`, détourée) est de 1904.CC,
CC BY 4.0, prise au SMEM : https://commons.wikimedia.org/wiki/File:Minimoog_Model_D_Synthesizer_at_SMEM_Playroom.jpg. Celle du Wurlitzer (`wurlitzer.webp`, détourée) est de doryfour, CC BY-SA 2.0 : https://commons.wikimedia.org/wiki/File:Wurlitzer_Electronic_Piano_200A,_Museum_of_Making_Music.jpg. Celle de l'orgue (`organ.webp`, détourée) est de Lutki, CC BY-SA 4.0 : https://commons.wikimedia.org/wiki/File:Portativ_(Orgelmuseum_Bad_Belzig).jpg. Le dock le montre comme les autres et peut le supprimer.

**Simple ou Automation.** La page s'ouvre en mode simple. L'automation (`osc/page/automation.js`, écran d'au moins 760 px) étale le morceau mesure par mesure : une courbe de tempo, et pour chaque voix une courbe au choix
(volume, réverbération, place, écho, et les réglages simples de son synthé, sauf ceux à positions fixes, les nuances, le mouvement et ce qui vibre) et ses instruments, qui peuvent changer en cours de route. Un clic pose un point, on le tire, un double-clic l'enlève ; au clavier, les flèches et Suppr. Une courbe s'ajoute au réglage simple : bouger le bouton la déplace en entier.
Limites, vérifiées par le serveur (`Music.CourbesBornees`) : 64 points par courbe, tempo entendu entre 50 et 150 % ; les instruments changent à six mesures au plus, à douze secondes d'écart, pas dans les onze premières secondes ni les vingt et une dernières.
Une version dont les instruments changent en route n'a pas de MP3 à télécharger, et une version avec des courbes ne peut pas devenir celle du morceau (« Make default »).
Oracle et le Mac doivent avoir le même code : un suiveur d'avant les courbes ignore celle du tempo et se décale.

```
Internet ──443──► conteneur page : Caddy (HTTPS) ──fichier socket──► conteneur music : page (osc/src/Page.fs)
                                                                     le dock (port 3000) n'est pas joignable par là
```

Protections :
- **Caddy seul est ouvert à Internet**, dans un conteneur en lecture seule, sans droits, sans secret, sur un autre réseau que la musique. Il ne
  partage avec elle qu'un fichier socket, derrière lequel il n'y a que les actions de la page.
- **Connexion chez Twitch, sans aucun droit demandé** : le mot de passe n'est jamais vu ici, et le token est révoqué dès que le compte est connu.
  Séances de 12 h en mémoire, cookie inaccessible au JavaScript et aux autres sites.
- **Presque rien à écrire** : on choisit parmi les morceaux validés, leurs voix et les sons du catalogue ; tout est revérifié sur le serveur. Seuls les
  mots clés sont libres : réduits à douze mots simples, ils ne s'affichent que pour leur auteur et dans le dock ; la recherche
  de la page s'en sert, donc ils ne sont pas secrets.
- **Limites** : 240 requêtes par minute et 6 connexions en 10 min par adresse, 6 envois, 30 enregistrements ou retouches et 10 téléchargements en 10 min par compte (un
  téléchargement à la fois, 6 pour tout le monde), corps de 16 Ko au plus.
- Aucune bibliothèque extérieure dans la page, et le navigateur a l'ordre de n'en charger aucune (Content-Security-Policy).

Mise en service (le chat doit être connecté sur ce serveur, c'est lui qui connaît les followers) :

1. Un nom de domaine qui pointe vers l'adresse du serveur (Caddy obtient seul le certificat).
2. Ports 80 et 443 en TCP, ouverts dans la *Security List* d'Oracle et dans le pare-feu du serveur ; aucun autre.
3. Fermer aux conteneurs l'adresse des métadonnées d'Oracle, qui décrit la machine (à refaire à chaque démarrage du serveur) :
   `sudo iptables -I DOCKER-USER -d 169.254.169.254 -j DROP`
4. `PAGE_HOST=<nom>` dans `~/twitch/server/.env`, puis `docker compose --profile page up -d`.
5. Vérifier : `https://<nom>/` montre la page, `https://<nom>/music.html` et `https://<nom>/api/music/state` répondent 404.

Fermer la page sans toucher à la musique : `docker compose stop page`.

### Choisir la version d'un morceau

Un changement d'instrument prévu sur « L'heure qui vient » ne vaut que pour ce morceau, et tombe sur la mesure choisie : le cerveau l'annonce une quinzaine de
secondes avant aux postes qui le suivent (`swap` dans l'état partagé, `osc/src/Session.fs`), et chacun le fait à cette mesure. À la première, le morceau part
directement avec ces instruments. Seuls les modérateurs et la chaîne enlèvent un morceau de la suite, même venu tout seul : la musique de fond et les mots du
chat ne le ramènent pas avant une heure ; une demande, si.

Un instrument choisi pour la première mesure est pris en compte d'avance : les synthés s'ouvrent une seule fois. S'il est choisi pendant que le morceau
attend son départ, le lecteur le recharge dans le silence, après une seconde sans nouveau choix ; on peut alors changer d'avis une fois par instrument, pas plus,
et les autres restent libres. Une fois le départ donné : « trop tard ». Douze changements en attente par personne ; la chaîne et les modérateurs n'ont que les
plafonds communs, 30 par morceau et 200 en tout.

Sur « L'heure qui vient », « Ajouter un morceau » propose aussi les versions des spectateurs (les 30 dernières de chaque morceau) ; la recherche
trouve leurs auteurs et leurs mots clés. Mêmes conditions et même délai que `!play`. Une version attend une seule fois ; retirée avant son tour,
elle est sautée.

Une version qui change d'elle-même en route (automation de l'atelier) montre ses courbes et ses changements d'instruments sur « L'heure qui vient », à
lire seulement. « Ouvrir dans l'atelier » y mène avec le morceau et la version déjà choisis (`?movement=…&version=…`).

### Télécharger un arrangement

`DOWNLOADS=true` dans `server/.env` : chaque arrangement joué en entier se télécharge en MP3 dans l'atelier pendant 7 jours, pour toute personne
connectée. Pd écrit la platine qui le joue (`/lecteur/record`), donc sans le morceau suivant ; ffmpeg l'encode ensuite, au plus bas de la priorité
(4 minutes de son : environ 3 s de calcul sur Oracle, mesuré le 2026-12-24). Une pause, un passage, un `!next` ou un changement en route : rien n'est gardé.

- Fichiers dans `state/downloads/`, 1 Go au plus ; rien ne s'enregistre s'il reste moins de 2 Go sur le disque. Un arrangement supprimé emporte le sien.
- Crédits dans le fichier : compositeur, arrangeurs, saisie de la partition, sons, salle ; une partition CC BY-SA impose la même licence au MP3.
- Refusé si tous les plugins sont permis (`BANK_VST` absent) : le rendu d'un plugin fermé ne peut pas se redistribuer. Celui du Moog et du Wurlitzer, oui.


### Régler son arrangement pendant qu'il passe

L'auteur d'un arrangement voit un encadré dans l'atelier quand son morceau passe : volume, réverbération, place, réglages du Moog et tempo
(50 à 150 %), entendus aussitôt côté serveur, avec le retard du stream côté spectateur (la page le dit). Les instruments ne changent pas en route.

- « Fermer » demande quoi faire de ce qui a changé. Rien n'est enregistré avant « Garder ces réglages », qui modifie son arrangement (même numéro, tempo compris) ; « Revenir à l'ancienne version »,
  une heure sans réponse ou un redémarrage du serveur : l'arrangement reste comme il était.
- Seul le compte qui l'a envoyé peut le régler ; le compte de la chaîne règle ceux faits au dock.
- La page envoie la dernière position des curseurs, dix fois par seconde au plus ; `/api/live` a son propre compteur, large, pour ne rien refuser à
  un curseur. Le lecteur prend un ordre toutes les 100 ms environ : seule la dernière position attend, sinon le retard s'accumulait (mesuré).
- Un curseur bougé au dock (mixage, tempo) prend la main jusqu'à la fin du morceau. La case « Live tuning by authors » du dock bloque tout.
- Un morceau réglé en direct ne donne pas de MP3 ; un arrangement gardé avec un autre tempo en donne un à ce tempo à sa prochaine lecture entière.

## Le Mac suit le cerveau

Le serveur de musique d'Oracle est le **cerveau** : il décide quoi jouer. Celui du Mac le **suit** : son Pd
(avec les VST) joue le même mouvement, à la même mesure, et sa vue montre la partition. Pendant une coupure du
téléphone, le Pd du serveur, qui jouait la même chose en silence, prend la suite sans saut (voir
`osc/src/Session.fs` pour le protocole).

Dans `osc/.env` du Mac :

```
MUSIC_BRAIN=ws://127.0.0.1:3100/api/music/session
MUSIC_TUNNEL=3100:127.0.0.1:3000
```

Le serveur du Mac ouvre alors le tunnel SSH lui-même (vers `RELAY_SSH`, rouvert après une coupure) et
relaie le dock vers le cerveau : rien ne change dans OBS. Une liaison coupée laisse le Mac finir son mouvement ;
à la reconnexion, s'il est toujours au bon endroit, il continue sans couper, sinon il rejoint à quelques
mesures devant la mesure du cerveau.

Le son du Mac arrive au relais en retard (encodage d'OBS, SRT, décalage du direct) : le relais retarde le son
de Pd du serveur du décalage du direct plus `MUSIC_DELAY_MS`, la part fixe. Elle vaut à peu près la latence
SRT réglée dans OBS (`latency=2000000` dans l'adresse, soit 2 s) : avec `MUSIC_DELAY_MS=2000`, l'écart restant
à la coupure est presque imperceptible (essai du 2026-12-20). Le dock la règle en marche (− / +, pas de 50 ms) :
elle est écrite dans `~/relay/state/music-delay-ms`, que le relais relit chaque seconde.

Le son de Pd du Mac doit arriver dans OBS par un périphérique virtuel, pas par la capture d'application
(« Capture audio macOS »), qui l'a rendu plus faible et faux à côté de celui du serveur. Pd sort sur
BlackHole 2ch (choisi et enregistré dans ses préférences audio, à 48 kHz) ; OBS le prend en « Capture
d'entrée audio », avec l'écoute (« Écouter et sortir ») vers la sortie habituelle.

## Redémarrer pendant un stream

`./restart.sh`, dans `~/twitch/server`, attend la fin du morceau et redémarre dans le silence. Le bot prévient le chat avant, et le dit quand la
musique est revenue. « L'heure qui vient » et l'atelier l'annoncent aussi, dès la demande et pendant la coupure (en-tête `X-Restart`, `osc/page/api.js`), et
personne n'est déconnecté (`state/sessions.json` : l'empreinte des jetons, 12 heures au plus). Pour installer une version, tout copier à côté d'abord, puis donner l'échange en argument :
`./restart.sh 'mv brain brain.old; mv brain.next brain'`. Après une relance d'une heure au plus, voulue ou non, le cerveau reprend le morceau coupé et
les demandes en attente (`state/pending.json`, `state/rotation.json`) ; un morceau coupé deux fois de suite est sauté.

## Le chat Twitch

Le cerveau peut tenir lui-même la connexion au chat, Mac éteint compris. Un token Twitch dure environ 4 h : le
serveur obtient le sien par un code à approuver, puis le renouvelle seul (`osc/src/Token.fs`).

1. Sur le serveur, `~/twitch/server/chat.env` (`chmod 600`) : `CHAT_ENABLED=true`, `CHAT_CHANNEL`,
   `CHAT_USERNAME`, `TWITCH_CLIENT_ID`, `TWITCH_CLIENT_SECRET`. Pas de `CHAT_OAUTH_TOKEN`.
2. `docker compose up -d` dans `~/twitch/server` (le son de secours s'interrompt le temps du redémarrage).
3. Sur le Mac, `CHAT_ENABLED=false` dans `osc/.env`, puis relancer le serveur de musique : son dock et sa page
   des followers passent alors par le cerveau. Un seul des deux tient le chat.
4. Dans le dock, « Connect » à la ligne Chat : entrer le code sur twitch.tv/activate avec le compte de la chaîne
   (un autre compte est refusé). Les tokens vont dans `~/twitch/server/state/`, qui survit aux redémarrages.

Le code donne aussi le droit d'écrire dans le chat (`chat:edit`), pour les réponses aux commandes ; un accès obtenu
sans ce droit reste en écoute seule, et le dock propose de se reconnecter.

| Commande | Qui | Effet |
|---|---|---|
| `!help`, `!commands` | tous | la liste des commandes, et l'adresse de l'atelier des arrangements quand la page est ouverte au public (`PAGE_HOST`) |
| `!rules` | tous | les règles du chat en un message (texte entier : `osc/chat-rules.md`) |
| `!wishes` | tous | la liste de vœux (`osc/wishes.md`) : objectif de l'année, montant reçu, page de dons ; muette sans `state/wishes.json` |
| `!list` | tous | les compositeurs, avec leur nombre de morceaux |
| `!list <mots>` | tous | les morceaux qui contiennent ces mots (compositeur, œuvre, titre ; sans accents), avec leur numéro |
| `!list <pseudo>`, `!list @pseudo` | tous | les versions de ce spectateur, trois par message, avec la commande à taper pour chacune (`!play v12`) ; sans `@`, seulement si aucun morceau ne correspond |
| `!list versions` | tous | toutes les versions des spectateurs |
| `!play v<numéro>` | followers, modérateurs, chaîne | joue cette version à son tour, aux mêmes conditions que `!play` |
| `!more` | tous | la suite de la dernière liste |
| `!play <numéro>` | followers, modérateurs, chaîne | joue ce morceau, puis la musique de fond reprend (œuvres au hasard, les dernières jouées en dernier) |
| `!play <mots>` | followers, modérateurs, chaîne | à la fin du passage qu'on entend, ou à la première mesure après 15 s d'attente (après le morceau si c'est un arrangement ou un choix du dock) : un passage qui raconte cela (`!play orage`, `!play vivaldi chasse`, les mots se cumulent ; ceux que la banque ne connaît pas sont laissés de côté, et la réponse dit ce qui a été compris), puis la fin de son morceau et les autres choix, jusqu'à une autre demande ; ou un morceau par son titre ou son compositeur ; rien trouvé, la musique continue |
| `!next` | followers, modérateurs, chaîne | passe au morceau suivant |
| `!annule` (ou `!cancel`) | tous | annule la dernière chose que le bot a comprise de soi (phrase du chat, `!play`, refus, `!change`, un changement prévu sur la page, un arrangement envoyé depuis l'atelier : il sort de la file et reste enregistré) ; encore une fois : celle d'avant. Un morceau déjà parti continue. `!annule @pseudo` : modérateurs et chaîne. Gardé douze heures ; une demande, un changement prévu ou un envoi s'annule encore après une relance du serveur (`osc/src/Undo.fs`, `state/undo.json`) |
| `!change`, `!change <instrument>` | tous | les instruments qu'on peut remplacer, et par quoi (`osc/src/Swaps.fs`) |
| `!change <instrument> <numéro ou nom>` | followers, modérateurs, chaîne | ce son à la place de l'instrument dès le prochain morceau, jusqu'à un autre choix ou l'arrêt du serveur ; 30 s entre deux choix. Une voix que le son ne peut pas jouer (note hors de son étendue, accords au Moog) garde le sien. Les arrangements et ce qu'on met en boucle au dock ne changent pas ; rien n'est écrit dans la banque |
| `!tempo`, `!echo`, `!open`, `!change … direct`, `!change … mesure 40` | tous | retirées : le bot donne l'adresse de la page « L'heure qui vient », où l'on règle un morceau |
| `!change <instrument> normal`, `!change normal` | followers, modérateurs, chaîne | rend son son à l'instrument, ou à tous |
| `!theme clair`, `!theme sombre` | modérateurs, chaîne | change les couleurs de la présentation, en fondu ; `!theme` seul dit le thème actuel |

`state/wishes.json`, tenu à la main et relu à chaque demande (sans adresse en https, la commande se tait) :

```json
{ "url": "https://…", "wish": "un an de serveur plus puissant", "goal": 400, "received": 0, "year": 2027 }
```

### Alertes de la présentation

Le même accès reçoit les follows, les raids et les abonnements (EventSub, connexion sortante : rien à ouvrir). Les abonnements demandent le droit
`channel:read:subscriptions`, les points de chaîne `channel:read:redemptions` : après la mise à jour, se connecter une fois de plus depuis le
dock (« Connect » à la ligne Chat).

Couleurs de la présentation contre des points de chaîne : créer la récompense sur Twitch (tableau de bord > Récompenses des spectateurs), avec le
mot « thème » dans son titre. « Changer le thème » l'inverse ; « Thème clair » ou « Thème sombre » en choisit un. Y cocher « Ignorer la file
d'attente » et mettre un temps de recharge d'une minute au moins : des changements répétés fatiguent les yeux. Il faut une chaîne affiliée.

Dons Ko-fi : sur ko-fi.com/manage/webhooks, adresse `https://<PAGE_HOST>/api/kofi` ; copier le jeton de vérification (Advanced) dans
`KOFI_TOKEN=` de `chat.env`, puis `docker compose up -d`. Sans jeton, cette route n'existe pas. Le nom s'affiche si le message est public chez
Ko-fi, sinon « Quelqu'un » ; montant, message et adresse ne sont ni gardés ni écrits au journal.

On peut aussi refuser (« pas de piano », « vivaldi sauf l'hiver ») : c'est écarté 30 minutes, ou jusqu'à ce que tout le reste ait été joué. Un arrangement qui n'a plus l'instrument refusé reste permis, et passe d'abord.

Sans commande, une phrase qui contient le mot « bot » compte aussi : avec un titre, un compositeur ou un mot comme « orage », elle prépare un des
morceaux suivants (interrupteur « Answer “bot” in the chat » du dock). Sans « bot », c'est du bavardage, sans effet. Une simple phrase ne coupe jamais le morceau en cours : ce qu'elle
demande attend sa fin. Un `!play`, lui, prend la place de la musique de fond après 20 s au moins, et d'un morceau que quelqu'un a voulu après 60 s. Le bot répond tout de suite au premier
qui parle d'un sujet, et dit ce qui vient : le stream a jusqu'à 30 s de retard sur le chat. L'analyse se fait sur le serveur, avec des
listes de mots, sans IA générative ; les messages ne sont pas gardés.

Morceaux validés seulement. 30 s au moins entre deux changements demandés par les followers ; les modérateurs et la
chaîne passent outre. Musique arrêtée au dock : seule la chaîne peut la relancer (`osc/src/Commands.fs`).

Sans webhook sur le serveur, la liste des followers est relue toutes les 5 minutes.

## Surveiller la charge

Le cerveau mesure la charge du serveur (`MUSIC_MONITOR=true`, mis par le Dockerfile) : processeur, part du
conteneur et de Pd, fréquence réelle de JACK, et les décrochages du son de Pd (silence brutal d'au moins
256 échantillons, relevé par un client JACK « watch »). Le dock l'affiche sous le morceau en cours (deux
minutes d'historique) ; l'API est `GET /api/music/server`. Pour essayer avec moins de cœurs, sans redémarrer :
`docker update --cpuset-cpus 0 server-music-1` et `docker update --cpuset-cpus 1 relay-relay-1` (un cœur
chacun, comme sur une instance Always Free à 2 OCPU : direct stable, ~50 % par cœur, essai du 2026-12-20) ;
`0,1` et `2,3` pour revenir.
