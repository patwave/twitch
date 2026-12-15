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
   garde-fou ; `!` orange, cliquer dans la page ; `ERR` rouge, échec ; `bal`, `prot`, `gent` ou `off`, le
   mode en cours, en vert si le son passe bien par l'extension, en orange sinon.
4. Un clic sur le bouton ouvre le panneau : choix du mode (équilibré, protection, doux, sans traitement) et
   état de l'onglet, mis à jour chaque seconde (niveaux, référence, ce que Sound Guard a retiré), avec un
   bouton pour le copier.

Sound Guard retarde le son de 20 ms pour anticiper les attaques : l'image a donc 20 ms d'avance.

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
- `wasm/sound-guard-wasm.cpp` : le raccord C du cœur ; `wasm/build.fsx` : la construction.
- `content.js` : lance le moteur dans le script de contenu, ou dans la page si l'AudioWorklet y échoue.
- `background.js` : garde l'état de chaque onglet, pour le badge et le panneau.
- `popup.html`, `popup.css`, `popup.js` : le panneau.
- `icons/gentle-stream.svg` : l'icône.

## Licence

GPL v2 ou ultérieure (`GPL-2.0-or-later`), comme les plugins OBS de Gentle Stream. Le texte de la GPL v2 est
dans `LICENSE` ; chaque fichier source porte l'identifiant SPDX. Le WASM produit à partir des cœurs C++ suivra
la même licence, avec les mentions du code d'exécution d'Emscripten (MIT/UIUC).
