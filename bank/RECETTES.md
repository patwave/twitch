# Recettes de la banque

Pour un agent qui exécute les tâches courantes de la banque sans connaître tout le projet. Chaque recette
dit quoi lancer, à quoi on reconnaît que c'est bon, et les pièges connus. **Quand une recette dit « rendre
la main », on s'arrête et on demande** : ce sont des choix musicaux ou du code nouveau.

## 0. Règles qui valent pour tout

- Deux dépôts sous `~/repo` : `twitch` (public : les outils F#, jamais de musique) et `stream-midi` (privé : les
  données seulement, jamais de `.fsx` ni de `.pd`). Les commandes `bank` se lancent depuis `~/repo/stream-midi`.
- Scripts : F# seulement (`dotnet fsi`), jamais de Python, même jetable. Fichiers temporaires dans le dossier de
  travail temporaire de la session, jamais dans un dépôt.
- Code, noms et tout ce qu'un programme affiche : en anglais. Commentaires, docs, descriptifs : en français.
- Aucun chemin absolu ni propre au poste dans un fichier du dépôt.
- **Jamais de commit ni de push sans demande.** Jamais d'enregistrement audio dans un dépôt.
- Une erreur d'écriture de la partition se corrige dans la partition (`score.patch`, `edits.json`), jamais
  dans les scripts.
- Après un changement d'un outil de `bank/cli/` ou d'une étape d'interprétation (`Tempo.fs`, `Phrase.fs`…,
  compilées dans `bank`) : `dotnet fsi ~/repo/twitch/bank/cli/installer.fsx`.
- **Mesurer, ne pas déduire** : une valeur (tempo, numéro de mesure, durée) se lit dans les fichiers produits,
  pas en calculant de tête.
- **Aucun son de soundfont dans un descriptif** (les `sound` dont le rendu est `sfont` dans
  `instrumentation.toml` : `strings`, `solo-violin`, `piano`…). Chaque voix de Pd en charge sa propre copie
  (environ 180 Mo pour FluidR3, mesuré) et ne la libère jamais. Prendre les sons SFZ (VSCO, Salamander) ou VST.

## 1. Droits : peut-on prendre ce morceau ?

1. Le compositeur est mort depuis plus de 70 ans (au 1er janvier). Sinon : on ne prend pas.
2. La séquence vient de Mutopia (domaine public ou CC) : la licence est dans `build.json` après l'acquisition.
3. La pièce a une partie chantée : rendre la main (il n'y a pas de son de voix ; il faut choisir l'instrument).

## 2. Trouver une œuvre sur Mutopia

Mutopia est un dépôt GitHub, `MutopiaProject/MutopiaProject`, un dossier par compositeur sous `ftp/`
(`BizetG`, `VerdiG`, `BachJS`…).

```sh
gh api repos/MutopiaProject/MutopiaProject/contents/ftp --jq '.[].name'            # les compositeurs
sha=$(gh api repos/MutopiaProject/MutopiaProject/contents/ftp --jq '.[] | select(.name=="VerdiG") | .sha')
gh api "repos/MutopiaProject/MutopiaProject/git/trees/$sha?recursive=1" --jq '.tree[].path' | grep '\.ly$'
```

Le titre, l'instrumentation et la licence sont dans l'en-tête du `.ly` (`mutopiatitle`, `mutopiainstrument`,
`license`) : `curl -s https://raw.githubusercontent.com/MutopiaProject/MutopiaProject/master/ftp/<chemin>.ly`.

## 3. Acquérir et préparer

```sh
GITHUB_TOKEN=$(gh auth token) dotnet fsi ~/repo/twitch/bank/acquire.fsx ftp/<chemin> pieces/<Compositeur>/<Œuvre>
bank prepare $PWD/pieces/<Compositeur>/<Œuvre> <préfixe>        # préfixe en minuscules : carmen-prelude
```

C'est bon quand `prepare` finit par `prepare OK`. Sinon, selon le message :

