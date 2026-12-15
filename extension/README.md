# Extension Gentle Stream (Firefox)

Phase 2 de Gentle Stream : la protection côté spectateur, réglable par chacun. Firefox seulement (pas de
Chrome ni de Safari). Ce dossier contient pour l'instant une **sonde** : elle vérifie qu'un AudioWorklet
reçoit le son des lecteurs Twitch et YouTube, avant d'y brancher le cœur de Sound Guard compilé en WASM.

Une extension de navigateur s'écrit forcément en JavaScript : c'est l'exception à la règle « F# pour les
outils ». Le traitement, lui, viendra des cœurs C++ des plugins (`obs/sound-guard-plugin`), compilés en WASM.

## Essayer la sonde

1. Firefox → `about:debugging#/runtime/this-firefox` → « Charger un module complémentaire temporaire… »,
   choisir `extension/manifest.json`. Le module reste chargé jusqu'à la fermeture de Firefox.
2. Ouvrir (ou **recharger**, s'il était déjà ouvert) un onglet Twitch ou YouTube qui joue, et cliquer
   une fois dans la page : Firefox ne démarre pas le son sans geste de l'utilisateur.
3. Le bouton de l'extension (menu Extensions, la pièce de puzzle ; l'épingler pour le garder visible) porte
   un badge d'état, et son infobulle donne le détail :
   - `…` gris : en attente d'un lecteur ; `skip` gris : lecteur laissé intact par le garde-fou ; `!` orange : cliquer dans la page ; `ERR` rouge : échec (cause dans
     l'infobulle) ;
   - `-12` ou `off` : branché sur le lecteur ; vert si le son passe bien par l'extension, orange sinon.
4. Un clic sur le bouton bascule le gain de test de −12 dB, nettement audible. La console web
   (Cmd+Option+K, filtre `gentle-stream`) donne les niveaux à chaque seconde.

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

- `engine.js` : branche chaque `<video>` sur l'AudioWorklet (`createMediaElementSource`).
- `gain-processor.js` : le processeur de test (gain et mesure des niveaux).
- `content.js` : lance le moteur dans le script de contenu, ou dans la page si l'AudioWorklet y échoue.
- `background.js` : le bouton de la barre d'outils et son badge d'état.
- `icons/gentle-stream.svg` : l'icône.

## Licence

GPL v2 ou ultérieure (`GPL-2.0-or-later`), comme les plugins OBS de Gentle Stream. Le texte de la GPL v2 est
dans `LICENSE` ; chaque fichier source porte l'identifiant SPDX. Le WASM produit à partir des cœurs C++ suivra
la même licence, avec les mentions du code d'exécution d'Emscripten (MIT/UIUC).
