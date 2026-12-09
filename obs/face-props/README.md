# Face Props

Des lunettes, un chapeau ou d'autres accessoires qui suivent le visage, sous forme d'une **source Navigateur OBS**.
La détection du visage (MediaPipe Face Landmarker) tourne dans la page, sans plugin OBS.
La page charge MediaPipe et son modèle depuis Internet au démarrage.

La page est en ligne : **https://patwave.github.io/obs-face-props/**

## Utilisation avec une vidéo qui joue dans Chrome (recommandé)

Rien à installer, aucune option de lancement : la vidéo est lue dans ton Chrome habituel, avec tes cookies et tes comptes,
et Face Props pose les accessoires dessus.

1. Dans Chrome, ouvre la vidéo dans un onglet (YouTube, Twitch, un site…) et lance la lecture.
2. Ouvre une **nouvelle fenêtre** Chrome (⌘N / Ctrl+N) et va sur https://patwave.github.io/obs-face-props/
3. Clique sur **« Choisir l'onglet de la vidéo… »**, sélectionne l'onglet de la vidéo → **Partager**.
   Tu vois la vidéo avec les accessoires.
4. Appuie sur **H** pour masquer le panneau.
5. Dans OBS : *Sources → + → Capture de fenêtre* → la fenêtre Face Props. Recadre la barre d'adresse avec
   Alt + glisser le bord de la source.
   Pour supprimer la barre d'adresse : menu Chrome ⋮ → *Caster, enregistrer et partager* → *Installer la page en tant qu'application*.
   Face Props s'ouvre alors dans sa propre fenêtre, sans barre d'adresse.

À savoir :
- **La fenêtre Face Props doit rester visible** à l'écran, ni réduite ni entièrement recouverte, sinon OBS capture une image figée.
  L'onglet de la vidéo peut être derrière.