| Message | Cause | Parade |
|---|---|---|
| `allow list: source refused` + `function refused: …` | du Scheme dans la source (souvent de la gravure seule) | retouche `"stage": "review"` dans `edits.json` qui retire la fonction **et** ses appels ; un fichier refusé est contrôlé même s'il n'est plus inclus : vider aussi sa définition |
| `LilyPond failed` + `Guile … Expecting integer` | syntaxe ancienne (ex. `\ottava #0|` collé) | retouche sans `stage` (après conversion), voir le texte converti dans `corrections.patch` |
| `no *-score.ly, and N .ly files with a \score block` | l'œuvre publie aussi ses parties séparées | `"scoreFile": "<partition générale>.ly"` dans `build.json` (soliste et piano : souvent `Piano.ly` ; la portée du soliste y est sans nom, voir la section 5) |
| `LilyPond failed` sans autre message | pas de bloc `\midi` (ex. `%\midi{}` en commentaire) ; `prepare` n'affiche que les lignes d'erreur de LilyPond | retouche `review` qui rétablit `\midi{}`, **et `\layout{}`** s'il est commenté aussi : un `\score` avec un `\midi` seul ne grave plus rien (page blanche dans `bank play`) |
| convert-ly : `impossible de déterminer la version`, puis erreurs de syntaxe (`-\|`, `\times`…) | un `.lyi` inclus sans `\version`, donc jamais converti | retouche `review` qui ajoute en tête de chaque `.lyi` le `\version` de la source |
| `unexpected MUSIC_IDENTIFIER` sur `\deprecateddim` | la source redéfinit `\dim` ; convert-ly le renomme | retouche sans `stage` qui remet `\dim` |
| `edit found 0 time(s)` sur un `before` de plusieurs lignes | fins de ligne CRLF dans le fichier (`file <fichier>` le dit) | écrire `\r\n` dans le `before` |
| `DIFFERENCE from reference` | voir la section 4 | — |
| `no published reference to compare` | pas de MIDI publié pour ce bloc | normal ; la construction le dit aussi |

`edits.json` : une liste de `{ file, stage?, before, after, reason, count? }`. `before` doit apparaître exactement
une fois (ou `count` fois, pour un passage recopié tel quel à la reprise). Une raison en français, qui dit pourquoi.
Pour écrire un `before` sur plusieurs lignes, générer le JSON par un petit script F# (`System.Text.Json`) plutôt
qu'à la main : un `\n` tapé dans le shell se confond avec le `\n` de `\new`.

## 3 bis. Importer un simple fichier MIDI

Pour la musique récente, sans partition LilyPond. D'abord **lire la page d'origine** : la licence doit couvrir la musique et le fichier
(une reprise d'un tube, d'un thème de jeu ou de film n'est jamais libre, même si la page l'affirme). Dans le doute, **rendre la main**.

```sh
bank import <fichier.mid> --title "…" --composer "…" --license "CC BY 4.0" --source "<adresse de la page>" --style synthwave --dry-run
```

`--dry-run` montre les voix, leurs rôles et leurs sons ; sans lui, le morceau est écrit dans `pieces/<Auteur>/<Titre>/`, prêt à jouer.
Le fichier d'origine reste dans `source/` ; `bank run` refait le reste à partir de lui et du descriptif.

- Le jeu du fichier (nuances, longueurs, pédale, pitch bend) est gardé : `as_played = true`. `--interpret` applique nos règles à la place, pour
  un fichier tout plat. Jusqu'à douze tempos, écrits sur un temps, vont en `[[tempo]]` et se changent au dock ; au-delà, ceux du fichier restent.
- La batterie (canal 10) devient une seule voix, `drums:`, qui joue les frappes du fichier telles quelles, même avec `--interpret` ; son kit vient du
  style. Les mesures vides du début sont retirées. Quinze voix au plus.
- Pas de partition à l'écran. Description, tags, humeur et passages restent à écrire (section 6).

## 4. Écart avec la référence Mutopia

On classe d'abord :

```sh
bank cmp reference/<ref>.mid <préfixe>-1.mid --ignore-durations     # les attaques seules
dotnet fsi ~/repo/twitch/bank/refdiff.fsx reference/<ref>.mid <préfixe>-1.mid
```

| Constat | Explication habituelle | Décision |
|---|---|---|
| attaques identiques, durées différentes | LilyPond 2.24 raccourcit les notes piquées | accepter, `"differenceType": "durations"` |
| notes « en plus » de même hauteur qu'une note qui sonne déjà | notes communes à deux voix, rejouées au lieu d'être fondues | accepter |
| seconde note d'un agrément en plus | l'ancienne version perdait l'agrément | accepter |
| beaucoup de notes décalées d'une même petite valeur, sur une seule portée | référence désynchronisée (ancien LilyPond et agréments) : vérifier que la référence tombe hors de la grille et la nôtre dessus | accepter |
| notes décalées d'une octave | ancien mode relatif | retouche dans `edits.json` |
| vraies notes manquantes | défaut de conversion | **rendre la main** |

Accepter = dans `build.json`, la cible prend `"acceptedDifference": "<ce qui a été vérifié, la date, où>"`.
`"differenceType": "durations"` seulement quand les attaques sont identiques ; sinon `acceptedDifference` seul.
`refdiff.fsx` ne dit pas si une note en plus re-frappe une note qui sonne déjà : le vérifier dans les deux MIDI.
Puis `bank run <Œuvre>` doit dire `accepted difference` et `build OK`.

