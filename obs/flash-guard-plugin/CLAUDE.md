# CLAUDE.md — obs-flash-guard-plugin

Filtre vidéo OBS « Flash Guard » : ralentit les clignotements dangereux (photosensibilité) et publie son
état en OSC. Plugin distinct de Face Props, choix de Patrice. Même gabarit de build (obs-plugintemplate),
sans ONNX Runtime, donc macOS 12.0 minimum.

## Architecture

- `src/flash-detector.cpp` : détecteur sans dépendance à OBS (critères WCAG 2.3.1), testable seul.
  Une piste par cellule et par signal (luminance, rouge saturé), transitions sur une fenêtre d'une seconde,
  niveau d'atténuation avec maintien puis relâche, dilatation 3 × 3.
- `src/flash-guard-filter.cpp` : rendu de la cible dans une texture, passe `Analyze` vers une grille
  48 × (48 × H/W) lue par stagesurface avec une trame de retard, passe `Mitigate` vers un historique
  RGBA16F linéaire (ping-pong), passe `Output` (retour en sRGB, teinte de diagnostic).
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
- `data/flash-guard.effect` : les trois techniques.

## Garantie de la limitation

Le pas permis par trame vaut `0,1 × 2 × flashes_max × dt` en luminance, et `20/320 × 2 × flashes_max × dt`
en rouge. Une transition prend donc au moins 1 / (2 × flashes_max) s. Vérifié hors OBS : avec des entrées
de 1 à 25 Hz, à 30 et 60 i/s, la sortie ne dépasse jamais 2 flashes/s. Le banc d'essai n'est pas dans le
dépôt ; le refaire en compilant `flash-detector.cpp` et `../common/src/osc-sender.cpp` avec un `main` de test.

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
