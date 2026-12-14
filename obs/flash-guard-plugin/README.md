# Flash Guard — filtre OBS contre les clignotements

Filtre vidéo OBS qui ralentit les clignotements rapides, dangereux pour les personnes photosensibles
(épilepsie photosensible). À poser sur la scène finale, ou sur une scène imbriquée qui contient tout,
pour protéger toute la sortie quelle que soit la source.

**Il réduit le risque ; il ne remplace pas un test de photosensibilité** (WCAG 2.3.1, ITU-R BT.1702,
analyseur Harding).

Installation : le `.pkg` (Mac) ou le `.zip` (Windows) de la release `flash-guard-plugin/X.Y.Z`, puis relancer OBS.

## Ce qu'il fait

1. L'image est découpée en une grille de 48 colonnes. Pour chaque cellule, le filtre mesure la luminance
   relative moyenne et le rouge saturé, en lumière linéaire.
2. Il compte les **transitions**, au sens de WCAG : une variation de luminance d'au moins 0,1 dans un sens
   puis dans l'autre, avec l'état sombre sous 0,8, ou une variation de rouge saturé d'au moins 20/320.
   Un flash, c'est deux transitions. Le seuil de danger est à plus de 3 flashes par seconde.
3. Là où le rythme dépasse le seuil de détection, il **limite la vitesse de variation** de chaque pixel :
   une transition de 0,1 prend au moins 1 / (2 × flashes max) seconde. Le rythme de sortie est donc
   borné, quelle que soit la cadence d'entrée. Le reste de l'image n'est pas touché.
4. L'atténuation reste en place un moment après le dernier flash (maintien), puis s'efface.

## Réglages

| Réglage | Défaut | Rôle |
|---|---|---|
| Mode | Automatique | Automatique : zones qui clignotent seulement · Toujours : toute l'image · Analyse seule : OSC sans filtrage |
| Flashes par seconde au plus | 2 | Rythme maximal en sortie dans les zones filtrées |
| Seuil de détection | 2 flashes/s | Rythme qui déclenche le filtrage (sous le seuil de danger, par prudence) |
| Maintien | 1,5 s | Durée de filtrage après le dernier flash |
| Teinter les zones filtrées | non | Diagnostic : teinte bleue, **visible dans le stream** |
| OSC | non | Publie l'état (voir plus bas) |

## OSC

Envoyé en UDP (par défaut à `127.0.0.1:9000`, préfixe `/obs/flash`), toutes les 100 ms, et aussitôt
quand l'atténuation s'enclenche ou s'arrête :

| Adresse | Type | Valeur |
|---|---|---|
| `/obs/flash/rate` | f | flashes par seconde, cellule la plus touchée |
| `/obs/flash/danger` | f | part de l'image (0–1) au-delà de 3 flashes par seconde |
| `/obs/flash/area` | f | part de l'image (0–1) en cours d'atténuation |
| `/obs/flash/active` | i | 1 si l'atténuation est en place quelque part |

Ces messages permettent à Pd ou au pont F# de calmer les visuels à la source, ou d'afficher un avertissement.

## Tester

`test/flash-test.html` est une mire qui clignote, à ajouter comme source Navigateur (1920×1080, fichier
local). Paramètres : `?hz=5&kind=luma|red&area=full|half|small`.
**Elle clignote vraiment** : regarder l'aperçu filtré, pas la mire, et ne jamais la diffuser.