## 5. Pistes nommées

`bank dump <fichier>.mid` : chaque piste doit avoir un nom (`upper:`, `violinone:`…), sinon le descriptif ne
peut pas la désigner. Sans nom : retouche `"stage": "review"` qui remplace `\new Staff` par
`\new Staff = "<nom>"` (noms en anglais, sans espace), puis `bank prepare` à nouveau.

## 6. Le descriptif (`<préfixe>-1.toml`, à côté du `.mid`)

Partir d'un descriptif existant du même genre : piano (`Debussy/Arabesques/1`), cordes (`Bach/Air`), soliste et
accompagnement (`Faure/DollyBerceuse`), opéra en réduction (`Verdi/TraviataBrindisi`).

Le `events.tsv` n'existe qu'après un premier `bank run` : écrire d'abord un descriptif minimal (tête, une voix
par piste), lancer `bank run`, puis lire la forme et compléter.

La forme d'abord : `dotnet fsi ~/repo/twitch/bank/form.fsx $PWD/<préfixe>-1.events.tsv`. Elle donne, par mesure,
les reprises du matériau (`= n`), la note la plus aiguë et les indications.

En tête :
- `title`, `composer`, `catalog`, `key` (lire l'armure : `grep '\\key' source/*.ly`),
  `time_signature`, `bars` (dernière mesure qui a des notes), `rubato`, `hall`, `description`, `tags`, `mood`,
  `styles` (un ou plusieurs noms de `styles.toml`, à la racine de la banque ; un style qui manque s'y ajoute, `bank doctor` signale les inconnus).
- `[rights]` : `composer_death`, `sequence_license`, `credit` (source Mutopia avec son numéro, saisie, licence, sons).
- **Tempo** : `tempo_marking` doit être un terme de `[terms]` de `interpretation.toml` (`bank tempo <morceau>`
  montre le résultat). Sans indication dans la partition, ou avec un métronome écrit : `[[tempo]] bar = 1,
  bpm = N`, et **`bpm` se compte dans la battue de la mesure** (3/8 battu à un temps : la mesure ; 6/8 : la
  noire pointée), pas toujours en noires. Un terme absent de la table s'y ajoute, avec un commentaire daté.
  Un tempo choisi sans indication écrite : le dire en commentaire, et le signaler. `bank tempo` exige un
  `tempo_marking` reconnu même quand un `[[tempo]]` est à la mesure 1.
- Les tables `[[tempo]]`, `[[dynamics]]`… viennent **après** toutes les clés de tête : en TOML, une clé écrite
  après une table lui appartient (`bars` placé après un `[[tempo]]` disparaît de la tête).
- **Nuance** : si la partition n'écrit rien au début, `[[dynamics]] bar = 1, level = "piano"` (niveaux :
  `[dynamics]` de `interpretation.toml`). Regarder d'abord `events.tsv` : une ligne de nuances entre les portées
  (`\new Dynamics`) y sort sous son nom (ou « dynamics ») et vaut pour tout le piano. Ne pas recopier en
  `[[dynamics]]` ce que la partition écrit déjà : à la même mesure, le descriptif l'emporte sur la partition.
  « più p », « p très doux », « pp espressivo » sont lus (le signe en tête ; « più p » = `piu-piano`).

`[[voices]]` : une par piste, `track` = le nom de la piste **avec ses deux-points** (`upper:`), `instrument`
(en français), `sound` (une clé de `[sounds]` de `instrumentation.toml`), `role` (`melody`, `countermelody`,
`harmony`, `bass`), `pedal = "auto"` et `voicing = "top"` pour un piano, `soloist = true` pour un soliste.
Ne pas choisir les sons : `bank orchestrate <quoi>` remplit `sound` pour chaque voix qui n'en a pas, d'après l'instrument
écrit, sinon le style et le rôle (règles : `orchestration.toml`, dans la banque), et dit pourquoi. Il lit le MIDI : le lancer
quand les pistes sont nommées. Une voix de batterie (`role = "drums"`) reçoit un kit ;
sans ce rôle, elle reste sans son et le morceau n'est pas prêt : **rendre la main**.

`[[passages]]` : `start`, `end`, `tags`, `intent`, et pour un texte chanté `sonnet` (le vers). Règles :
- les mesures sont celles de la partition gravée (`events.tsv`, `form.fsx`), jamais calculées depuis des noires ;
- les passages se suivent sans trou, du premier au dernier ; on coupe aux doubles barres, aux changements
  d'indication et aux retours du matériau ;
- 4 à 6 tags par passage, pris d'abord dans le vocabulaire déjà employé (voir `grep -h '^tags' -r --include=*.toml`),
  pour que les moments ouverts des trames trouvent des candidats ;
- `intent` : ce qu'on entend, en une phrase.

Ce qu'on n'écrit pas : une affirmation historique ou musicale qu'on n'a pas vérifiée (dans la partition ou une
source). Un fait incertain se dit « à vérifier », ou ne s'écrit pas. Jamais de notice de programme recopiée.

## 7. Construire, interpréter, vérifier

```sh
bank run <quoi>           # comme pour play : numéro, nom de mouvement (chapitres-2), œuvre (Villanelle) ou chemin ; refait seulement ce qui a changé
bank status               # rien ne doit rester « out of date »
bank info <Œuvre>         # le descriptif relu : passages, mesures, intentions
bank list <mot>           # le mot trouve-t-il le morceau et ses passages ?
bank doctor               # diagnostic de toute la banque
bank scores <dossier jetable> <mots> --engrave   # grave la partition : avec ENGRAVE=false, le serveur ne le fait jamais, et la vue reste vide
```

Un `bank run` sans argument relance tout ce qui est périmé : sauvegarder d'abord les `*.played.mid` (copie dans
le dossier temporaire), puis comparer (`cmp`) et expliquer toute différence.

