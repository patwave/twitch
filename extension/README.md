# Extension Gentle Stream (Firefox)

Phase 2 de Gentle Stream : la protection côté spectateur. Firefox seulement (pas de Chrome ni de Safari).
L'extension fait passer le son des lecteurs Twitch et YouTube par Sound Guard : le même cœur C++ que le filtre
OBS (`obs/sound-guard-plugin/src/sound-guard-core.cpp`), compilé en WASM et exécuté dans un AudioWorklet.

Une extension de navigateur s'écrit forcément en JavaScript : c'est l'exception à la règle « F# pour les
outils ». Le traitement, lui, est le C++ des plugins ; le script de construction est en F#.

## Construire

```
EMSDK=<dossier d'emsdk> dotnet fsi extension/wasm/build.fsx
```

Produit `extension/sound-guard.wasm` (ignoré par git). `em++` est cherché dans `$EMSDK`, puis dans le `PATH`,
ou passé en argument.

## Essayer

1. Firefox → `about:debugging#/runtime/this-firefox` → « Charger un module complémentaire temporaire… »,
   choisir `extension/manifest.json`. Le module reste chargé jusqu'à la fermeture de Firefox.
2. Ouvrir (ou **recharger**, s'il était déjà ouvert) un onglet Twitch ou YouTube qui joue, et cliquer
   une fois dans la page : Firefox ne démarre pas le son sans geste de l'utilisateur.
3. Le bouton de l'extension (menu Extensions, la pièce de puzzle ; l'épingler pour le garder visible) porte
   un badge d'état : `…` gris, en attente d'un lecteur ; `skip` gris, lecteur laissé intact par le
   garde-fou ; `!` orange, cliquer dans la page ; `ERR` rouge, échec ; `↻` orange, l'extension a été rechargée : recharger l'onglet (le son
   passe encore par l'ancienne version, qui n'écoute plus le panneau) ; `42%` orange, calibrage du niveau
   habituel en cours ; puis `on` ou `off`, en vert si le
   son passe bien par l'extension, en orange sinon.
4. Un clic sur le bouton ouvre le panneau : types de traitement et leurs crans, préréglages, niveau habituel (avec un bouton
   pour le recalibrer) et état de l'onglet, mis à jour chaque seconde (niveaux, référence, ce que Sound Guard
   a retiré), avec un bouton pour le copier.

## Types de traitement

Le panneau ne propose plus de profils par trouble : à l'écoute, les profils voisins ne se distinguaient pas, et les
seuils des études (mesurés sur des sons acoustiques) ne collent pas à un lecteur numérique, qui varie bien plus.
On coche les types de traitement voulus, chacun avec son niveau en 4 crans (Light, Medium, Strong, Drastic) ; un
interrupteur général laisse passer le son intact. Les mêmes réglages pour tous les onglets (`browser.storage.local`,
clé `soundGuard` : `{ on, mask, levels }`). Ce n'est pas un soin.

| Type | Ce qu'il fait | Du cran Light au cran Drastic |
|---|---|---|
| Sudden jumps | limiteur de montées | montée permise 200 → 40 dB/s, plancher −10 → −22 LU |
| Restarts after a silence | quand le son retombe de 15 dB, le niveau atteint est oublié et la reprise adoucie (avec les sauts seulement) | oubli limité à 6, 12, 18 dB sous le dernier sommet ; sans limite au cran Drastic |
| Repeated hits | coups en série (tirs, claquements, percussions) : après chaque coup, le niveau permis rejoint vite le fond, pour que le suivant soit jugé comme le premier (avec les sauts seulement) | marge au-dessus du fond 6 → 0 dB ; Drastic : chaque coup d'une série réduit de 2 dB de plus (8 dB au plus) |
| Loud passages | plafond relatif au niveau habituel | +8 → +2 LU, ratio 3 → 8 ; dès le calibrage à partir de Strong ; Drastic freine aussi la montée du niveau habituel au-dessus de −18 LUFS |
| Harsh highs | creux dynamiques entre 2,5 et 14 kHz | creux maximal 9 → 18 dB ; dès le calibrage à partir de Strong |
| Ear-sensitive range (2–5 kHz) | creux large vers 3,2 kHz quand la zone la plus sensible de l'oreille prend plus de place que d'habitude dans ce stream (cris, voix saturées, alarmes) | marge au-dessus de la part habituelle 12 → 4 dB, creux maximal 4 → 12 dB |
| Continuous pure tones | creux étroit sur une note pure tenue (flûte, sifflet, bip) | creux maximal 4 → 18 dB, après 1 → 0,3 s de tenue |

Les crans Light, Medium et Strong reprennent les préréglages doux, équilibré et protégé du filtre OBS ; Drastic est
le mode retenu à l'écoute pour suivre un stream avec une grosse migraine. Valeurs dans
`obs/sound-guard-plugin/src/sound-guard-treatments.cpp`, partagées par le WASM et l'outil d'analyse.

Sur Twitch, une voix reprend à +35 à +41 dB après un silence : sans *Restarts after a silence*, elle passe intacte
dès qu'elle revient au niveau de la phrase précédente. La flûte de la capture du 2026-12-16 (533 Hz, fondamentale
20 dB au-dessus de ses harmoniques, sous le niveau habituel) n'était touchée par aucun autre type.

