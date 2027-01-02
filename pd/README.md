# pd — moteur audio Pure Data

Pd 0.55-1, avec ELSE (objets appelés en `else/…`). Pd est le seul moteur audio : il charge, joue, rend
le son et mixe. Il ne lit aucun fichier de configuration : tout lui arrive par message OSC, envoyé par
le F# (`bank play` pour l'écoute, le pont `osc/` pendant le stream). Aucun chemin en dur : les
fichiers arrivent par message, la soundfont par un `declare -path` relatif au patch.

## Ouvrir

`stream.pd`, la seule racine à ouvrir : il allume le DSP et règle le volume de `[else/out~]` à 0,85.
`bank pd` l'ouvre, en application (`open -a`) : OBS peut alors capturer le son de Pd seul (« Capture audio macOS ») ; lancé directement, le binaire n'apparaît pas dans sa liste. Les options pour Pd passent par `-pdarg` et ne valent qu'au lancement. OBS ne liste que les applications dont une fenêtre est visible, et Pd ouvre les siennes sur le bureau actif : le script `obs/scripts/music-server.lua` (OBS > Outils > Scripts) lance `bank pd` au démarrage d’OBS, sur son bureau, si Pd ne tourne pas déjà, puis le serveur de musique (`osc/`, voir son README). Il prend `Pd-vst.app` s'il existe (copie de Pd re-signée avec l'autorisation
`com.apple.security.cs.allow-unsigned-executable-memory`, sans laquelle la protection PACE des plugins UA tue
Pd au chargement ; `vstplugin~ -p` ne la contourne pas), sinon le Pd le plus récent ; `--pd` ou `$PD` pour
en choisir un autre, les autres options passent à Pd. `bank vst-clean` vide le cache de recherche de
`vstplugin~` : le lecteur ouvre ses plugins par leur fichier, sans recherche.
Puis :

```sh
bank play Winter
```

Clavier dans le terminal : espace pause, `n` suivant, `q` arrêt, `+` / `-` vitesse, `v` / `V` volume général,
`c` / `C` seuil de compression (pas de 1 dB), `r` / `R` ratio (1, 2, 3, 4, 6, 8, 12, 20 ; 1 = aucune). Ces réglages de
sortie valent pour la séance : `bank play` les remet à leur valeur de départ (`--volume 85`, `--threshold -3`,
`--ratio 20`).
Réglage des voix : flèches gauche / droite pour choisir une voix, haut / bas pour son volume, `<` / `>` pour
changer son son, `m` (ou `1`-`9`) pour la couper, `s` pour enregistrer son et volume de chaque voix, et la vitesse, dans le
descriptif du mouvement. `bank play` règle le volume général à 85 au départ (`--volume`). Voir `bank/README.md`. Les cases de `[lecteur]` coupent aussi une voix et affichent son instrument.

## Patchs