- Chrome affiche un bandeau « partage de cet onglet » sur l'onglet de la vidéo. Il ne figure pas dans l'image de Face Props.
- **Le son** reste celui de l'onglet vidéo : dans OBS, ajoute *Capture audio d'application* → Chrome
  (ou utilise l'audio du bureau).
- Si la vidéo change de taille ou passe en plein écran, Face Props suit automatiquement.
- Pour arrêter : bouton *Arrêter le partage* de Chrome. Le bouton « Choisir l'onglet » réapparaît.

### Capturer la fenêtre Face Props dans OBS

**Mac**
- Utilise *+ → **Capture d'écran macOS*** → *Méthode : Capture de fenêtre* → *Application : Google Chrome*
  (ou « Face Props » si installée en application), puis la fenêtre « Face Props ». L'ancienne « Capture de fenêtre » liste mal les fenêtres.
- Fenêtre absente de la liste : elle est en plein écran (bouton vert, autre bureau), réduite, ou sur un autre bureau (Spaces).
  Ferme et rouvre les propriétés de la source pour rafraîchir la liste.
- OBS doit être autorisé dans *Réglages Système → Confidentialité et sécurité → Enregistrement de l'écran et audio du système*
  (relancer OBS après l'avoir coché).
- En dernier recours : *Méthode : Capture d'écran*, puis recadrer sur la fenêtre.

**Windows**
- *+ → **Capture de fenêtre*** → fenêtre `[chrome.exe]: Face Props - Google Chrome`.
- **Méthode de capture : « Windows 10 (1903 et ultérieur) »**. Avec « BitBlt », Chrome apparaît souvent tout noir.
- Fenêtre absente de la liste : elle est réduite. Restaure-la, puis rouvre les propriétés de la source.
- Toujours noir : sur un portable à deux cartes graphiques, mets OBS et Chrome sur la même carte
  (*Paramètres → Système → Écran → Graphiques*, les deux en « Hautes performances »), ou désactive
  *Utiliser l'accélération graphique* dans les paramètres de Chrome et relance Chrome.

## Utilisation tout dans OBS (vidéo d'une source Navigateur)

Si la vidéo vient d'une source Navigateur d'OBS (connexion au site via *Interagir*) :

1. Lance OBS avec le **lanceur** (voir plus bas, « Lancer OBS avec la caméra autorisée »).
2. Scène **Entrée** : *+ → Navigateur* « Site », avec l'URL de la vidéo, en 1920 × 1080. Décoche « Arrêter la source quand elle n'est pas visible ».
   Lance la vidéo via clic droit → *Interagir*.
3. *Commandes* → ⚙ à côté de « Démarrer la caméra virtuelle » → *Scène* → **Entrée** → **Démarrer la caméra virtuelle**.
4. Scène **Direct** :
   - *+ → Navigateur* → **Ajouter une source existante** → « Site ». La vidéo s'affiche ainsi en pleine qualité.
   - *+ → Navigateur* « Lunettes », **au-dessus** de « Site », avec l'URL
     `https://patwave.github.io/obs-face-props/?mode=overlay`, en 1920 × 1080.
   - Les deux sources doivent avoir la même taille et la même position : clic droit → *Transformer → Adapter à l'écran* sur chacune.

La caméra virtuelle ne sert qu'à la détection du visage. L'image diffusée vient directement de « Site », sans perte de qualité ni saccade.
Dans OBS, Face Props lit automatiquement la caméra virtuelle, sans effet miroir.

## Utilisation avec une webcam (source Navigateur OBS)

Ce mode ne sert que si l'entrée est une caméra : une webcam ou la caméra virtuelle d'OBS.

### 1. Lancer OBS avec la caméra autorisée

Une source Navigateur d'OBS n'a accès à la caméra que si OBS a été lancé avec l'option `--enable-media-stream`.
Sans elle, la page affiche en orange « caméra refusée ». Les lanceurs ci-dessous ajoutent l'option pour toi.
**Quitte d'abord complètement OBS** : une option n'est prise en compte qu'au démarrage.

**Mac** : télécharge [lancer-obs-mac.zip](https://patwave.github.io/obs-face-props/launchers/lancer-obs-mac.zip),
ouvre-le, et range *Lancer OBS Face Props* dans Applications ou dans le Dock. Lance ensuite OBS **avec lui**, pas avec l'icône d'OBS.
- La première fois, macOS bloque l'app parce qu'elle vient d'Internet. Va dans *Réglages Système → Confidentialité et sécurité*,
  descends jusqu'au message sur « Lancer OBS Face Props » et clique sur **Ouvrir quand même**. Sur les macOS antérieurs à 15 :
  clic droit sur l'app → *Ouvrir* → *Ouvrir*.
- Équivalent à la main, dans le Terminal : `open -a OBS --args --enable-media-stream`

**Windows** : deux possibilités.
- *La plus simple, réglée une fois pour toutes* : clic droit sur le raccourci d'OBS (Bureau ou menu Démarrer → *Ouvrir l'emplacement du fichier*)
  → *Propriétés* → champ **Cible**. Ajoute ` --enable-media-stream` **après** les guillemets, par exemple :
  `"C:\Program Files\obs-studio\bin\64bit\obs64.exe" --enable-media-stream` → *OK*.
  Ensuite, lance OBS avec ce raccourci, comme d'habitude.
- *Ou* télécharge [lancer-obs-windows.bat](https://patwave.github.io/obs-face-props/launchers/lancer-obs-windows.bat)
  et double-clique dessus. Si Windows affiche « Windows a protégé votre ordinateur », clique sur *Informations complémentaires* → *Exécuter quand même*.
  Le fichier cherche OBS dans `Program Files`.

### 2. Préparer l'image d'entrée (caméra virtuelle)

1. Crée une scène, par exemple « Entrée visage », avec la webcam ou la vidéo sur laquelle poser les accessoires.
2. Panneau *Commandes* → **⚙** à côté de *Démarrer la caméra virtuelle* → type **Scène** → « Entrée visage ».
3. **Démarrer la caméra virtuelle**. Sur Mac, la première fois, il faut autoriser l'extension caméra d'OBS dans
   *Réglages Système → Général → Ouverture et extensions → Extensions de caméra*.

Tu peux aussi brancher la page directement sur une webcam, sans caméra virtuelle : choisis-la dans le panneau.

### 3. Ajouter la page dans OBS

1. Ouvre https://patwave.github.io/obs-face-props/ dans Chrome, choisis la source (« OBS Virtual Camera »),
   le rendu et les accessoires, puis copie l'**URL affichée en bas du panneau**.
2. Dans la scène principale : *Sources → + → Navigateur*, colle l'URL, règle largeur et hauteur sur la résolution
   de la vidéo (par ex. 1920 × 1080), puis clic droit → *Transformer → Adapter à l'écran*.
3. Ne mets **pas** cette source dans « Entrée visage », sinon la page se filme en boucle.

Rendu **Vidéo + accessoires** : la source suffit. Rendu **Accessoires seuls** : place la source *au-dessus* de la vidéo d'origine,
avec exactement la même taille et la même position.

Pour régler la page dans OBS : clic droit sur la source → *Interagir*, puis touche **H** pour afficher le panneau.

### Si la caméra reste refusée

Dernier recours, sans aucune option de lancement : laisse la page ouverte dans **Chrome** (rendu « Vidéo + accessoires », panneau masqué avec **H**),
et ajoute dans OBS une *Capture de fenêtre* de Chrome. Recadre la barre d'adresse avec Alt + glisser le bord de la source.
Chrome doit rester ouvert, sans être réduit.

### Dépannage

| Symptôme | Cause / solution |
|----------|------------------|
| Tout noir, message orange « caméra refusée » | OBS n'a pas été lancé avec `--enable-media-stream` (voir étape 1) |
| « périphérique « OBS » introuvable » | la caméra virtuelle n'est pas démarrée |
| L'image est là, mais pas d'accessoires | ajoute `&debug=1` à l'URL : « visages : 0 » veut dire que le visage n'est pas détecté (lumière, visage trop petit ou de profil) |
| Les changements n'apparaissent pas | propriétés de la source → *Actualiser le cache de la page actuelle*, ou change `&v=1` → `&v=2` dans l'URL |

## Développement local

```sh
./serve.sh          # → http://localhost:8000/
```

Ouvre l'adresse dans Chrome. La caméra demande `http://localhost` ou `https`, pas `file://`.
Les vidéos posées dans `videos/` apparaissent dans le panneau (`src=file&file=videos/clip.mp4`) quand la page est servie en local.
L'app Mac se recompile avec `launchers/build-mac.sh`.

## Paramètres d'URL

| Paramètre | Valeurs | Défaut |
|-----------|---------|--------|
| `src` | `tab` (onglet Chrome), `webcam`, `file` | `tab` dans Chrome, `webcam` dans OBS |
| `device` | partie du nom de la caméra | `OBS` (caméra virtuelle) dans OBS, caméra par défaut ailleurs |
| `file` | chemin relatif de la vidéo | — |
| `mode` | `composite` (vidéo + accessoires), `overlay` (accessoires seuls, fond transparent) | `composite` |
| `mirror` | `1`, `0` | `1` pour une vraie webcam, `0` pour la caméra virtuelle OBS, un onglet ou un fichier |
| `audio` | `1` = son de la vidéo | coupé |
| `props` | ids séparés par des virgules | tous |
| `faces` | nombre de visages suivis | `1` |
| `smooth` | lissage de 0 à 0.95 | `0.5` |
| `ui` | `1` = panneau visible | visible hors OBS |
| `detect` | détections max par seconde (baisser si OBS rame) | `30` |
| `bg` | `transparent` = fond transparent hors OBS | transparent dans OBS |
| `debug` | `1` = points du visage, nombre de visages, images/s | — |

## Ajouter un accessoire

Pose une image (PNG transparent ou SVG) dans `props/` et ajoute une entrée dans `props/props.json` :

```json
{ "id": "moustache", "label": "Moustache", "file": "moustache.png",
  "anchor": 164, "width": 0.6, "offset": [0, 0], "pivot": [0.5, 0.3] }
```

- `anchor` : `"eyes"` (milieu des yeux) ou le numéro d'un point du maillage MediaPipe (10 = haut du front,
  164 = sous le nez, 152 = menton).
- `width` : largeur de l'image en largeurs de visage.
- `offset` : `[droite, haut]` en largeurs de visage, dans le repère de la tête.
- `pivot` : le point de l'image (0–1) posé sur l'ancre.