Sans *Repeated hits*, le limiteur de montées s'habitue : sur 10 coups à +25 dB toutes les 0,7 s (signal d'essai), la
réduction tombe de 22 à 2 dB au cran Drastic ; avec, elle reste vers 19 dB (Medium) ou monte à 27 dB (Drastic). Un coup
compte s'il dépasse le fond de 10 dB et que le limiteur le réduit d'au moins 3 dB : sinon la parole le déclenchait.
La part de 2–5 kHz varie de −9 à −23 dB (médiane) selon le stream et monte par moments à presque tout le son ;
*Harsh highs* n'y retirait que 1 à 2 dB. Sa part habituelle est une médiane glissante, apprise sur le son proche du
niveau habituel.

**Préréglages.** Light, Hyperacusis (le réglage par défaut), Migraine, Migraine attack (les cinq premiers types au cran
Drastic : le mode retenu à l'écoute), Autism, Startle PTSD : ils ne font que cocher des cases et choisir des crans,
qu'on ajuste ensuite.

**Niveau habituel.** Sound Guard juge « trop fort » par rapport au niveau habituel du flux. Il se calibre au début de
chaque vidéo, sur ses 10 premières secondes de son (les silences ne comptent pas), en partant de −18 LUFS, puis suit
les 3 dernières minutes. Pendant le calibrage, le limiteur de montées agit déjà (il juge d'après le niveau qui
précède le saut) ; le plafond et les aigus attendent, sauf à partir du cran Strong : ils jugent alors d'après
−18 LUFS, ou le niveau déjà entendu s'il est plus bas. *Recalibrate now* recale le niveau habituel sur ce qui joue,
quand le flux change beaucoup (nouvelle scène, nouveau jeu) : à presser pendant que le son est à un niveau confortable.

**Après un rechargement de l'extension, recharger l'onglet.** L'ancien moteur reste branché sur le lecteur, garde
ses réglages et n'écoute plus le panneau ; le nouveau ne fait rien et le badge affiche `↻`.

Sound Guard retarde le son de 20 ms pour anticiper les attaques : l'image a donc 20 ms d'avance.

## Capturer un passage

Retiré de la version publiée (0.3.0) : le code est dans le commit 7ea5061, à reprendre pour une version de réglage.
Le processeur gardait en continu les 60 dernières secondes du son qu'il reçoit (son d'origine, volume du lecteur
retiré, même en Off). « Save the last 60 s » les enregistrait dans `Téléchargements/gentle-stream/` : le son reçu en WAV
(flottant 32 bits), le son sorti du traitement (`-out.wav`, pour vérifier qu'il agit sur ce qu'on entend), et un
`.json` avec les réglages, le niveau habituel appris, la ligne d'état du panneau et la commande d'analyse, qui rejoue
le passage dans l'état du moment :

```
obs/sound-guard-plugin/build_tools/sound-guard-analyze <capture>.wav <dossier> --treatments jumps:3,restarts:2,loud:1 --reference -23.4
```

Ces captures restent sur le poste : elles ne vont pas dans le dépôt.

## Limites

- **Garde-fou** : un lecteur branché sur Web Audio ne se débranche plus, et une source venue d'une autre
  origine sans autorisation (CORS) ou protégée (DRM) y donnerait du silence. L'extension ne branche donc que
  les flux construits par la page (`blob:` de Media Source, le cas de Twitch et YouTube) ou de même origine,
  et laisse les autres intacts. Un lecteur qui passe en DRM après coup (films payants de YouTube) n'est pas
  encore détecté.
- **Lecteurs qui tournent dans une autre extension** : Alternate Player for Twitch.tv ouvre la chaîne sur sa
  propre page (`moz-extension://…/player.html`). Firefox n'y lance aucune autre extension, par sécurité :
  Gentle Stream ne peut pas traiter ce son, et son bouton garde l'infobulle de départ. Seule l'extension
  qui possède le lecteur pourrait y brancher un traitement.
- **Une vidéo ne se branche qu'à un seul traitement du son** : une autre extension qui traite le son du même
  lecteur (amplificateur, égaliseur) entre en conflit avec Gentle Stream ; la seconde à se brancher échoue.

## Fichiers

- `engine.js` : branche chaque lecteur sur l'AudioWorklet (`createMediaElementSource`), avec le garde-fou.
- `sound-guard-processor.js` : le processeur de l'AudioWorklet, qui fait tourner le WASM.
- `wasm/sound-guard-wasm.cpp` : le raccord C du cœur et des types de traitement ; `wasm/build.fsx` : la construction.
- `content.js` : lance le moteur dans le script de contenu, ou dans la page si l'AudioWorklet y échoue ; garde les
  réglages du panneau.
- `background.js` : garde l'état de chaque onglet, pour le badge et le panneau.
- `popup.html`, `popup.css`, `popup.js` : le panneau.
- `icons/gentle-stream.svg` : l'icône.

## Licence

GPL v2 ou ultérieure (`GPL-2.0-or-later`), comme les plugins OBS de Gentle Stream. Le texte de la GPL v2 est
dans `LICENSE` ; chaque fichier source porte l'identifiant SPDX. Le WASM produit à partir des cœurs C++ suivra
la même licence, avec les mentions du code d'exécution d'Emscripten (MIT/UIUC).
