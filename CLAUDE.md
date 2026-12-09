# CLAUDE.md

Monorepo des outils Twitch de Patrice. Chaque sous-projet a son propre CLAUDE.md : le lire avant d'y travailler.

- `osc/` — pont Twitch → OSC vers Pure Data, en F# (.NET 10). Voir `osc/CLAUDE.md`.
- `obs/face-props/` — source Navigateur OBS (JS, MediaPipe). Importé avec son historique (git subtree) depuis patwave/obs-face-props.
- `obs/face-props-plugin/` — filtre OBS C++. Importé avec son historique depuis patwave/obs-face-props-plugin. Voir `obs/face-props-plugin/CLAUDE.md`.
- `emotes/` — emotes du chat ; sources lourdes en Git LFS (`.gitattributes` à la racine), exports PNG via `emotes/export.sh`.

## Conventions

- Préférer F# à JavaScript pour tout nouveau code côté serveur ou outil.
- Textes, commentaires et messages de commit en français.
- Les secrets restent dans `osc/.env` (ignoré par git). Le dépôt est public.

## CI du plugin OBS

Les workflows sont à la racine (`.github/workflows/obs-plugin-*.yaml`) mais les actions composites et scripts
restent dans `obs/face-props-plugin/.github/` : les scripts trouvent la racine du plugin depuis leur propre
emplacement, et les actions reçoivent `workingDirectory: obs/face-props-plugin`. Les pushes de branche ne
déclenchent la CI que si `obs/face-props-plugin/**` change. Release : tag `face-props-plugin/X.Y.Z`.
