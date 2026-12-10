# pd — moteur audio Pure Data

Pd 0.55-1, avec ELSE (objets appelés en `else/…`). Pd est le seul moteur audio : il charge, joue, rend
le son et mixe. Il ne lit aucun fichier de configuration : tout lui arrive par message OSC, envoyé par
le F# (`banque/jouer.fsx` pour l'écoute, le pont `osc/` pendant le stream). Aucun chemin en dur : les
fichiers arrivent par message, la soundfont par un `declare -path` relatif au patch.

## Ouvrir

`stream.pd`, la seule racine à ouvrir. Allumer le DSP sur `[else/out~]`, puis depuis la racine du dépôt :

```sh
dotnet fsi banque/jouer.fsx <banque>/a-valider/Vivaldi/L-Hiver
```

Clavier dans le terminal : espace pause, `n` suivant, `q` arrêt, `1`-`9` coupe ou rétablit un canal,
`+` / `-` vitesse. Les cases de `[lecteur]` coupent aussi une voix et affichent son instrument.

## Patchs

```
stream.pd                    racine
 ├ [osc.entree 9000]         netreceive → oscparse → list trim
 ├ [route lecteur] → [lecteur]
 │   ├ route charger … panique, un sous-patch par commande
 │   ├ [pd sequence]         else/midi → [pd decodage] (octets → type canal d1 d2) → voix
 │   ├ [pd vers.voix]        envoie chaque message à la voix de son canal
 │   ├ [voix $0 1…16]        programme, coupure, nom affiché ; future tranche de console
 │   ├ [pd synthese]         else/sfont~ FluidR3_GM.sf2 (une seule instance)
 │   └ [pd silence]          ctl 123 / 120 sur les 16 canaux
 ├ [sortie]                  limiteur de sécurité stéréo (else/compress~ + clip~)
 ├ [else/out~]
 └ /lecteur/fin → [oscformat] → [osc.sortie localhost 9001]
```

## Contrat OSC

Entrée, UDP 9000 :

| Adresse | Arguments | Effet |
|---|---|---|
| `/lecteur/charger` | `s` chemin absolu du `.mid` | arrête, remet le synthé à zéro, ouvre |
| `/lecteur/voix` | `i` canal, `i` programme, `i` banque, `s` nom | instrument d'une voix (après `charger`) |
| `/lecteur/lecture` | `i` 1 / 0 | lance / arrête (notes relâchées) |
| `/lecteur/pause` | `i` 1 / 0 | pause / reprise |
| `/lecteur/vitesse` | `i` pourcentage | vitesse de lecture |
| `/lecteur/coupe` | `i` canal, `i` 1 / 0 | coupe / rétablit une voix |
| `/lecteur/panique` | — | coupe le son sur les 16 canaux |

Sortie, UDP 9001 : `/lecteur/fin` à la fin du fichier.

## Pièges mesurés

- Les changements de programme écrits dans le MIDI sont ignorés : l'instrumentation vient du
  descriptif (`son` de chaque voix → `instrumentation.toml` de la banque).
- `panic` de `[sfont~]` remet aussi les programmes à zéro : il n'est envoyé qu'au chargement, avant la
  configuration des voix. L'arrêt et la panique passent par `ctl 123` / `ctl 120`.
- La ligne `#X declare` disparaît à chaque sauvegarde dans l'éditeur : vérifier qu'elle est toujours
  en tête de `lecteur.pd`.
- `[else/midi]` ne sait pas sauter à une position : le saut à un repère demandera un autre moteur.