```
stream.pd                    racine
 ├ [osc.entree 9000]         netreceive → oscparse → list trim
 ├ [route lecteur] → [lecteur]
 │   ├ route charger … panique, un sous-patch par commande
 │   ├ [pd sequence]         else/midi → [pd decodage] (octets → type canal d1 d2) → voix :
 │   │                       notes, contrôleurs (sauf 91) et pitch bend ; le reste est ignoré
 │   ├ [pd vers.voix]        envoie chaque message à la voix de son canal
 │   ├ [voix $0 1…16]        programme, coupure, nom affiché ; [pd instrument] : un else/sfz~ (son SFZ), ou une boîte VST commune ([pd vers.boite])
 │   ├ [vst $0 1…7]          boîtes VST communes aux voix : un vstplugin~ dans son processus, éteinte quand aucune voix ne la prend
 │   │                       ou une else/sfont~ propre à la voix ([pd sfont], ouvre la soundfont 0 / 1 de /lecteur/voix si elle change),
 │   │                       sortie sèche (throw~ $0.sec.*) et envoi vers la salle (throw~ $0.salle.*).
│   │                       À chaque chargement : étiquette = numéro de canal, voix rétablie
 │   ├ [pd synthese]         chaque message part vers la voix de son canal, selon la table $0.soundfont.par.canal (remplie par
 │   │                       /lecteur/voix) : 0 / 1 vers sa sfont~ ([pd vers.sfont], canal gardé), 2 vers son sfz~ ou son plugin
 │   │                       ([pd vers.sfz], canal retiré) ;
 │   │                       [pd voix.sfz] : voix sèches + salle commune (gain 0,3, puis deux else/conv~ par la réponse impulsionnelle de la salle, [pd reponse] la charge)
 │   │                       [pd record] : writesf~ sur la sortie de la platine (/lecteur/record)
 │   ├ [echo $0]             un écho commun aux voix (/lecteur/echo), éteint tant qu'aucune n'en veut ; il rend dans les sorties sèches et la salle
 │   ├ [pd gain]             volume d'ensemble du morceau (/lecteur/gain), après [pd record]
 │   └ [pd silence]          ctl 123 / 120 sur les 16 canaux
 ├ [pd volume]               /sortie/volume, /sortie/dsp et /sortie/compression ; au chargement DSP allumé, volume 0,85
 ├ [sortie $0]               gain de 10 dB, puis limiteur ([limiter.stereo~] : baisse le son 5 ms avant la pointe ; clip~ en secours) → else/out~, visible en graph-on-parent ;
 │                           le volume arrive par [r $1.volume.sortie] sur l'entrée gauche de out~ ;
 │                           seuil et ratio par [r $1.compression.sortie]
 ├ [pd applause]             /applause/play et /applause/stop : un WAV joué à côté des platines, vers [sortie]
 └ /lecteur/fin, /lecteur/pret → [oscformat] → [osc.sortie localhost 9011]
```

## Contrat OSC

Entrée, UDP 9000 :