## 8. Trames du stream

Format : `stream-midi/programs/README.md`. Vérifier : `bank program <nom>`. Un moment ouvert qui a moins de
candidats que de places au vote est signalé : élargir ses tags ou sa durée, ou ajouter des tags aux passages.

## 9. Pièges déjà rencontrés

- `awk` sur un `events.tsv` : `LC_ALL=C awk …`, sinon la virgule décimale française fausse les nombres.
- Les instants des `events.tsv` sont en rondes, ceux de `bank cmp` en noires.
- Un instant comme `33.875-0.0625` : instant principal, puis décalage d'un agrément.
- `perl -i` sur un fichier UTF-8 peut réencoder tout le fichier : préférer l'outil d'édition ou un script F#.
- Le `.mid` de la banque change quand on renomme les portées : c'est voulu, les notes restent identiques à la référence.
- `bank` installé n'est pas `bank/cli` compilé : réinstaller après chaque changement de la CLI.
- Collection Mutopia en sous-dossiers (Préludes de Debussy) : `acquire.fsx` sur la collection aplatit et casse
  les `\include` ; acquérir chaque sous-dossier (`…/L117-prel-N/L117-prel-N-lys`). Même nom de fichier dans deux
  sous-dossiers (K. 525, `cello.ily`) : l'outil s'arrête (`two source files have the same name`).
- `\score` MIDI dans un `.ily` inclus : `prepare` dit `no \score block at the start of a line`. Retouche `review`
  qui recopie le bloc à la place du `\include`, plus `scoreFile`.
- MIDI de référence nommés `score.mid`, `score-1.mid` (sans « -score ») : `prepare` ne les rapproche pas (`no
  published reference`). Comparer avec `bank cmp`, puis les déclarer dans `build.json` ; un nouveau `prepare` les efface.
- Premier `[[tempo]]` : `bar = 0`, avec ou sans levée (`bar = 1` laisse le tout début au tempo du terme, vu sur Bach, double concerto III). Un changement de chiffrage ramène le tempo au
  milieu de la plage du terme : une entrée `[[tempo]]` à chaque changement.
- `tempo_marking` doit être un terme de `interpretation.toml` ; un tempo écrit seulement dans le bloc gravé
  n'apparaît pas dans `events.tsv`, le descriptif doit le redonner. Ajouter un terme rend toute la banque « out of date ».
- `refdiff.fsx` compare les pistes par numéro : une piste vide en plus dans la référence donne un faux écart
  énorme ; se fier à `bank cmp`.
- Noms de pistes `portée:voix` (`lower:3`, `:SoloViolinI`, deux-points initial compris) : la voix du descriptif
  reprend le nom complet.
- `events.tsv` existe dès `bank run`, même si l'interprétation échoue faute de tempo : on peut écrire passages
  et description avant de trancher le tempo.
- Notes rangées dans l'autre piste que la référence (mêmes attaques, autre portée) : ne pas accepter sans
  regarder. Ce peut être un `\change Staff` sans retour dans la source (Saisons, août : la main droite restait
  sur la portée du bas, mélodie comprise), que l'interprétation jouerait comme un accompagnement. Corriger par
  une retouche qui ajoute la remontée, puis comparer de nouveau piste par piste.
- Notes répétées (cordes surtout) : l'interprétation ne les humanise pas partout (Beethoven, concerto : elles
  sonnent mécaniques, contrairement à Vivaldi). En écrivant un descriptif, repérer les passages de notes
  répétées et les noter dans `[to_listen]` avec leurs mesures.
