# CLAUDE.md

Monorepo des outils Twitch de Patrice. Chaque sous-projet a son propre CLAUDE.md : le lire avant d'y travailler.

- `osc/` — pont Twitch → OSC vers Pure Data, en F# (.NET 10). Voir `osc/CLAUDE.md`.
- `obs/face-props/` — source Navigateur OBS (JS, MediaPipe). Importé avec son historique (git subtree) depuis patwave/obs-face-props.
- `obs/face-props-plugin/` — filtre OBS C++. Importé avec son historique depuis patwave/obs-face-props-plugin. Voir `obs/face-props-plugin/CLAUDE.md`.
- `emotes/` — emotes du chat ; sources lourdes en Git LFS (`.gitattributes` à la racine), exports PNG via `emotes/export.sh`.
- `bank/` — outils F# de la banque musicale (acquisition Mutopia, LilyPond en bac à sable, écoute, analyse MIDI). Voir `bank/README.md`.
- `pd/` — moteur audio Pure Data (`stream.pd`), commandé en OSC par le F#. Voir `pd/README.md`.

## Conventions

- Préférer F# à JavaScript pour tout nouveau code côté serveur ou outil.
- Commentaires, docs et messages de commit en français ; code, noms et tout ce que les outils affichent en anglais.
- Les secrets restent dans `osc/.env` (ignoré par git). Le dépôt est public.

## Rangement

- Un dépôt = un rôle. La banque musicale est un dépôt à part, privé (`patwave/stream-midi`) : **données seulement** (MIDI, descriptifs `.toml`, sources, références). Jamais de `.fsx` ni de `.pd` dedans, et aucune musique ni soundfont ici (dépôt public).
- Ne pas mélanger les langages dans un dossier : le F# d'un côté (`osc/`, `bank/`), les patchs Pd de l'autre (`pd/`).
- Tout dépôt se clone sous `~/repo`.
- **Aucun chemin en dur**, ni absolu ni propre au poste : un outil reçoit ses chemins en argument (la banque se retrouve en remontant jusqu'à `bank.json`) ; un patch reçoit ses fichiers par message et trouve ses ressources par un `declare -path` relatif au patch (les dépôts voisins sous `~/repo`). Un outil peut trouver ses fichiers voisins par `__SOURCE_DIRECTORY__`.

## CI du plugin OBS

Les workflows sont à la racine (`.github/workflows/obs-plugin-*.yaml`) mais les actions composites et scripts
restent dans `obs/face-props-plugin/.github/` : les scripts trouvent la racine du plugin depuis leur propre
emplacement, et les actions reçoivent `workingDirectory: obs/face-props-plugin`. Les pushes de branche ne
déclenchent la CI que si `obs/face-props-plugin/**` change. Release : tag `face-props-plugin/X.Y.Z`.
