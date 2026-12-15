# Gentle Stream — plan de la suite

## Téléchargements

- **Windows**, installeur unique (Flash Guard + Sound Guard + runtime Visual C++) :
  [gentle-stream-0.1.0-windows-x64-setup.exe](https://github.com/patwave/twitch/releases/download/gentle-stream/0.1.0/gentle-stream-0.1.0-windows-x64-setup.exe),
  page de la release [Gentle Stream 0.1.0](https://github.com/patwave/twitch/releases/tag/gentle-stream/0.1.0).
- **macOS**, un `.pkg` par plugin : [Flash Guard 0.2.0](https://github.com/patwave/twitch/releases/tag/flash-guard-plugin/0.2.0),
  [Sound Guard 0.1.0](https://github.com/patwave/twitch/releases/tag/sound-guard-plugin/0.1.0).
- Guides du streamer : [anglais](GUIDE.md), [français](GUIDE.fr.md).

Les liens ne marchent qu'une fois les releases publiées (elles sont créées en brouillon).

Décisions de Patrice, 2026-12-15 :

- **Deux plugins OBS séparés** : Flash Guard (vidéo, photosensibilité) et Sound Guard (audio, hyperacousie).
  Chacun reste un module OBS à part, qu'on peut distribuer seul.
- **Un seul installeur, « Gentle Stream »** (`.pkg` macOS, installeur `.exe` Windows), qui installe les deux : une seule
  alerte de sécurité à passer, un seul guide.
- **Une page de contrôle commune**, un seul dock Gentle Stream : une section Vidéo, une section Audio, un
  onglet Analyze. Chaque plugin a son serveur ; la page parle aux deux et n'affiche que les sections des
  plugins installés.
- **L'analyse hors ligne tourne dans le plugin audio**, via l'onglet Analyze : rien d'autre à installer, pas
  d'exécutable non signé de plus. La ligne de commande `sound-guard-analyze` reste pour le développement et
  les tests.
- **Un profil Stream Deck (Bitfocus Companion) commun**, aux boutons et aux couleurs cohérents.
- Présentation propre, facile, agréable, soignée graphiquement. La page ne doit jamais clignoter : elle sert
  aussi des personnes photosensibles et hyperacousiques (aucun son non plus).

## Étapes

1. **Code commun** dans `obs/common/` au lieu de copies : OSC (envoi, réception), serveur HTTP + WebSocket,
   JSON minimal, page web. Les deux plugins le compilent depuis leur propre CMake.
2. **Filtre OBS Sound Guard** (phase 1 de l'étude), sur le gabarit de Flash Guard :
   - `filter_audio` sur la source musique ;
   - propriétés tirées de la table des réglages (`settings-io.cpp`) : préréglage, quelques curseurs bornés,
     mode avancé replié ;
   - OSC sous `/obs/sound/…` ;
   - publication de ce qu'il atténue.
3. **Page commune** : servie à l'identique par chaque plugin (Flash Guard sur 9002, Sound Guard sur 9003, ou
   le port libre suivant). Elle se connecte aux deux, et le serveur doit accepter l'origine de l'autre plugin
   (127.0.0.1, autre port). Onglet Analyze :
   - envoyer un WAV au plugin, qui le traite dans un fil à part ;
   - chronologie des atténuations ;
   - écoute avant / après ;
   - curseurs ;
   - export, import et application des réglages au filtre.
4. **Profil Companion commun**, généré par le script F# (extension de `flash-guard-plugin/companion/build-profile.fsx`).
5. **Installeur unique et CI** : un paquet avec les deux modules, tag `gentle-stream/X.Y.Z`. Migration depuis
   Flash Guard 0.1.0 (publiée) : garder le nom du module `obs-flash-guard` et l'identifiant du filtre, pour
   que l'installation remplace l'ancien plugin et que les scènes existantes se rechargent.
6. **Guide en anglais unique**, contenant :
   - l'installation : la raison des alertes de sécurité (aucun revenu, donc pas de licence de signature) et
     la marche à suivre ;
   - la vidéo, l'audio, la page de contrôle, l'analyse, OSC et Companion ;
   - les sources.

## État

- Flash Guard 0.1.0 publiée ; 0.2.0 commitée en local (ce14fc5, b1dab95), pas poussée.
- Sound Guard : phase 0 (f8c3db7) et fichier de réglages (ef15a64), en local.
- Étape 1 faite : `obs/common/` (OSC, serveur web, JSON), Flash Guard le compile.
- Étape 2 presque faite : filtre Sound Guard essayé par Patrice dans OBS (le son passe) ; ajoutés depuis :
  préréglage balanced, custom conservé, un raccourci par préréglage, correction du changement de préréglage.
  Dernière version installée, pas encore réessayée.
  CI créée (`obs-plugin-sound-guard-*.yaml`). OSC : Flash Guard écoute sur 9001, Sound Guard sur 9004.
- Étapes 1 et 2 commitées (36fd2cc, 06255e9).
- Étape 3a écrite, installée, pas encore essayée dans OBS : page commune `obs/common/web/index.html`, intégrée
  au binaire des deux plugins (`common/cmake/gentle-web.cmake`). Serveur de Sound Guard sur 9020 (Flash Guard
  9002) ; la page cherche les deux plages et n'affiche que les plugins qui répondent ; le serveur accepte
  l'Origin d'un plugin voisin (ports 9002 à 9029). État Sound Guard : préréglage, quatre curseurs principaux
  (bornes envoyées par le plugin), trois interrupteurs, réduction par bande, sonie. Ruban des 30 dernières
  secondes ; transitions lentes, aucun clignotant, « réduire les animations » respecté.
- Sound Guard, après écoute de Patrice dans OBS (Ground Zero, Alèmyé) : remise à zéro seulement après une
  coupure de plus d'une seconde (les écarts d'horodatage de VLC faisaient baisser le son puis revenir),
  référence gardée et plafond inactif pendant le rodage, bandes aiguës à 10 et 14 kHz. Préréglages
  d'origine gardés. Patrice : « on va distribuer comme ça et on verra avec les retours ».
- Étape 6 : guides `obs/GUIDE.md` et `obs/GUIDE.fr.md`. Étape 5, Windows : installeur Inno Setup
  (`obs/installer/gentle-stream.iss`, workflow `gentle-stream-release.yaml`, tag `gentle-stream/X.Y.Z`),
  pas encore essayé sur la CI. macOS : un .pkg par plugin pour l'instant.
- Reste : 3b (onglet Analyze), 4 (Companion commun), 5 côté macOS (.pkg commun).
