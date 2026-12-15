# CLAUDE.md — code commun de Gentle Stream

Code partagé par les plugins de la suite Gentle Stream (`../flash-guard-plugin`, `../sound-guard-plugin`),
compilé par chacun depuis son propre CMake (`GENTLE_COMMON`). Plan de la suite : `../GENTLE-STREAM.md`.
Aucune dépendance à OBS : tout se teste seul.

- `src/osc-sender.{hpp,cpp}` : OSC 1.0 à la main (f, i, s), UDP, POSIX et Winsock.
- `src/osc-receiver.{hpp,cpp}` : décodage OSC (messages, bundles ; i, f, s, T, F), écoute UDP dans un thread.
- `src/web-server.{hpp,cpp}` : HTTP + WebSocket sans dépendance, n'écoute que sur 127.0.0.1, vérifie `Host`
  et `Origin`.
- `src/json-lite.hpp` : JSON minimal (objet plat).
- `web/index.html` : la page de contrôle commune (dock Gentle Stream ; phrase d'état résumée sur 5 s et tenue 3 s, ligne « Earlier » des actions des 3 dernières minutes), intégrée au binaire de chaque plugin
  par `cmake/gentle-web.cmake` (`gentle_embed_web(cible)`) ; `src/gentle-web.hpp` : accès à la page et plages
  de ports (Flash Guard 9002, Sound Guard 9020, dix essais chacun). La page ne clignote jamais et n'émet aucun son.

Un changement ici touche les deux plugins : les recompiler tous les deux. Les workflows de chaque plugin
surveillent `obs/common/**`.
