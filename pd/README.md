# pd — moteur audio Pure Data

Pd 0.55-1, avec ELSE (objets appelés en `else/…`). Pd est le seul moteur audio : il charge, joue, rend
le son et mixe. Il ne lit aucun fichier de configuration : tout lui arrive par message OSC, envoyé par
le F# (`bank play` pour l'écoute, le pont `osc/` pendant le stream). Aucun chemin en dur : les
fichiers arrivent par message, la soundfont par un `declare -path` relatif au patch.

## Ouvrir

`stream.pd`, la seule racine à ouvrir : il allume le DSP et règle le volume de `[else/out~]` à 0,85.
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
 │   ├ [voix $0 1…16]        programme, coupure, nom affiché ; [pd instrument] : un else/sfz~ (son SFZ),
 │   │                       sortie sèche (throw~ $0.sec.*) et envoi vers la salle (throw~ $0.salle.*).
│   │                       À chaque chargement : étiquette = numéro de canal, voix rétablie
 │   ├ [pd synthese]         deux else/sfont~ (0 et 1), chargées par /lecteur/soundfont ; chaque message
 │   │                       part vers celle de son canal (table $0.soundfont.par.canal, remplie par /lecteur/voix),
 │   │                       ou, si la table dit 2, vers le sfz~ de la voix ([pd vers.sfz], canal retiré) ;
 │   │                       [pd voix.sfz] : voix sèches + salle commune (gain 0,3, puis deux else/conv~ par la réponse impulsionnelle de la salle, [pd reponse] la charge)
 │   └ [pd silence]          ctl 123 / 120 sur les 16 canaux
 ├ [pd volume]               /sortie/volume, /sortie/dsp et /sortie/compression ; au chargement DSP allumé, volume 0,85
 ├ [sortie $0]               compresseur (else/compress~ + clip~) → else/out~, visible en graph-on-parent ;
 │                           le volume arrive par [r $1.volume.sortie] sur l'entrée gauche de out~ ;
 │                           seuil et ratio par [r $1.compression.sortie]
 └ /lecteur/fin, /lecteur/pret → [oscformat] → [osc.sortie localhost 9001]
```

## Contrat OSC

Entrée, UDP 9000 :

| Adresse | Arguments | Effet |
|---|---|---|
| `/lecteur/charger` | `s` chemin absolu du `.mid` | arrête, remet le synthé à zéro, ouvre |
| `/lecteur/soundfont` | `i` 0 / 1, `s` fichier | charge une soundfont dans l'une des deux `[sfont~]` (cherchée dans `stream-midi/soundfonts` par le `declare`) ; `bank play` les envoie au démarrage |
| `/lecteur/voix` | `i` canal, `i` programme (0-127 ; le F# compte en GM 1-128 et retire 1), `i` banque, `s` nom, `i` soundfont 0 / 1, ou 2 pour le `sfz~` de la voix | instrument d'une voix (après `charger`) |
| `/lecteur/sfz` | `i` canal, `s` fichier `.sfz` | charge un instrument SFZ dans le `sfz~` de la voix (cherché par le `declare`, comme les soundfonts) ; à envoyer avant `/lecteur/voix … 2` |
| `/lecteur/salle` | `i` canal, `i` 0-127 | envoi de la voix vers la salle commune (voix SFZ seulement) |
| `/lecteur/reponse` | `s` réponse impulsionnelle (chemin sous soundfonts, sans « -<fréquence>.wav ») | salle commune : charge `<chemin>-<fréquence de Pd>.wav` (stéréo) dans deux tables et la passe aux deux `[else/conv~]` ; `bank play` la tire de `halls.toml` |
| `/lecteur/compression` | `i` canal, `f` seuil dB, `f` ratio, `f` gain dB | compresseur de la voix (`[else/compress~]` dans `[pd instrument]`, voix SFZ seulement) ; ratio 1 = aucune compression |
| `/lecteur/lecture` | `i` 1 / 0 | lance / arrête (notes relâchées) |
| `/lecteur/pause` | `i` 1 / 0 | pause / reprise |
| `/lecteur/vitesse` | `i` pourcentage | vitesse de lecture |
| `/lecteur/coupe` | `i` canal, `i` 1 / 0 | coupe / rétablit une voix |
| `/lecteur/volume` | `i` canal, `i` 0-127 | volume d'une voix (contrôleur 7 de la soundfont ; 100 = niveau d'origine) |
| `/lecteur/panique` | — | coupe le son sur les 16 canaux |
| `/lecteur/ping` | — | répond `/lecteur/pret` |
| `/sortie/volume` | `i` 0 à 100 | curseur de `[else/out~]`, envoyé en `set` (échelle quartique de out~) |
| `/sortie/dsp` | `i` 1 / 0 | allume / éteint le DSP |
| `/sortie/compression` | `i` seuil en dB, `i` ratio | compresseur du mélange (`else/compress~`, les deux canaux) ; au chargement −3 dB et 20 : un limiteur, que la musique de la banque (environ −29 dBFS efficaces) n'atteint presque jamais. Pour entendre une compression : seuil vers −35 à −25 dB |

Sortie, UDP 9001 : `/lecteur/fin` à la fin du fichier, `/lecteur/pret` en réponse au ping.

## Pièges mesurés

- Les CC 91 (envoi de reverb) des MIDI sont jetés par le décodeur. La reverb entendue vient de la
  reverb interne de FluidSynth dans `[sfont~]`, alimentée par l'envoi propre aux instruments de la
  soundfont : elle ne se règle pas par message (aucun dans l'aide de `[sfont~]`).
- Les changements de programme écrits dans le MIDI sont ignorés : l'instrumentation vient du
  descriptif (`sound` de chaque voix → `instrumentation.toml` de la banque).
- `panic` de `[sfont~]` remet aussi les programmes à zéro : il n'est envoyé qu'au chargement, avant la
  configuration des voix. L'arrêt et la panique passent par `ctl 123` / `ctl 120`.
- La ligne `#X declare` disparaît à chaque sauvegarde dans l'éditeur : vérifier qu'elle est toujours
  en tête de `lecteur.pd`.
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
