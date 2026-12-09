# Face Props pour OBS

Un **filtre OBS** qui pose des lunettes, un chapeau, un nez de clown, une tétine ou tes propres images sur les visages,
et les fait suivre la tête. Il marche sur n'importe quelle source : navigateur, webcam, capture de fenêtre, vidéo…

## Installer

Télécharge la dernière version dans [Releases](https://github.com/patwave/obs-face-props-plugin/releases).

**Mac** (macOS 13.3 ou plus récent) : ouvre le fichier `.pkg` et suis l'installation, puis relance OBS.
La première fois, macOS bloque le paquet parce qu'il n'est pas signé par un développeur Apple. Va dans
*Réglages Système → Confidentialité et sécurité* et clique sur **Ouvrir quand même**.

**Windows** : décompresse le `.zip` dans `C:\ProgramData\obs-studio\plugins\`. Tu dois obtenir
`C:\ProgramData\obs-studio\plugins\obs-face-props\bin\64bit\obs-face-props.dll`. Relance ensuite OBS.

## Utiliser

1. Clic droit sur la source qui montre le visage → **Filtres**.
2. Sous *Filtres d'effets*, clique sur **+** → **Face Props (lunettes, chapeau, nez…)**.

Les lunettes et le chapeau apparaissent ; le nez de clown et la tétine sont à cocher dans les réglages du filtre :

| Réglage | Effet |
|---------|-------|
| **Lunettes** / **Chapeau** / **Nez de clown** / **Tétine** (case à cocher) | affiche ou masque l'accessoire |
| Image | ta propre image (PNG transparent conseillé) ; vide = image par défaut |
| Image par défaut | revient à l'image fournie avec le plugin |
| Taille | agrandit ou réduit l'accessoire |
| Décalage vertical | monte ou descend l'accessoire |
| Lissage | plus haut = mouvements plus doux, mais plus de retard |
| Seuil de détection | plus bas = détecte des visages plus difficiles, mais plus de fausses détections |
| Afficher les visages détectés | cadre vert et points (yeux, nez, bouche) pour vérifier la détection |

## Fonctionnement

La détection du visage utilise le modèle [YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet)
(OpenCV Zoo, licence MIT) avec [ONNX Runtime](https://onnxruntime.ai) (Microsoft, licence MIT), entièrement sur
l'ordinateur, sans connexion. Elle tourne dans un thread séparé sur une copie réduite de l'image (640 px),
pour ne pas ralentir OBS.

## Compiler

Basé sur [obs-plugintemplate](https://github.com/obsproject/obs-plugintemplate).

```sh
printf 0 > cmake/.CMakeBuildNumber   # une seule fois, en dehors de la CI
cmake --preset macos
cmake --build --preset macos
```

ONNX Runtime est téléchargé automatiquement depuis le paquet NuGet officiel `Microsoft.ML.OnnxRuntime`.
GitHub Actions compile les versions Mac et Windows à chaque push. Un tag `X.Y.Z` crée une release.

Licence : GPL-2.0 (voir `LICENSE`).