| Adresse | Arguments | Effet |
|---|---|---|
| `/lecteur/deck` | — | passe sur l'autre platine (deux `lecteur` dans `[pd platines]` de `stream.pd`) : les messages suivants la préparent pendant que la première joue encore ; à envoyer avant `charger` |
| `/lecteur/release` | — | l'ancienne platine lève la pédale, relâche ses notes et résonne dans sa salle, puis cesse de calculer une fois sous −60 dB ; à envoyer juste avant `/lecteur/lecture 1`. Quand rien ne suit (Stop), `deck` puis `release`, deux fois, endorment les deux platines (`Player.endormir`) |
| `/lecteur/charger` | `s` chemin absolu du `.mid` | arrête, remet le synthé à zéro, ouvre |
| `/lecteur/soundfont` | `i` 0 / 1, `s` fichier | déclare la soundfont 0 ou 1 (cherchée dans `stream-midi/soundfonts` par le `declare`) ; chaque voix qui la prend l'ouvre dans sa propre `[sfont~]` à `/lecteur/voix` (une copie en mémoire par voix : FluidR3 pèse 141 Mo) ; `bank play` les envoie au démarrage |
| `/lecteur/voix` | `i` canal, `i` programme (0-127 ; le F# compte en GM 1-128 et retire 1), `i` banque, `s` nom, `i` soundfont 0 / 1, ou 2 pour le `sfz~` de la voix | instrument d'une voix (après `charger`) |
| `/lecteur/sfz` | `i` canal, `s` fichier `.sfz` | charge un instrument SFZ dans le `sfz~` de la voix (cherché par le `declare`, comme les soundfonts) ; à envoyer avant `/lecteur/voix … 2` ; ses contrôleurs reviennent aux valeurs de départ du fichier (`ctl 0 121`) : `sfz~` garde sinon ceux du son d’avant, et le 22 du piano Salamander allongeait les fins de notes des cordes VSCO |
| `/lecteur/plugin` | `i` boîte 1 à 16, `s` chemin du plugin, `i` attente en ms | ouvre le plugin dans une boîte VST du lecteur (`vst.pd`), dans son propre processus et sans attendre (`open -p -t … 1`) : Pd ne se fige pas. L'attente court entre l'ouverture et « prêt » : 4000 pour le Ravel, qui ne sonne que 3 s après, 500 pour un synthé. Déjà ouvert, sans effet. Jamais `-e` avec `-p` : Pd en meurt (mesuré, vstplugin~ 0.6.2, Ravel) |
| `/lecteur/prepare` | les mêmes que `/lecteur/plugin` | la même chose dans la platine au repos : le serveur y ouvre les plugins du morceau suivant pendant que l'autre joue |
| `/lecteur/preload` | les mêmes que `/lecteur/plugin` | la même chose dans les deux platines : le serveur ouvre ainsi au lancement le piano et les sons marqués `preload` au catalogue, et les redemande toutes les 10 s au cas où `stream.pd` se rouvre |
| `/lecteur/plugins` | — | répond `/lecteur/plugins.ready` quand aucun plugin de la platine n'est en train de s'ouvrir. Sans réponse en 300 ms (4 s quand ce ne sont que des synthés), le serveur joue ce morceau avec le son libre de remplacement (`fallback` du catalogue) ; `bank play` attend |
| `/lecteur/vst` | `i` canal, `i` boîte 1 à 16 | la voix joue par cette boîte (un `/lecteur/sfz` la ramène à son `sfz~`) ; plusieurs voix peuvent prendre la même : les deux mains d'un piano. Un synthé ne joue qu'une note à la fois : le serveur donne une boîte à chaque voix. Une touche ne se lâche que quand aucune voix ne la tient ; au repos du lecteur, la boîte relâche tout (contrôleurs 64 à 0 puis 123 : le Ravel n'écoute ni 120 ni 121, mesuré) ; une voix qui relève la pédale la relève pour le piano, qui la reprend si une autre la tient encore ; salle, compression et place valent pour la boîte. À envoyer avant `/lecteur/voix … 2` |
| `/lecteur/touche` | `i` canal, `i` pas de vélocité | force des notes d'une voix dans sa boîte : le niveau d'une main par rapport à l'autre |
| `/lecteur/vstpreset` | `i` boîte, `s` fichier de preset | `program_read` : réglage du plugin, lu dès qu'il est ouvert |
| `/lecteur/vstparam` | `i` boîte, `i` numéro du paramètre, `f` valeur 0 à 1 | `param_set` : tourne un bouton du plugin sous la note tenue, que relire un preset couperait |
| `/lecteur/vstmouvement` | `i` boîte, `i` numéro du paramètre, `f` position, `f` ampleur | le contrôleur 27 des notes ouvre ce bouton au-dessus de sa position, de l'ampleur au plus ; ampleur 0 : rien |
| `/lecteur/vstplugin` | `i` boîte, `s` méthode, un argument | message passé tel quel au `vstplugin~` de la boîte : `program_write <fichier>` (sauver son réglage) ; `vis 1` rouvre le plugin dans le processus de Pd, qui se fige quelques secondes, pour montrer sa fenêtre |
| `/lecteur/salle` | `i` canal, `i` 0-127 | envoi de la voix vers la salle commune (toutes les voix : soundfont, SFZ, VST) |
| `/lecteur/echo` | `i` canal, `i` 0-100 | envoi de la voix vers l'écho commun de la platine (`echo.pd`) ; 0 au chargement. À envoyer après `/lecteur/voix`. Les voix d'une même boîte VST partagent le leur |
| `/lecteur/echo.time` | `f` ms | durée de l'écho, de 30 à 3000 : des ms fixes, ou une division que le F# recalcule au tempo de chaque mesure (`divisionsEcho` d'`Instrumentation.fs`). Un changement passe d'une lecture à l'autre en 60 ms, sans glissement de hauteur |
| `/lecteur/echo.feedback` | `i` 0-90 | part de chaque retour qui repart dans l'écho ; 0 : une seule répétition. À envoyer, comme le suivant, avant d'entendre l'écho : ils valent 0 au chargement du patch |
| `/lecteur/echo.mix` | `i` 0-100 | niveau de l'écho face au son direct (70 par défaut côté F#) |
| `/lecteur/echo.type` | `i` 0 à 2 | 0 digital (net, d'un côté à l'autre), 1 analogique (chaque retour plus sombre), 2 à bande (au milieu, saturé et un peu flottant, comme un Echoplex) ; les valeurs sont dans `[pd type]` de `echo.pd` |
| `/lecteur/reponse` | `s` réponse impulsionnelle (chemin sous soundfonts, sans « -<fréquence>.wav ») | salle commune : charge `<chemin>-<fréquence de Pd>.wav` (stéréo) dans deux tables et la passe aux deux `[else/conv~]` ; `bank play` la tire de `halls.toml` |
| `/lecteur/compression` | `i` canal, `f` seuil dB, `f` ratio, `f` gain dB | compresseur de la voix (`[else/compress~]` dans `[pd instrument]`, toutes les voix) ; ratio 1 = aucune compression |
| `/lecteur/record` | `s` chemin absolu d'un `.wav` | écrit cette platine seule (24 bits, avant le gain et le limiteur de sortie) jusqu'à la fin de sa résonance ou au `charger` suivant ; à envoyer juste avant `/lecteur/lecture 1`. Sert aux arrangements à télécharger (`osc/src/Recordings.fs`) |
| `/lecteur/gain` | `f` dB | volume d'ensemble de cette platine, après l'enregistrement de `/lecteur/record` ; envoyé après `charger`, il ne bouge plus pendant le morceau. Le serveur de musique le tire de ses mesures (`osc/src/Levels.fs`) ; `bank play` envoie 0 |
| `/lecteur/lecture` | `i` 1 / 0 | lance / arrête (notes relâchées) |
| `/lecteur/pause` | `i` 1 / 0 | pause / reprise |
| `/lecteur/vitesse` | `i` pourcentage | vitesse de lecture |
| `/lecteur/coupe` | `i` canal, `i` 1 / 0 | coupe / rétablit une voix |
| `/lecteur/volume` | `i` canal, `i` 0-127 | volume d'une voix (contrôleur 7 de la soundfont ; 100 = niveau d'origine) |
| `/lecteur/place` | `i` canal, `i` 0-127 | place d'une voix de gauche à droite, 64 au centre (contrôleur 10) : panoramique du SFZ ou de la soundfont ; pour un plugin, balance après lui (`else/balance~`), lissée sur 30 ms |
| `/lecteur/panique` | — | coupe le son sur les 16 canaux : soundfonts (ctl 120), et dans chaque voix son `sfz~` et son plugin, quelle que soit la porte ouverte (touche p de `bank play`) |
| `/lecteur/ping` | — | répond `/lecteur/pret` tout de suite, une fois les messages d'avant traités |
| `/sortie/volume` | `i` 0 à 100 | curseur de `[else/out~]`, envoyé en `set` (échelle quartique de out~) |
| `/sortie/dsp` | `i` 1 / 0 | allume / éteint le DSP |
| `/applause/play` | `s` chemin absolu d'un `.wav` à 48 kHz | joue ce fichier (applaudissements, voix de la radio) par-dessus la musique, avant le gain et le limiteur de sortie ; `readsf~` ne convertit pas la fréquence |
| `/applause/stop` | — | le fait taire en 30 ms |
| `/sortie/compression` | `i` seuil en dB, `i` ratio | limiteur du mélange (`limiter.stereo~`, les deux canaux ensemble, 5 ms de retard) ; au chargement −3 dB et 20 : un limiteur, que la musique de la banque (environ −29 dBFS efficaces) n'atteint presque jamais. Pour entendre une compression : seuil vers −35 à −25 dB |

