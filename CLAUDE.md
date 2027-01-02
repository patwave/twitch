# CLAUDE.md

Monorepo des outils Twitch. Chaque sous-projet a son propre CLAUDE.md : le lire avant d'y travailler.

- `osc/` — pont Twitch → OSC vers Pure Data, en F# (.NET 10). Voir `osc/CLAUDE.md`.
- `obs/face-props/` — source Navigateur OBS (JS, MediaPipe). Importé avec son historique (git subtree) depuis patwave/obs-face-props.
- `obs/face-props-plugin/` — filtre OBS C++. Importé avec son historique depuis patwave/obs-face-props-plugin. Voir `obs/face-props-plugin/CLAUDE.md`.
- `obs/flash-guard-plugin/` — filtre OBS C++ qui ralentit les clignotements (photosensibilité) et publie son état en OSC. Voir `obs/flash-guard-plugin/CLAUDE.md`.
- `obs/sound-guard-plugin/` — filtre audio OBS pour les personnes hyperacousiques (phase 0 : cœur C++ et outil d'analyse hors ligne). Voir `obs/sound-guard-plugin/CLAUDE.md`.
- `extension/` — extension Firefox de Gentle Stream (phase 2, côté spectateur) : Sound Guard (cœur C++ compilé en WASM) dans un AudioWorklet, sur les lecteurs Twitch et YouTube. Voir `extension/README.md`.
- `emotes/` — emotes du chat ; sources lourdes en Git LFS (`.gitattributes` à la racine), exports PNG via `emotes/export.sh`.
- `bank/` — outils F# de la banque musicale (acquisition Mutopia, LilyPond en bac à sable, écoute, analyse MIDI). Voir `bank/README.md`.
- `synths/` — synthés compilés à part, en Rust : des instruments de Wright Instruments, chacun dans son plugin, et notre boîte à rythmes analogique (`synths/wright/src/circuit`) ; `synths/build-wright.sh`. Voir `bank/README.md`.
- `pd/` — moteur audio Pure Data (`stream.pd`), commandé en OSC par le F#. Voir `pd/README.md`.
- `relay/` — relais SRT → Twitch (Docker, GStreamer `fallbacksrc`) qui bascule sur une boucle quand la connexion du téléphone tombe ; étape 1 du stream depuis un serveur. Voir `relay/README.md`.
- `server/` — musique sur le serveur Oracle : un conteneur Pd sans interface + le cerveau F# (`osc/`), dont le son (JACK → ffmpeg → RTP) sert de secours au relais. Voir `server/README.md`.

## Conventions

- Préférer F# à JavaScript pour tout nouveau code côté serveur ou outil.
- Commentaires, docs et messages de commit en français ; code, noms et tout ce que les outils affichent en anglais.
- Les secrets restent dans `osc/.env` (ignoré par git). Le dépôt est public.

## Rangement

- Un dépôt = un rôle. La banque musicale est un dépôt à part, privé (`patwave/stream-midi`) : **données seulement** (MIDI, descriptifs `.toml`, sources, références). Jamais de `.fsx` ni de `.pd` dedans, et aucune musique ni soundfont ici (dépôt public).
- Ne pas mélanger les langages dans un dossier : le F# d'un côté (`osc/`, `bank/`), les patchs Pd de l'autre (`pd/`).
- Tout dépôt se clone sous `~/repo`.
- **Aucun chemin en dur**, ni absolu ni propre au poste : un outil reçoit ses chemins en argument (la banque se retrouve en remontant jusqu'à `bank.json`) ; un patch reçoit ses fichiers par message et trouve ses ressources par un `declare -path` relatif au patch (les dépôts voisins sous `~/repo`). Un outil peut trouver ses fichiers voisins par `__SOURCE_DIRECTORY__`.

## CI des plugins OBS

Workflows à la racine (`.github/workflows/obs-plugin-*.yaml`) : `obs-plugin-build-project.yaml` et
`obs-plugin-release.yaml` sont réutilisables et prennent `plugin` (dossier sous `obs/`) ; chaque plugin a son
`obs-plugin-<nom>-push.yaml` et son `-pr.yaml`, avec son filtre de chemins. Les actions composites sont partagées
dans `obs/face-props-plugin/.github/actions/` (un `uses:` local n'accepte pas d'expression) ; chaque plugin garde
ses propres `.github/scripts/`, que l'action lance depuis `workingDirectory`. Release : tag `<plugin>/X.Y.Z`
(ex. `flash-guard-plugin/0.1.0`), qui crée une release brouillon avec les binaires.
Installeur Windows unique Gentle Stream (Flash Guard + Sound Guard) : `gentle-stream-release.yaml` sur un tag
`gentle-stream/X.Y.Z`, qui reconstruit les deux plugins pour Windows et compile `obs/installer/gentle-stream.iss` (Inno Setup) ;
la release reprend aussi les `.pkg` macOS publiés sur les releases des deux plugins (à publier d'abord).
Ce script commence par un BOM UTF-8 : Inno Setup ne lit pas l'UTF-8 sans BOM.
