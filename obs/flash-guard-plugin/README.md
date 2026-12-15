# Flash Guard — filtre OBS contre les clignotements

Filtre vidéo OBS qui ralentit les clignotements rapides, dangereux pour les personnes photosensibles
(épilepsie photosensible). À poser sur la scène finale, ou sur une scène imbriquée qui contient tout,
pour protéger toute la sortie quelle que soit la source.

**Il réduit le risque ; il ne remplace pas un test de photosensibilité** (WCAG 2.3.1, ITU-R BT.1702,
analyseur Harding).

Installation et usage pour les streamers : **[GUIDE.md](../GUIDE.md)** (en anglais, commun à Gentle Stream), avec le passage des
protections de macOS (Gatekeeper) et de Windows, puisque le plugin n'est pas signé.

## Page de contrôle

Le plugin sert lui-même une page de contrôle sur `http://127.0.0.1:9002/` (ou le port libre suivant, affiché
dans les réglages du filtre). Le streamer l'ajoute comme dock dans OBS (Docks → Docks de navigateur
personnalisés). Elle liste tous les filtres Flash Guard : mode, réglages, jauges en direct.

- Serveur HTTP + WebSocket écrit à la main (`src/web-server.cpp`), un thread, démarré avec le plugin.
- **Sécurité :** écoute sur 127.0.0.1 seulement ; refuse un en-tête `Host` étranger (rebinding DNS) et un
  WebSocket dont l'`Origin` n'est pas la page elle-même. Sans ça, n'importe quel site ouvert dans le
  navigateur du streamer pourrait couper la protection.
- Protocole (WebSocket `/ws`) : le plugin diffuse toutes les 100 ms
  `{"type":"state","filters":[{id, name, source, mode, max_rate, trigger, hold, small_spots, debug, rate, danger, area, active}]}` ;
  la page envoie `{"type":"set","id":"<uuid du filtre>","key":"mode","value":1}`. Mêmes clés et mêmes bornes
  que l'OSC.

## Ce qu'il fait

1. L'image est découpée en une grille de 48 colonnes. Pour chaque cellule, le filtre mesure la luminance
   relative moyenne et le rouge saturé, en lumière linéaire.
2. Il compte les **transitions**, au sens de WCAG : une variation de luminance d'au moins 0,1 dans un sens
   puis dans l'autre, avec l'état sombre sous 0,8, ou une variation de rouge saturé d'au moins 20/320.
   Un flash, c'est deux transitions. Le seuil de danger est à plus de 3 flashes par seconde.
   Comme dans WCAG, seules comptent les zones assez grandes : les cellules qui clignotent doivent couvrir
   ensemble au moins 25 % d'un champ visuel de 10° (un tiers de l'image dans chaque sens, comme
   341 × 256 sur un écran 1024 × 768), soit environ 3 % de l'image. Sans ce critère, le grain et le
   scintillement des vieux films en noir et blanc déclenchaient le filtre presque en continu.
   Comme dans WCAG, seules comptent les zones assez grandes : les cellules qui clignotent doivent couvrir
   ensemble au moins 25 % d'un champ visuel de 10° (un tiers de l'image dans chaque sens, comme
   341 × 256 sur un écran 1024 × 768), soit environ 3 % de l'image. Sans ce critère, le grain et le
   scintillement des vieux films en noir et blanc déclenchaient le filtre presque en continu.
3. Là où le rythme dépasse le seuil de détection, il **limite la vitesse à laquelle la luminosité moyenne
   de chaque cellule peut monter** : une montée de 0,1 prend au moins 1 / flashes max seconde. Elle peut
   redescendre librement, mais un flash demande une montée : le rythme de sortie est donc borné, quelle que
   soit la cadence d'entrée. La correction est un gain (≤ 1), lissé entre les cellules : le détail et le
   mouvement restent nets, seule la luminosité de la zone est freinée. Le rouge saturé garde une limite par
   pixel. Le reste de l'image n'est pas touché.
4. L'atténuation reste en place un moment après le dernier flash (maintien), puis s'efface.

## Réglages