Sortie, UDP 9011 (9001 est le port OSC de Flash Guard dans OBS) : `/lecteur/fin` à la fin du fichier, `/lecteur/pret` en réponse au ping,
`/sortie/load` chaque seconde (`f` charge du calcul du son en %, `f` pire bloc en %, `f` retard sur le temps réel en ms), affichée au dock.

## Charge du calcul du son

`dsp.load.pd`, dans `[sortie]`, chronomètre chaque bloc de 64 échantillons du début du calcul jusqu'à la sortie (`dsp.end~.pd_lua`, demande
pdlua). L'écart entre deux blocs ne dit rien : la carte son réveille Pd à chaque bloc, il vaut toujours 1,33 ms.
Mesuré le 2026-12-29 (Mac M2, 48 kHz) :

- aucune coupure jusqu'à 98 %, des pertes dès 100 %, avec 50 comme avec 300 ms de tampon ;
- la même musique peut coûter presque deux fois plus quand macOS ralentit Pd : garder de la marge, viser 70 % au plus ;
- concerto de Beethoven III : 48 % en samples (54 au pire), 27 % avec 13 voix sur 13 synthés différents (35 au pire, plus 0,7 cœur pour les synthés) ;
- synthés Wright seuls : 72 ouverts, quatre notes tenues chacun, 5 % et aucune coupure (ils calculent sur les autres cœurs), 31 Mo chacun.

