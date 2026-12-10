# banque — outils F# de la banque musicale

Scripts `dotnet fsi` qui travaillent sur la banque (dépôt privé `patwave/stream-midi`, données
seulement). Aucun chemin en dur : chaque outil reçoit le chemin d'une œuvre ou d'un fichier, et
trouve la racine de la banque en remontant jusqu'à `banque.json`. Les exemples ci-dessous se lancent
depuis la racine de ce dépôt, `<banque>` étant l'endroit où la banque est clonée.

## La commande `bank`

Une seule commande pour tout, à la manière de franz (`banque/cli/`, F#). Installation, à refaire
après un changement du CLI : `dotnet fsi banque/cli/installer.fsx` (outil dotnet global). Les
commandes et les options sont en anglais (`bank play 7 --score --duration 30`), les messages en
français.

```sh
bank list                       # mouvements numérotés : titre, durée, version jouée ou partition, statut
bank list orage                 # recherche : tous les mots, dans titre, tags, description, sonnet…
bank play 7-9                   # par numéros (pd/stream.pd ouvert) ; ou : bank play L-Hiver, bank play pluie
bank status                     # à jour, périmé, retouché à la main
bank run [œuvres] [--force]     # refait ce qui a changé, et seulement ça
bank doctor                     # sons, événements, versions jouées, points à écouter, durée vers les 2 h
```

`run` et `status` reposent sur des empreintes, comme `franz pipeline` : chaque étape note celle de
ses entrées (source, corrections, scripts, table d'interprétation, descriptif…) et de ses sorties dans
`<œuvre>/empreintes.json`. Une entrée changée rend l'étape périmée ; une sortie modifiée à la main
n'est jamais écrasée sans `--force`. La banque se trouve par `--bank`, `$BANK`, le dossier courant
ou le dépôt voisin `../stream-midi`.

## Acquérir une œuvre Mutopia

```sh
dotnet fsi banque/acquerir.fsx ftp/VivaldiA/O8/spring <banque>/a-valider/Vivaldi/Le-Printemps   # source, références, provenance
dotnet fsi banque/preparer.fsx <banque>/a-valider/Vivaldi/Le-Printemps printemps                # conversion, compilation, comparaison, patch
dotnet fsi banque/construire.fsx <banque>/a-valider/Vivaldi/Le-Printemps                        # doit être conforme
dotnet fsi banque/reperes.fsx <banque>/a-valider/Vivaldi/Le-Printemps/*.mid                     # repères en mesures, pour le descriptif
```

Contrôleurs : `mididump.fsx` liste ceux de chaque piste. Un CC 91 (reverb) est jeté par le lecteur ;
un CC 93 (chorus) ou d'autres effets sont à noter dans `[a_ecouter]` du descriptif.

Un écart avec la référence se traite à la main : octave décalée (ancien mode relatif) → retouche dans
`retouches.json` ; durées seules (articulations rendues par LilyPond récent) → `ecartAccepte` + `ecartType`.

## Interpréter

Le MIDI de la partition (LilyPond) joue tout à la même force, au même tempo, sans ornements. Quatre
outils en font une version jouée, `<mouvement>.joue.mid`, d'après ce que veulent dire les indications
de la partition et la table de référence `interpretation.toml` (racine de la banque) :

```sh
dotnet fsi banque/interpreter.fsx <banque>/a-valider/Vivaldi/L-Ete      # les quatre, dans l'ordre
dotnet fsi banque/interpreter.fsx <œuvre> --skip phrase,ornements        # pour écouter l'effet de chacun
```

| outil | rôle | réglages |
|---|---|---|
| `tempo.fsx` | indications (Adagio, Presto…) → carte de tempo, selon la battue de la mesure ; points d'orgue | `[termes]`, `[battue]`, `[fermata]` ; `[[tempo]]` du descriptif pour corriger |
| `nuances.fsx` | Piano, Forte, Pianissimo… → vélocité de base, par portée ; Solo / Tutti | `[nuances]`, `[solo-tutti]` |
| `phrase.fsx` | contre l'effet machine : mesure, notes d'appui (dissonance résolue), notes répétées, longueurs, variation lente bornée | `[phrase]`, `[appui]` |
| `ornements.fsx` | trilles (départ supérieur appuyé, accélération, tour) et mordants, en temps réel | `[ornements.*]` |

Les positions viennent de `<mouvement>.evenements.tsv`, exporté par LilyPond pendant `construire.fsx`
(`evenements.ly`, qui ne change pas le MIDI). Bibliothèques : `Midi.fsx` (lecture/écriture),
`Interpretation.fsx` (table, événements). Les sources Mutopia n'ont aucune liaison : le phrasé
repose sur l'harmonie et la mesure.

Corriger un tempo dans le descriptif d'un mouvement (battue de la mesure : noire, noire pointée en
6/8-12/8, mesure entière en 3/8) :

```toml
[[tempo]]
mesure = 110
battue = 50
```

## Écouter

Pd joue, le F# commande : ouvrir `pd/stream.pd`, puis

```sh
dotnet fsi banque/jouer.fsx <banque>/a-valider/Vivaldi/L-Hiver   # version interprétée si elle existe
dotnet fsi banque/jouer.fsx <œuvre> --score                  # le MIDI brut de la partition
```

Chaque voix d'un descriptif choisit un `son` ; `instrumentation.toml`, à la racine de la banque, dit
comment le rendre (pour l'instant : banque et programme de la soundfont). Voir `pd/README.md`.

## Analyser

```sh
dotnet fsi banque/construire.fsx <œuvre> [--write]               # reproductibilité ; --write réécrit les MIDI
dotnet fsi banque/duree.fsx <banque>/banque                       # durée totale
dotnet fsi banque/mididump.fsx f.mid      # pistes, canaux, programmes, méta-événements
dotnet fsi banque/midicmp.fsx a.mid b.mid # comparaison note par note
dotnet fsi banque/mesures.fsx f.mid       # notes par mesure et par piste
dotnet fsi banque/lyscan.fsx dossier/     # liste blanche du Scheme d'une source LilyPond
```

`construire.fsx` : version de LilyPond conforme (`banque.json`) → source copiée → `corrections.patch`
→ liste blanche → LilyPond dans le bac à sable macOS (`lilypond.sb` : pas de réseau, écriture limitée
à la sortie ; le mode `-dsafe` n'existe plus depuis LilyPond 2.23.12) → comparaison avec la référence
→ comparaison avec le MIDI commité.
