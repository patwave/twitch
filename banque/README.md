# banque — outils F# de la banque musicale

Scripts `dotnet fsi` qui travaillent sur la banque (dépôt privé `patwave/stream-midi`, données
seulement). Aucun chemin en dur : chaque outil reçoit le chemin d'une œuvre ou d'un fichier, et
trouve la racine de la banque en remontant jusqu'à `banque.json`. Les exemples ci-dessous se lancent
depuis la racine de ce dépôt, `<banque>` étant l'endroit où la banque est clonée.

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

## Écouter

Pd joue, le F# commande : ouvrir `pd/stream.pd`, puis

```sh
dotnet fsi banque/jouer.fsx <banque>/a-valider/Vivaldi/L-Hiver   # instrumentation des descriptifs, retour de fin
```

Chaque voix d'un descriptif choisit un `son` ; `instrumentation.toml`, à la racine de la banque, dit
comment le rendre (pour l'instant : banque et programme de la soundfont). Voir `pd/README.md`.

## Analyser

```sh
dotnet fsi banque/construire.fsx <œuvre> [--ecrire]               # reproductibilité ; --ecrire réécrit les MIDI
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
