# bank — outils F# de la banque musicale

Les tâches courantes (acquérir, préparer, écrire un descriptif, vérifier une trame) sont décrites pas à pas
dans [RECETTES.md](RECETTES.md), pour qu'un agent plus économe puisse les exécuter.

Scripts `dotnet fsi` qui travaillent sur la banque (dépôt privé `patwave/stream-midi`, données
seulement). Aucun chemin en dur : chaque outil reçoit le chemin d'une œuvre ou d'un fichier, et
trouve la racine de la banque en remontant jusqu'à `bank.json`. Les exemples ci-dessous se lancent
depuis la racine de ce dépôt, `<banque>` étant l'endroit où la banque est clonée : `~/repo/stream-midi`, à côté
de ce dépôt. La commande `bank` la trouve seule (voir plus bas) ; seuls les scripts lancés à la main par
`dotnet fsi` demandent son chemin.

## La commande `bank`

Une seule commande pour tout, à la manière de franz (`bank/cli/`, F#). Installation, à refaire
après un changement du CLI : `dotnet fsi bank/cli/installer.fsx` (outil dotnet global). Les
commandes et les options sont en anglais (`bank play 7 --score --duration 30`), les messages en
français. Le code partagé avec le serveur de musique (`osc/`) est compilé dans la bibliothèque `bank/lib/BankLib.fsproj` :
les fichiers de `bank/` et de `bank/cli/src/` qu'utilisent les deux, plus `Selection.fs` (désigner des mouvements) et
`Player.fs` (le moteur de lecture de `bank play`, sans console ; `bank/cli/src/Play.fs` en est la console).

```sh
bank list                       # mouvements numérotés : titre, durée, version jouée ou partition, statut
bank list orage                 # recherche : tous les mots, dans titre, tags, description, sonnet…
bank list baroque               # par style aussi (styles.toml), avec ceux qui en viennent
bank styles                     # les styles présents et leurs auteurs ; bank styles all : tous ceux qu'on connaît
bank play 7-9                   # par numéros (pd/stream.pd ouvert) ; ou : bank play Winter, bank play pluie
bank play 1 --marker A          # seulement la partie A (jusqu'au repère suivant) ; aussi --marker 2, --marker A-C
                                # la partition s'affiche dans le navigateur (http://127.0.0.1:9180), mesure en cours surlignée ;
                                # gravée une fois par version de la partition (en cache) ; --no-view pour s'en passer
bank status                     # à jour, périmé, retouché à la main
bank run [œuvres] [--force]     # refait ce qui a changé, et seulement ça
bank doctor                     # sons, événements, versions jouées, points à écouter, durée vers les 2 h
bank import <fichier.mid> --title … --composer … --license … --source … --style …   # un MIDI libre devient un morceau prêt (bank import help)
bank orchestrate canon --dry-run # les sons d'un nouveau morceau (orchestration.toml) et pourquoi ; sans --dry-run, les écrit ; un son déjà choisi reste
bank hold 12                    # met un mouvement de côté : ni la musique de fond ni le chat ne le jouent ; bank release 12 le reprend
                                # sinon, il est prêt dès qu'il a une version jouée, une licence notée et un son par voix (bank doctor dit ce qui manque)
bank info 26                    # ce que dit le descriptif : description, programme, voix, passages (repère, mesures, intention)
bank play 17 --passage 2        # un passage de bank info (son rang ou son repère, ou 2-4) ; --bars 5-27 : des mesures
bank list chasse                # mouvements trouvés, et sous chacun les passages où sont les mots
bank program essai              # vérifie une trame de stream (programs/essai.toml) : moments fixes, candidats des moments ouverts, durée
bank markers 11                 # repères en mesures (version jouée ; --score : la partition ; rubato résumé, --tempo : tout) ; aussi dump, cmp 11 <fichier>
bank tempo 1                    # tempo calculé, d'où vient chaque valeur, tempo de chaque partie, comment le changer
bank score 4 --marker C         # partition gravée (source corrigée), mesures numérotées, PDF ouvert ; ce que change score.patch
bank scores ~/scores            # partitions gravées, compressées (.svg.gz), une version par mouvement : à copier sur un serveur qui ne grave pas
                                 # (--engrave : graver celles qui manquent ; changer score.fsx les périme toutes, environ une demi-heure à refaire)
bank markers help               # aide de chaque commande
```

`run` et `status` reposent sur des empreintes, comme `franz pipeline` : chaque étape note celle de
ses entrées (source, corrections, scripts, table d'interprétation, descriptif…) et de ses sorties dans
`<œuvre>/fingerprints.json`. Une entrée changée rend l'étape périmée ; une sortie modifiée à la main
n'est jamais écrasée sans `--force`. La banque se trouve par `--bank`, `$BANK`, le dossier courant
ou le dépôt voisin `../stream-midi`.

## Acquérir une œuvre Mutopia

```sh
dotnet fsi bank/acquire.fsx ftp/VivaldiA/O8/spring <banque>/pieces/Vivaldi/Spring   # source, références, provenance
dotnet fsi bank/prepare.fsx <banque>/pieces/Vivaldi/Spring spring                # conversion, compilation, comparaison, patch
dotnet fsi bank/build.fsx <banque>/pieces/Vivaldi/Spring                        # doit être conforme
dotnet fsi bank/markers.fsx <banque>/pieces/Vivaldi/Spring/*.mid                     # repères en mesures, pour le descriptif
```

Contrôleurs : `mididump.fsx` liste ceux de chaque piste. Un CC 91 (reverb) est jeté par le lecteur ;
un CC 93 (chorus) ou d'autres effets sont à noter dans `[to_listen]` du descriptif.

Un écart avec la référence se traite à la main : octave décalée (ancien mode relatif) → retouche dans
`edits.json` ; durées seules (articulations rendues par LilyPond récent) → `acceptedDifference` + `differenceType`.

Un défaut d'écriture de l'édition (mesure mal écrite, indication de tempo oubliée, respiration ou « Solo » manquants)
se corrige dans la source, jamais dans les scripts : `score.patch` dans l'œuvre, appliqué après `corrections.patch`
(fichiers `a/` = source convertie, `b/` = source corrigée, `diff -ruN a b`). `build.fsx` compare la conversion seule à la
référence Mutopia, puis compile la source corrigée pour la banque. Exemple : Été I (3/8 réécrit en 3/4, Tempo primo,
`\breathe`).

## Interpréter

Le MIDI de la partition (LilyPond) joue tout à la même force, au même tempo, sans ornements. Quatre
outils en font une version jouée, `<mouvement>.played.mid`, d'après ce que veulent dire les indications
de la partition et la table de référence `interpretation.toml` (racine de la banque) :

```sh
dotnet fsi bank/interpret.fsx <banque>/pieces/Vivaldi/Summer      # les quatre, dans l'ordre
dotnet fsi bank/interpret.fsx <œuvre> --skip phrase,ornaments        # pour écouter l'effet de chacun
```

| étape | rôle | réglages |
|---|---|---|
| `Tempo.fs` | indications (Adagio, Presto…, Tempo primo) → carte de tempo, selon la battue de la mesure ; levée (`\partial`, exportée par `events.ly`) : mesure 0, posée dans la version jouée (méta `pickup`) pour que tous les outils numérotent comme la partition ; points d'orgue (sur une note ou un silence) ; silence aux doubles barres où la mesure change et aux `\breathe` (qui remplacent celui d'une double barre dans la même mesure) ; retour sans indication à une mesure déjà jouée : son tempo ; indications relatives (Un poco mosso, Calmato, a Tempo : un facteur sur le terme en cours) et progressives (En animant, rit., morendo, tout « peu à peu » : atteintes pas à pas à l'indication suivante ; une correction `[[tempo]]` les interrompt) | `[terms]`, `[relative-terms]`, `[beat]`, `[fermata]`, `[double_bar]` ; `[[tempo]]` du descriptif pour corriger (`bpm`, ou `marking` pour une indication que la partition a oubliée, `breath = true` pour y déplacer la respiration de la double barre), `[beat]` du descriptif pour changer la battue d'une mesure, `relative_terms = { calmato = 1.05 }` pour changer un facteur dans une œuvre |
| `Dynamics.fs` | Piano, Forte, Pianissimo… → vélocité de base, par portée ; soufflets, et « cresc. », « dim. », « morendo » écrits en texte (partagés entre les portées d'un même instrument) ; Solo / Tutti ; voix de dessus d'un clavier (`voicing = "top"` sur ses voix) : la note la plus haute qui sonne passe devant, les autres reculent | `[dynamics]`, `[solo-tutti]` |
| `Phrase.fs` | contre l'effet machine : mesure, notes d'appui (dissonance résolue), notes répétées (forme sur toute la série : tiré / poussé, montée vers la note qui change), liaison de deux notes (la seconde plus légère), figuration qui suit la ligne (« high loud » du KTH), ponctuation et sauts (règles du KTH : micro-respiration en fin de groupe, note détachée avant un grand intervalle), longueurs, notes répétées alternées sur un canal jumeau (11 à 16, comme tiré / poussé ; `bank play` lui donne le son, le volume et la coupure de sa voix), variation lente bornée | `[phrase]`, `[appui]` |
| `Ornaments.fs` | trilles (départ supérieur appuyé, accélération, tour, sauf devant un silence : le trille finit sur la note écrite) et mordants, en temps réel ; chaque trille est marqué legato (contrôleur 68 et méta `trill <note>`) pour que `bank play` le rende selon le son ; arpèges (`\arpeggio`) égrenés du grave à l'aigu, à travers les deux mains quand elles sont marquées ensemble | `[ornaments.*]` |
| `Pedal.fs` | pédale de résonance (contrôleur 64) déduite de l'harmonie pour les voix `pedal = "auto"` : syncopée, relevée avec l'attaque de chaque nouvelle harmonie, levée aux silences | `[pedal]` |

Synthés : une fiche `<banque>/synths/<nom>.toml` (les boutons du Minimoog) donne le preset CA-72 `presets/<nom>.vstpreset`. Le Minimoog
UADx ne sert que d'étalon à cet accord (l'outil en a besoin) : aucun son du catalogue ne l'utilise. `synthsheet.fsx` tire la fiche d’un preset UADx.

```sh
dotnet fsi bank/synthsheet.fsx <preset>.vstpreset <banque>/synths/<nom>.toml
dotnet fsi bank/synthtwin.fsx <banque>/synths/<nom>.toml --listen <dossier>   # une minute environ
```

Wurlitzer 200A (piano électrique) : [OpenWurli](https://github.com/hal0zer0/openwurli) 0.10.0, calculé, polyphonique, GPL 3. Dans son clone : `cargo xtask bundle openwurli --release`,
puis copier `target/bundled/openwurli.vst3` dans `~/Library/Audio/Plug-Ins/VST3`. Il joue du la 1 au do 7 (notes 33 à 96) ; hors de là, une note se tait.
Ses réglages (`synth` d'une voix) : `{ tremolo, speaker, amp, correction }`, en écarts autour de `presets/wurlitzer.vstpreset`. Chaque voix a le sien.

[Wright Instruments](https://github.com/diellirexhaj/wright-instruments) 0.2.0 (MIT), polyphoniques : Pipewright (orgue à tuyaux, `organ-*`), Ensemblewright (cordes
électroniques, `ensemble-*`), Wheelwright (Hammond, `hammond-*`), Hammerwright (clavecins et pianos, `keys-*`), Analogwright (synthé analogique, `analog-*`).
Deux batteries : Beatwright (boîte à rythmes) et Drumwright (batterie jouée), réglées sur la norme General MIDI (`drums-gm.patch`) : chaque frappe va au
bon élément, ou au plus proche quand le kit ne l'a pas. Six kits (`kit-*`), des `[[kit]]` dans `synths.toml`, choisis par style à l'import (`[[kits]]` de
`orchestration.toml`). Un kit ne va qu'à une voix de batterie, et une batterie ne joue qu'un kit.

Circuitdrums (`synths/wright/src/circuit`, son `kit-analog`) est à nous : les seize sons d'une TR-808 calculés d'après ses circuits, sans aucun enregistrement,
avec les boutons de la machine ; il n'emprunte à Wright que le socle du plugin. Ses nombres ont été réglés sur des enregistrements puis validés à l'oreille :
ne pas les changer. `circuit-check <dossier>` (`synths/wright`) écrit chaque son et affiche ce qu'il coûte : 0,2 à 4 % d'un cœur de Mac, la grosse caisse
étant la plus chère. Le charley fermé étouffe l'ouvert ; la norme a six toms, la machine trois : chacun en joue deux, à deux accords.

`synths/build-wright.sh [instrument…]` récupère les sources, y applique nos correctifs (`synths/wright/*.patch`), compile et installe chacun dans son plugin. Leurs réglages et leurs sons sont décrits dans `synths.toml`, lu par
`SynthKnobs.fs` : le dock et l'atelier en tirent leurs boutons. Dans un descriptif, `synth = { … }` prend les clés de l'instrument joué.

Mode expert : `expert.tsv` décrit tous les réglages de chaque synthé (numéro VST, bornes, explication), `Expert.fs` les lit et les écrit dans le preset.
Dans un descriptif, `synth = { expert = { cutoff = 444 } }` : 0 à 1000 pour un bouton, le rang pour un choix, 0 ou 1 pour un interrupteur. Seuls les réglages
changés s'écrivent ; les réglages simples s'ajoutent par-dessus.

Dans un morceau avec batterie, les autres voix jouent 4 dB plus bas (`retraitSousBatterie`, `Instrumentation.fs`) : sans cela, elles couvrent ses frappes.
Ajouter un son d'usine : une ligne dans `synths.toml`, `wrightsounds.fsx`, une entrée au catalogue. Ajouter un instrument : une `feature` dans `synths/wright`,
un `[[synth]]`, les mêmes étapes, et son crédit dans `osc/src/Recordings.fs`.

```sh
dotnet fsi bank/wrightsounds.fsx <banque> [ensemble|hammond|keys|analog|drum-machine|drum-set|circuit-drums]   # 30 s environ chacun, ils peuvent tourner ensemble
dotnet fsi bank/organpresets.fsx <banque>   # l'orgue : ses jeux sont replacés sur un seul clavier ; 20 s environ
```

Les synthés s'ouvrent à la demande : seize boîtes par platine, réutilisées ; ceux du morceau suivant s'ouvrent pendant que l'autre platine joue, et la boîte la
plus anciennement utilisée laisse la place. `preload = N` dans un `vst` du catalogue : ouvert N fois au lancement, pour un plugin long à préparer.
Pas prêt au départ, le remplaçant joue, et le vrai son le relaie à une barre de mesure.

Presets d'usine de CA-72 : `synthpresets.fsx` les récupère tous, les met au même niveau et affiche leurs entrées de catalogue.

```sh
dotnet fsi bank/synthpresets.fsx <banque> <presets.toml de CA-72>   # une minute environ
```

Comparer le volume perçu des synthés sur une même phrase, et remonter les trop faibles (aucun n'est baissé) :

```sh
dotnet fsi bank/synthlevels.fsx <banque> <plugin.vst3> [--raise -36.5]   # une minute environ ; -36.5 LUFS : le niveau médian du 2026-12-29
```

Toucher d’un synthé (`touch` dans son `vst`) : une table donne la vélocité à lui envoyer selon la hauteur et la vélocité écrite. Le synthé suit
la force d’un piano à chaque hauteur, puis l’écart entre doux et fort est réduit en remontant le doux ; rien n’est propre à un morceau.
Le relevé prend une minute au plus, la table se recalcule aussitôt (`--contrast 1` : tout l’écart du piano).

```sh
dotnet fsi bank/synthtouch.fsx measure <banque> wurlitzer
dotnet fsi bank/synthtouch.fsx table <banque> wurlitzer --like ravel --contrast 0.45
```

Pour comparer à un enregistrement : `dotnet fsi bank/audioalign.fsx <mouvement>.mid <mouvement>.played.mid <audio>` aligne
l'enregistrement sur la partition (chroma et DTW, décodage par `ffmpeg`) et donne, mesure par mesure, sa durée et son niveau
en face des nôtres. L'enregistrement n'est ni copié ni modifié.

Les positions viennent de `<mouvement>.events.tsv`, exporté par LilyPond pendant `build.fsx`
(`events.ly`, qui ne change pas le MIDI ; une liaison de phrasé `\( \)` y compte comme une liaison). Bibliothèques : `Midi.fs` (lecture/écriture), `Interpretation.fs` (table, événements).

Les étapes sont des modules compilés dans `bank` (`Interpret.fs` les enchaîne dans le même processus :
environ 0,2 s par mouvement, contre 10 s quand chaque étape démarrait son propre `dotnet fsi`). Chaque
`.fsx` du même nom (`tempo.fsx`…, `interpret.fsx`) n'est qu'une enveloppe qui charge le module, pour lancer
une étape seule. Une modification d'une étape demande de réinstaller `bank` (`bank/cli/installer.fsx`). Les sources Mutopia (fac-similés baroques) portent peu
d'articulation : quelques liaisons, des trilles, presque aucun staccato. Le reste du phrasé repose sur
l'harmonie et la mesure.

`simile.fsx <mouvement.mid>` cherche les liaisons que l'édition marque une fois et oublie ensuite : même
figure (rythme, place dans la mesure, contour des intervalles) dans la même section, sur la même portée ou
doublée au même instant. Rapport seul : les liaisons retenues s'écrivent à la main dans `score.patch`.

Le tempo n'est écrit nulle part à la main : `tempo.fsx` le calcule (indication de la partition → plage de
`[terms]` dans `interpretation.toml`, milieu de la plage) et l'écrit dans la version jouée. `bank tempo <mouvement>`
affiche cette carte, l'origine de chaque valeur et le tempo au début de chaque partie, dans l'unité de `bpm`.

Corriger un tempo dans le descriptif d'un mouvement (`bpm` dans la battue de la mesure : noire, noire pointée en
6/8-12/8, mesure entière en 3/8) :

```toml
[[tempo]]
bar = 110
bpm = 50
```

Pour tout le mouvement, en proportion : `tempo_scale = 0.92` (en tête du descriptif) multiplie les tempos tirés
des indications ; les `[[tempo]]` restent tels qu'écrits. Pendant `bank play`, `+` / `-` règlent la vitesse (2 %, `*` / `/` : 10 %) et
`s` la reporte dans `tempo_scale`, puis `bank run` régénère la version jouée.

Pour un seul mouvement, sans toucher aux autres : son descriptif peut remplacer des valeurs d'`interpretation.toml`, section par
section (`[interpretation.phrase]`, `[interpretation.ornaments.trill]`…), et ajouter des nuances que l'édition n'écrit pas, à toutes
les portées, soliste compris (`[[interpretation.added_dynamics]]` : `bar`, `beat`, `level`, et `tracks` pour ne viser que certaines portées). Une clé inconnue est refusée. C'est
`bank run` qui les lit, pas `interpret.fsx` lancé seul. Exemple : le Printemps I, réglé pour les cordes VSCO.

## Écouter

Pd joue, le F# commande : ouvrir `pd/stream.pd`, puis

```sh
bank play Winter            # version interprétée si elle existe
bank play 1 --score         # le MIDI brut de la partition
bank play 1 --marker C      # une partie seule, du repère C au suivant
```

La lecture est compilée dans la bibliothèque `bank/lib` (`lib/Player.fs`, avec `Midi.fs`, `Excerpt.fs` et
`Instrumentation.fs`) : elle démarre en un dixième de seconde. Après un changement de ces fichiers,
réinstaller : `dotnet fsi bank/cli/installer.fsx`.

Chaque voix d'un descriptif choisit un `sound` ; `instrumentation.toml`, à la racine de la banque, dit
comment le rendre. Voir `pd/README.md`.

- `soundfont` (en tête) : la soundfont par défaut ; `font` dans un son pour en prendre une autre. Pd en joue deux
  à la fois, chargées par `bank play` au démarrage (GeneralUser GS par défaut, FluidR3 pour le violon solo).
- `bank`, `program` : banque et programme General MIDI (1 à 128).
- `trill` : `notes` (défaut), `bend` (une note tenue, les autres hauteurs au pitch bend : un seul coup d'archet,
  pour les cordes frottées ; les trilles courts restent en notes) ou `legato` (instrument qui enchaîne lui-même).
- `trill_velocity` : ajoutée à la note tenue d'un trille au pitch bend, qui sonnerait sinon plus près que les
  notes rapides voisines (valeur propre à la soundfont : −40 GeneralUser, −25 FluidR3, mesurées).
- `ring` : en noires, une note pincée ou frappée sonne jusque-là au lieu d'être coupée (pizzicato : 2).
- `volume` : volume par défaut des voix de ce son (contrôleur 7, 100 sans lui) ; le `volume` d'une voix l'emporte.

Un son se rend soit par soundfont (`sfont = { … }`), soit par un instrument SFZ (`sfz = { file = "…" }`,
chemin cherché dans `stream-midi/soundfonts`, par exemple `VSCO-2-CE/ViolinEns-KS.sfz`). Un son SFZ est joué
par un `[else/sfz~]` propre à la voix, à sec, et un son de soundfont par une `[else/sfont~]` propre à la voix ;
`hall` (0-127, 64 par défaut, 0 pour un plugin) règle l'envoi de la voix vers la salle commune du lecteur.
`echo` (0-100, 0 par défaut) règle son envoi vers l'écho commun. Les réglages de cet écho sont les mêmes pour toutes les voix du morceau : `echo_type`
(`digital`, `analog`, `tape`), `echo_time` (une division, `"1/8d"` par défaut, ou des ms, de 30 à 3000), `echo_feedback` (0-90 %, 50 par défaut) et `echo_mix` (0-100 %, 70 par défaut).
Les autres clés (`trill`, `trill_velocity`,
`ring`, `volume`) valent pour les deux.

Un son SFZ peut aussi porter `compress = { threshold, ratio, gain }` : seuil en dB plein échelle, ratio, gain de
rattrapage en dB (0 par défaut), appliqués par un `[else/compress~]` sur la voix, avant l'envoi vers la salle.
Avec le volume et `hall`, c'est ce qui place une voix plus près ou plus loin : le violon solo du concerto a
`threshold = -50, ratio = 3, gain = 8`, qui resserre sa dynamique (mesuré : de 20 dB à 9 dB entre les
vélocités 40 et 127) et le remonte. Sans la clé, pas de compression.

La salle où joue l'orchestre vient de `halls.toml`, à la racine de la banque : chaque salle y donne sa
réponse impulsionnelle mesurée (`ir`) et ses sources. Chaque œuvre choisit la salle de son contexte dans son descriptif (`hall`, sous
`tempo_marking`), sinon `default`. `bank play` envoie sa réponse au lecteur (`/lecteur/reponse`), qui la convolue avec les voix SFZ ;
`l` / `L` en changent pendant l'écoute, `s` enregistre le choix.

Ces rendus se font au moment de jouer, dans un fichier temporaire : le MIDI de la banque ne change pas, et
changer le catalogue ne demande pas de `bank run`.

Essayer un autre son dès le départ, sans toucher au descriptif : `bank play 53 --sound "solo:=flute"` (la voix est sa piste
dans le descriptif, `<piste>/solo` pour les solos d'un pupitre ; plusieurs séparés par des virgules). Le jeu est calculé pour
ce son : une technique qu'il n'a pas (coups d'archet, trémolo enregistré) est laissée de côté, et le volume de la voix garde son écart avec
celui du son. Le dock fait de même, en arrangements signés (panneau « Sounds », voir `osc/README.md`).

Régler à l'oreille pendant `bank play` : flèches gauche / droite pour choisir une voix, haut / bas pour son
volume (0 à 127, contrôleur 7 ; 100 par défaut, le niveau de la soundfont), `<` / `>` pour passer d'un son du
catalogue à l'autre, `m` pour la couper. `s` écrit le résultat dans le descriptif du mouvement, avec la vitesse (`+` / `-`) dans
`tempo_scale` (voir Interpréter) :

```toml
[[voices]]
track = "violinone:"
sound = "slow-strings"
volume = 90          # absent = 100
```

Ces deux clés ne comptent pas dans les empreintes : les changer ne rend pas l'interprétation périmée. Une fois
les réglages enregistrés, rien d'autre à faire : le morceau les joue à sa prochaine lecture.

## Analyser

```sh
dotnet fsi bank/build.fsx <œuvre> [--write]               # reproductibilité ; --write réécrit les MIDI
dotnet fsi bank/duration.fsx <banque>                              # durée totale
dotnet fsi bank/mididump.fsx f.mid      # pistes, canaux, programmes, méta-événements
dotnet fsi bank/midicmp.fsx a.mid b.mid # comparaison note par note
dotnet fsi bank/bars.fsx f.mid       # notes par mesure et par piste
dotnet fsi bank/lyscan.fsx dossier/     # liste blanche du Scheme d'une source LilyPond
```

`build.fsx` : version de LilyPond conforme (`bank.json`) → source copiée → `corrections.patch`
→ liste blanche → LilyPond dans le bac à sable macOS (`lilypond.sb` : pas de réseau, écriture limitée
à la sortie ; le mode `-dsafe` n'existe plus depuis LilyPond 2.23.12) → comparaison avec la référence
→ comparaison avec le MIDI commité.

Une réponse impulsionnelle se prépare une fois, à partir d'une mesure (WAV stéréo, par exemple une tête
artificielle) : `dotnet fsi bank/hall-ir.fsx <banque>/soundfonts/halls/<nom> <mesure.wav> [<mesure.wav> …]`
mélange les mesures, retire le son direct, ramène l'énergie à 1 et écrit `<nom>-44100.wav` et `<nom>-48000.wav`.
`dotnet fsi bank/sfztune.fsx <instrument.sfz> [--write]` mesure la justesse de chaque échantillon d'un instrument
SFZ et, avec `--write`, en écrit une copie accordée (`<instrument>-tuned.sfz`). `--from <instrument-tuned.sfz>` reporte ces corrections, sur place, dans un autre instrument fait des mêmes échantillons.
`dotnet fsi bank/sfzxfade.fsx <instrument.sfz> [--width 12] [--extend 4]` écrit `<instrument>-xfade.sfz` :
les couches de vélocité y sont fondues l'une dans l'autre (VSCO coupe net à 63 : mesuré +6 dB et un autre
archet d'un coup sur le violon solo), et `--extend` prolonge les régions extrêmes de chaque groupe (une note
hors des échantillons est muette dans `sfz~`). Les trilles s'y jouent d'un seul coup d'archet : le contrôleur 102
(posé par `ornaments.fsx` après la première note) fait démarrer l'échantillon après son attaque, le 68 raccourcit
le relâchement des notes intérieures. Le catalogue joue ces copies.

### Cordes qui suivent la partition (VSCO)

Trois scripts fabriquent les instruments du Printemps I, validés à l'écoute ; chacun explique ses mesures en tête de fichier :
`sfzbow.fsx` (violon solo : coup d'archet ou liaison choisis par le contrôleur 20), `sfzstroke.fsx` (prises alternées, attaques
égalisées, trémolos enregistrés, relais d'archets) et `sfzcenter.fsx` (échantillons recentrés, pour que `place` décide seul de la
position). Pour tout refaire, avec `V` le dossier VSCO-2-CE de la banque, après `sfzxfade.fsx` (et `sfzbow.fsx` pour le solo) :

```
sfzstroke.fsx $V/SViolin-KS-bow.sfz "Sustain Vibrato" --trill-db -3.5 --short 0.7 --tuned $V/SViolin-KS-tuned-xfade.sfz --tremolo Tremolo --rotate 0 --out SViolin-KS-bow-stroke.sfz
    (deuxième et troisième solistes : --rotate 1 --out SViolin-KS-bow-stroke-2.sfz, --rotate 2 --out SViolin-KS-bow-stroke-3.sfz)
sfzstroke.fsx $V/ViolinEns-KS-xfade.sfz Sustain --onset Spiccato --trill-db -5.5 --slur-db 3 --tremolo Tremolo --out ViolinEns-KS-stroke.sfz
    (violons II : --rotate 1 --out ViolinEns-KS-stroke-2.sfz ; altos : ViolaEns ; violoncelles : CelloEns et --tremolo-trim 45=-3)
sfzcenter.fsx $V/<chaque instrument obtenu>
sfzeven.fsx $V/<chaque violon solo recentré> "Sustain Vibrato"
sfzsteady.fsx $V/<chaque violon solo obtenu> "Sustain Vibrato" --spiccato Spiccato   (pupitres : Sustain, sans --spiccato)
sfzlevel.fsx $V/SViolin-KS-xfade.sfz "Sustain Vibrato"   (toutes les notes au même niveau, trilles comprises : SViolin-KS-xfade-level.sfz)
sfznatural.fsx $V/SViolin-KS-bow-stroke-center.sfz "Sustain Vibrato" --from $V/SViolin-KS-xfade-level.sfz --out SViolin-KS-bow-natural-center.sfz
sfzflat.fsx $V/SViolin-KS-bow-natural-center.sfz $V/SViolin-KS-bow-natural-flat.sfz --trill-db 5   (toutes les notes au même niveau, façon de jouer par façon de jouer)
    (deuxième et troisième solistes : SViolin-KS-bow-stroke-2-center.sfz → SViolin-KS-bow-stroke-2-flat.sfz, -3-center → -3-flat)
sfzslurs.fsx $V/SViolin-KS-bow-natural-flat.sfz $V/SViolin-KS-bow-natural-varied.sfz   (plusieurs départs pour les notes liées)
    (deuxième et troisième solistes : SViolin-KS-bow-stroke-2-flat.sfz → -2-varied, -3-flat → -3-varied)
sfzsingle.fsx $V/SViolin-KS-bow-natural-center.sfz $V/SViolin-KS-bow-natural-single-center.sfz --skip G2_v1 --skip G2_v2 --skip A2_v1 --skip A2_v2 --skip E3_v2 --skip G3_v1 --skip A3_v1 --skip E4_v1 --skip E4_v2   (une seule prise par note rapide : un soliste, pas deux ; les prises écartées pincent quand on les répète vite)
    (violon solo de l'Été I : son d'origine sur les notes longues détachées, traits rapides et liaisons de l'autre)
```

À la lecture, `bank play` tire le reste de la partition, d'après ces clés du son dans `instrumentation.toml` :

- `fast_below_ms` : sous cet écart entre deux notes, la version rapide du son (contrôleur 25), l'archet déjà lancé ; `steady_below_ms` d'une voix passe avant ;
- `slurs` : liaisons (contrôleur 20) ; `tremolo_below_ms` : notes répétées jouées avec le trémolo enregistré (contrôleur 21), seuil qu'une voix du descriptif peut remplacer ;
- `bow = { gap_ms, slur_ms }` : silence après une liaison et entrée fondue des notes liées (contrôleur 23), à partir de 0,3 s : sur des
  doubles croches, ils hachent le trait. Sans eux, on entend les coups d'archet à l'envers dans un mouvement lent. Une voix du descriptif peut le remplacer et ajouter, pour un mouvement
  lent, `every_stroke` (silence avant tous les coups d'archet) et `held_trills` (trille sur une seule note tenue dont la hauteur
  alterne : l'archet ne rebondit pas ; `trill_db` règle son niveau) ; `slur_db` remonte les notes liées longues, plus faibles faute d'attaque d'archet ; `slur_from_ms` change le seuil de 0,3 s ; `slur_hold` (0,5) est la part de l’entrée d’une note liée pendant laquelle la précédente tient encore, `slur_damp` (0 à 1) raccourcit la queue de la note quittée : un soliste à 0 se dédouble dans un mouvement lent ;
- `string_ring`, dans une voix du descriptif : dans un long trait qui alterne entre deux cordes (bariolage), la note tient sous la suivante, de 0 (coupée) à 1 (jusqu'au retour de sa corde) ;
- `repeat_ring`, dans une voix du descriptif : résonance laissée à une note rejouée aussitôt (attaques à moins de 0,3 s, au-delà de `steady_below_ms`), de 0 (silence et relâchement court) à 1 (ni l'un ni l'autre) ;
- `tremolo_lead_drop`, dans une voix du descriptif : vélocité retirée à la note détachée qui lance un trémolo enregistré sur la même hauteur ; `tremolo_end_drop` : à celle qui le termine ;
- `tremolo_skip_ms`, dans une voix du descriptif : le trémolo enregistré part plus loin, après son accent de départ (contrôleur 26, 0 à 500 ms) ;
- `bounce = { bars = [1, 29], weak_drop, weak_length, offbeat_drop, rise, level, hall, compress, fast_repeat_gap, tremolo_drop, melodic_bow, pedal_strokes, detach }`, dans une voix du descriptif : rebond d’une danse à trois temps sur ces mesures (un appui par mesure, temps faibles plus légers et plus courts, ligne qui enfle vers l’aigu) ; une liste de tables change d’humeur selon les mesures, `hall` (jusqu’à 508) et `compress = { threshold, ratio, gain }` y changent la part de salle et la compression de la voix pendant la lecture, `melodic_bow` (0 à 1) y donne à un trait détaché un archet qui suit la mélodie (première note de la mesure et sommet appuyés et plus longs, notes de passage légères, mesures plus engagées quand la phrase monte, relâchées quand elle redescend ; en triples, seule une note répétée toute la mesure change : attaque, retrait, puis elle enfle) au lieu d'alterner fort-faible, `detach` (0,3 à 1) y sépare les doubles sans liaison écrite (part du temps où l'archet tient), `pedal_strokes = true` y varie le coup d'archet, la longueur et la force d'une note posée qui revient toujours la même, `tremolo_drop` y baisse le trémolo enregistré (proche, au loin : le son direct baisse et se resserre, la salle reste) ;
- `written_tremolo = { bars = [60, 68], hold = [55, 67] }`, dans une voix du descriptif : trémolo que la partition abrège (barres sur la hampe) et que le MIDI rend en notes tenues, joué avec le trémolo enregistré ; `hold` : hauteurs liées sur tout le passage ; plusieurs passages : `bars = [84, 85, 94, 95]` ; une alternance rapide de deux hauteurs y tremble sur les deux ensemble ;
  règle de l’hélicoptère : un pupitre qui alterne deux hauteurs en triples (au moins huit notes à moins de 0,13 s) ne se joue pas note à note. Collées, les notes fondent en nappe ; séparées par des silences réguliers, tout l’orchestre hache le son dix fois par seconde. Le lecteur signale les passages qui n’ont pas `written_tremolo` (« consider written_tremolo »), sans rien changer ;
- `stroke_bars = [22, 25]`, dans une voix du descriptif : mesures où des notes répétées très vite restent des coups d’archet un par un, en crescendo vers l’arrivée, au lieu du trémolo enregistré (soliste seulement) ;
- `slur_bars = [141, 141]`, dans une voix du descriptif : mesures jouées d’un seul archet, sans liaison écrite ;
- `fast_slur_overlap`, dans une voix du descriptif : part de la note suivante pendant laquelle une note liée rapide tient encore (0,45 sans lui) ; chaque note y entre aussi plus doucement et l’appui sur le temps est lissé ;
- point d’orgue (cordes à liaisons, sans réglage) : le dernier cinquième de la tenue (0,3 à 0,9 s) se tait à tous les pupitres avant la reprise ; la durée totale ne change pas ;
- `fast_repeat_gap`, dans une voix du descriptif : silence avant une note rapide rejouée sur la même hauteur, en part de l'écart entre les deux (0,08 sans lui) ;
- `level` et `synth`, dans une voix du descriptif jouée par un plugin : son volume en dB (-24 à 6) et, pour le Moog, ses réglages en écarts autour du preset, `{ brightness, attack, length, dynamics, glide, movement, lfo_target, lfo_rate, lfo_depth, lfo_ramp }` ; une clé absente vaut celle du preset. Écrits par « Keep » au dock ; `glide` va de -100 (aucun glissé, même si le preset en a un) à 100 ; un autre son oublie `synth`, et un son sans plugin reçoit `level` dans son `volume` ;
- `play`, dans une voix du descriptif : le son nu et ses intentions, sans aucune des retouches de cette liste (`bow`, `steady_below_ms`, trémolos, décalages…). La respiration à la fin des points d’orgue reste. `play = {}` prend les valeurs du son ; `{ slur_onset, slur_gap, repeat_gap }` les change, en % de la note (0 à 50) : entrée en fondu d'une note liée, silence à la fin d'une liaison, silence avant une note répétée. Réglé au dock. Seulement avec un son dont le catalogue a `play = { …, rise_ms, fall_ms, file? }` : ses propres valeurs, les temps mesurés sur lui (plein niveau, extinction de 30 dB) qui bornent ces parts, et la version du SFZ qui sait entrer en fondu (`sfzplay.fsx`) si le sien ne sait pas. Les SFZ `-play` sont dans `soundfonts/`, hors de git : les recréer sur chaque poste ;
- `steady_below_ms`, dans une voix du descriptif : notes plus rapprochées que ce seuil jouées sur l'échantillon de la note, avec de petites variantes (contrôleur 25), et à peine détachées ; les prises transposées y feraient des accidents, une prise unique une mitraillette ;
- `even = { from_bar, amount }`, dans une voix du descriptif aussi : prises alternées ramenées au même niveau à partir d'une mesure
  (contrôleur 24) ;
- `written_trill = { rubato, swell }` : battement écrit en toutes notes, qui s'anime et enfle au lieu de rester égal ;
- `ensemble` : `repeat_gap_ms` (silence avant une note rejouée), `drift_ms` et `note_ms` (pupitres légèrement décalés),
  `trill_start_drop` (première note des trilles), `rebow_s` (changement d'archet des notes trop longues, contrôleur 22).

Dans le descriptif, une voix peut avoir `place` (-100 à 100) et `solo = { sound, velocity, tutti_bar }` (un seul violon de « Solo » à « Tutti » ; `tutti_bar` : mesure du retour quand l'édition a oublié le « Tutti »).
Attention : `[else/midi]` ne garde pas l'ordre des événements d'un même instant ; ne jamais y poser deux valeurs d'un contrôleur, ni
la fin et la reprise d'une même note.

## Images de la partition pour le relais

`scoreframes.fsx` prépare les images que le relais montre pendant une coupure (`SCORE_DIR`, voir `relay/README.md`). Le serveur de musique doit
tourner (ports 3000 et 9180) ; il faut aussi Chrome et ImageMagick (`magick`).

```bash
dotnet fsi bank/scoreframes.fsx <dossier> all --sides
```

Un seul morceau : son `.mid` à la place de `all`. Deux moitiés côte à côte : `--part 1/2` et `--part 2/2`. Fond noir seul, 16 couleurs : 27 Mo pour
63 morceaux. À refaire quand une gravure, un titre ou un passage change.
