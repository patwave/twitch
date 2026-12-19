# Emotes du chat

Une emote = un dossier, avec la source et les exports aux tailles Twitch :

```
emotes/
└── <nom>/
    ├── <nom>.kra        # source (Krita, Photoshop, Procreate…) → Git LFS
    ├── <nom>.png        # export pleine taille (carré, 448 px ou plus)
    ├── <nom>-112.png
    ├── <nom>-56.png
    └── <nom>-28.png
```

Générer les trois tailles depuis l'export pleine taille :

```bash
emotes/export.sh emotes/<nom>/<nom>.png
```

À 28 px les détails disparaissent : retoucher les petites tailles à la main si besoin
(contours plus épais, moins de détails).

## Emotes générées par script

Certaines emotes sont dessinées par un script F# au lieu d'un logiciel de dessin : le script est alors
la source, et les GIF/PNG sont régénérés avec `dotnet fsi`.

- `oeil/oeil.fsx` : globe oculaire à bonnet qui danse, pompon sur ressort amorti →
  `dotnet fsi emotes/oeil/oeil.fsx [dossier-apercu]` (le dossier optionnel reçoit une planche `apercu.png`).

## Formats Twitch (à revérifier sur la page d'envoi, les règles changent)

- **Statique** : PNG carré, fond transparent, 112 / 56 / 28 px, 1 Mo maximum par fichier.
  Twitch accepte aussi une seule image carrée plus grande et la réduit lui-même.
- **Animée** : GIF carré, mêmes tailles, 1 Mo maximum, 60 images au plus.
- Le **code** de l'emote = préfixe de la chaîne + nom choisi dans le tableau de bord Twitch.

## Git LFS

Les sources lourdes (`.kra`, `.psd`, `.clip`, `.procreate`, `.afphoto`, `.afdesign`, `.xcf`,
`.aseprite`) passent par Git LFS (voir `.gitattributes` à la racine). Une fois par machine :

```bash
brew install git-lfs && git lfs install
```

Les PNG et SVG restent dans git normalement.
