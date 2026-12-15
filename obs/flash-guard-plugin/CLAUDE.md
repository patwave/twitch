# CLAUDE.md — obs-flash-guard-plugin

Filtre vidéo OBS « Flash Guard » : ralentit les clignotements dangereux (photosensibilité) et publie son
état en OSC. Plugin distinct de Face Props. Même gabarit de build (obs-plugintemplate),
sans ONNX Runtime, donc macOS 12.0 minimum.

## Architecture

- `src/flash-detector.cpp` : détecteur sans dépendance à OBS (critères WCAG 2.3.1), testable seul.
  Une piste par cellule et par signal (luminance, rouge saturé), transitions sur une fenêtre d'une seconde,
  niveau d'atténuation avec maintien puis relâche, dilatation 3 × 3.
  Critère de surface (WCAG) : une cellule ne déclenche que si les cellules chaudes couvrent au moins
  `min_area` (25 %) d'une fenêtre d'un tiers de l'image dans chaque sens (champ de 10°) ; `small_spots` le met à 0.
- `src/flash-guard-filter.cpp` : rendu de la cible dans une texture, passe `Analyze` vers une grille
  48 × (48 × H/W) lue par stagesurface avec une trame de retard, passe `Hold` sur la grille (luminance moyenne
  tenue et gain par cellule, ping-pong RGBA16F), passe `Mitigate` vers un historique RGBA16F linéaire
  (ping-pong) qui applique le gain lissé, passe `Output` (retour en sRGB, teinte de diagnostic).
  Une seule mise à jour par trame (`obs_get_video_frame_time`), même si la source est dessinée plusieurs fois.
- Code partagé avec Sound Guard dans `../common/src/` (voir `../common/CLAUDE.md`) :
  - `osc-sender.cpp` : OSC 1.0 à la main (f, i), UDP, POSIX et Winsock.
  - `osc-receiver.cpp` : décodage OSC (messages, bundles ; i, f, s, T, F) et écoute UDP dans un thread
    (`select` à 200 ms pour voir l'arrêt). Le rappel ne touche jamais au filtre directement : il passe par
    `obs_source_update`, appliqué par OBS au tick vidéo. Les sockets ne sont rouvertes que si le port ou l'hôte
    change. `fg_destroy` arrête l'écoute avant tout le reste.
  - `web-server.cpp` : HTTP + WebSocket sans dépendance (SHA-1 et base64 inclus), un thread `select` ;
    vérifie `Host` et `Origin`. Indépendant d'OBS, testable seul. `json-lite.hpp` : JSON minimal.
- Page de contrôle : serveur unique pour le module (démarré dans `obs_module_load`, arrêté dans
  `obs_module_unload`, pour que le dock reste joignable même sans filtre) ; registre des filtres sous
  `g_registry_mtx`, tenu pendant toute lecture d'un filtre depuis le thread du serveur. `apply_command` est le
  chemin unique des commandes OSC et de la page. La page est la page commune (`../common/web/index.html`), intégrée au binaire ; elle ne doit jamais clignoter.
- `data/flash-guard.effect` : les quatre techniques (Analyze, Hold, Mitigate, Output).

## Garantie de la limitation

Atténuation par luminosité moyenne (depuis 0.3.0) : là où le masque est actif, la moyenne de chaque cellule
ne peut monter que de `0,1 × flashes_max × dt` par trame et descend librement ; un flash demande une montée,
donc au plus `flashes_max` cycles par seconde. La correction est un gain ≤ 1 lissé entre cellules : pas de
traînées sur les personnages (l'ancienne méthode limitait chaque pixel et laissait des fantômes, retour d'un
utilisateur sur un film en noir et blanc). Le rouge saturé garde le pas par pixel `20/320 × 2 × flashes_max × dt`.
Vérifié hors OBS avec `tools/mitigate.cpp` (méthode `rise-smooth`) : mires à 5 et 12 Hz, image entière et
carré de 8 %, sortie à 2 flashes/s en régime établi (2,5 au pire sur une fenêtre d'une seconde), 0 % de danger.
Le lissage entre cellules peut laisser passer un peu plus au bord d'une zone, sur une surface trop petite
pour compter (WCAG) ; la variante sans lissage (`rise`) tient exactement mais montre des blocs.

## Analyse hors ligne

`tools/` : `flash-guard-analyze` passe une vidéo décodée par ffmpeg (RGB brut, 8 pixels par cellule) dans le
vrai détecteur. Construire avec `cmake -S tools -B build_tools && cmake --build build_tools`, puis
`ffmpeg -i film -vf scale=384:<8 × lignes> -f rawvideo -pix_fmt rgb24 - | build_tools/flash-guard-analyze 48 <lignes> <fps>`.
Mesuré le 2026-12-15 : Méliès *Artistic Creation* (1901) actif 95 % du temps sans critère de surface, 21 % avec ;
Edison *Blacksmith Scene* (1893), qui clignote vraiment, 74 % → 69 %. Mires synthétiques à 5 Hz : image entière et
carré de 8 % toujours atténués ; carré de 0,7 % ignoré par défaut, atténué avec `small_spots`.

## Limites connues

- 8 × 8 échantillons bilinéaires par cellule : un motif plus fin qu'une cellule peut échapper à la mesure.
- Pas de détection des motifs rayés (WCAG traite aussi les motifs réguliers à fort contraste).
- Les premières transitions passent avant que le masque s'enclenche (seuil 4 transitions/s par défaut).
  Le mode « Toujours » n'a pas ce délai.

## Tester sur ce Mac

```sh
printf 0 > cmake/.CMakeBuildNumber   # build local hors CI
cmake --preset macos && cmake --build --preset macos
rm -rf ~/Library/Application\ Support/obs-studio/plugins/obs-flash-guard.plugin
cp -R build_macos/RelWithDebInfo/obs-flash-guard.plugin ~/Library/Application\ Support/obs-studio/plugins/
```
Journal : `~/Library/Application Support/obs-studio/logs/` (chercher `[obs-flash-guard]`).
Mire de test : `test/flash-test.html` (elle clignote vraiment).

## CI

Workflows `obs-plugin-flash-guard-push.yaml` et `-pr.yaml` à la racine du dépôt ; scripts dans `.github/scripts/`
(copie de ceux de Face Props), actions partagées avec Face Props. Release : tag `flash-guard-plugin/X.Y.Z`.