| Réglage | Défaut | Rôle |
|---|---|---|
| Mode | Automatique | Automatique : zones qui clignotent seulement · Toujours : toute l'image · Analyse seule : OSC sans filtrage |
| Flashes par seconde au plus | 2 | Rythme maximal en sortie dans les zones filtrées |
| Seuil de détection | 2 flashes/s | Rythme qui déclenche le filtrage (sous le seuil de danger, par prudence) |
| Maintien | 1,5 s | Durée de filtrage après le dernier flash |
| Atténuer aussi les petites zones | non | Ignore le critère de surface : toute cellule qui clignote est ralentie (plus strict que WCAG) |
| Teinter les zones filtrées | non | Diagnostic : teinte bleue, **visible dans le stream** |
| OSC | non | Publie l'état (voir plus bas) |

## OSC

Le préfixe d'adresse (par défaut `/obs/flash`) est commun à l'entrée et à la sortie. Avec plusieurs filtres,
donner un préfixe différent à chacun.

### Sortie (état du filtre)

Envoyée en UDP (par défaut à `127.0.0.1:9000`), toutes les 100 ms, et aussitôt quand l'atténuation
s'enclenche ou s'arrête :

| Adresse | Type | Valeur |
|---|---|---|
| `/obs/flash/rate` | f | flashes par seconde, cellule la plus touchée |
| `/obs/flash/danger` | f | part de l'image (0–1) au-delà de 3 flashes par seconde |
| `/obs/flash/area` | f | part de l'image (0–1) en cours d'atténuation |
| `/obs/flash/active` | i | 1 si l'atténuation est en place quelque part |

Après chaque changement de réglage, d'où qu'il vienne (OBS ou OSC), et en réponse à `query`, le filtre
renvoie aussi ses réglages sur les mêmes adresses que l'entrée (`mode`, `max_rate`, `trigger`, `hold`,
`small_spots`, `debug`). Un client affiche ainsi toujours l'état réel.

### Entrée (commandes)

Écoutée en UDP sur le port 9001 par défaut, **sur 127.0.0.1 seulement** sauf si « Accepter les commandes
d'autres ordinateurs » est coché. Les changements sont enregistrés comme s'ils étaient faits dans OBS.

| Adresse | Argument | Effet |
|---|---|---|
| `/obs/flash/mode` | i (0, 1, 2) ou s (`auto`, `always`, `off`) | mode |
| `/obs/flash/max_rate` | f, 0,5 à 3 | flashes par seconde au plus |
| `/obs/flash/trigger` | f, 1 à 3 | seuil de détection |
| `/obs/flash/hold` | f, 0,5 à 5 | maintien en secondes |
| `/obs/flash/debug` | i ou f (0 ou non nul) | teinte de diagnostic |
| `/obs/flash/small_spots` | i ou f (0 ou non nul) | atténuer aussi les petites zones |
| `/obs/flash/query` | aucun | renvoie réglages et état |

Les valeurs hors bornes sont ramenées dans les bornes ; les adresses inconnues sont ignorées. Les bundles
sont acceptés et appliqués tout de suite, sans tenir compte de leur étiquette de temps.

**Stream Deck :** via Bitfocus Companion et son module Generic OSC. Procédure et tableau des touches dans
[GUIDE.md](../GUIDE.md), section 5 (actions « Send integer », retours « Listen for OSC messages (Integer) »). Page prête à importer :
`companion/flash-guard.companionconfig`, produite par `companion/build-profile.fsx` à partir d'un Companion
lancé sur le poste (Companion 5.1.4, Generic OSC 3.0.0 ; le script vide la page qu'il remplit).

Ces messages permettent à Pd ou au pont F# de calmer les visuels à la source, ou d'afficher un avertissement.

## Tester

`test/flash-test.html` est une mire qui clignote, à ajouter comme source Navigateur (1920×1080, fichier
local). Paramètres : `?hz=5&kind=luma|red&area=full|half|small`.
**Elle clignote vraiment** : regarder l'aperçu filtré, pas la mire, et ne jamais la diffuser.