## Pièges mesurés

- Les CC 91 (envoi de reverb) des MIDI sont jetés par le décodeur. La reverb entendue vient de la
  reverb interne de FluidSynth dans `[sfont~]`, alimentée par l'envoi propre aux instruments de la
  soundfont : elle ne se règle pas par message (aucun dans l'aide de `[sfont~]`).
- Les changements de programme écrits dans le MIDI sont ignorés : l'instrumentation vient du
  descriptif (`sound` de chaque voix → `instrumentation.toml` de la banque).
- `panic` de `[sfont~]` remet aussi les programmes à zéro : il n'est envoyé qu'au chargement, avant la
  configuration des voix. L'arrêt et la panique passent par `ctl 123` / `ctl 120`.
- Le chemin des soundfonts se déclare par une boîte `[declare -path …]` à la racine du patch : la ligne `#X declare`
  seule, sans boîte, disparaît au premier enregistrement dans l'éditeur.
- `[else/out~]` : ses contrôles entrent par la **gauche** (un `[inlet~ fwd]`), pas par la droite comme
  le dit l'aide ; un nombre seul y est ignoré sans erreur : le volume s'envoie `set <0-1>`. Son `on` n'allume
  pas le DSP de façon fiable : `stream.pd` envoie `; pd dsp 1` lui-même.
- Un `$0` dans un message-box n'est pas remplacé (le message part vers `0.nom`) : passer par `[s $0.nom]`.
- Un `outlet~` d'abstraction refuse les messages (« expected 'signal' ») : pas de contrôle par ce chemin.
- Une étiquette de `tgl` doit être un symbole : `label 3` échoue, passer par `[makefilename %d]`.
- `[else/midi]` ne sait pas sauter à une position : le saut à un repère demandera un autre moteur.
- `[else/sfz~]` ignore sans rien dire un `note` qui porte un troisième argument (le canal) : `[pd vers.sfz]`
  retire le canal de chaque message, et ne lui transmet ni `pgm` ni `bank` (un SFZ est un seul instrument).
- `[else/sfz~]` attend un `bend` centré sur 0 (de −8192 à 8191, mesuré : −8192 = un ton plus bas), quand
  `[sfont~]` et le MIDI le centrent sur 8192. `[pd vers.sfz]` retire 8192. Sans ça, la remise au centre qui suit
  chaque trille au pitch bend laissait la voix un ton trop haut jusqu'à la fin.
- Après `[route sfz]`, un chemin seul devient un message générique : `open $1` ne s'y lie pas, d'où le
  `[symbol]` dans `[voix]`.
