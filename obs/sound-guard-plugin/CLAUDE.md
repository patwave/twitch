# CLAUDE.md — Sound Guard

Filtre audio OBS pour les personnes hyperacousiques, destiné à un streamer qui joue **sa propre musique en
direct**, puis à être donné à d'autres. **Jamais la banque, Pd ni le pont F#** : rien n'est connu d'avance.
Étude : `../hyperacusis-study.md`. Usage et sources : `README.md`. Même modèle que Flash Guard
(`../flash-guard-plugin`).

État : phase 0 (cœur + outil d'analyse). Pas encore de gabarit obs-plugintemplate ni de CI.

## Architecture

- `src/sound-guard-core.{hpp,cpp}` : tout le traitement, sans dépendance à OBS. Pas de contrôle de 1 ms
  (`round(sr × 0,001)` échantillons). Analyse sur l'entrée non retardée, sortie retardée de `lookahead_ms`.
  - Montées : niveau rapide pondéré K (10 ms), « niveau permis » qui monte au plus de `rise_db_per_s`, reste
    tenu `rise_hold_s`, puis redescend ; cible = permis + tolérance − niveau, plancher relatif à la référence.
  - Plafond : sonie momentanée (400 ms) au-dessus de référence + `ceiling_lu`, avec un taux ; descente
    immédiate, retour à `ceiling_release_db_per_s`.
  - Aigus : 4 passe-bandes (2,5 / 3,5 / 5 / 7 kHz, Q 2) mesurés sur 50 ms ; deux critères, le plus fort
    l'emporte : saillance (bande / reste, comparée au même rapport pour un bruit rose, intégré numériquement
    sur la réponse réelle du filtre) et niveau de la bande comparé à la référence. Le creux s'applique par
    4 cloches en série sur le signal retardé ; les coefficients changent au pas, l'état des filtres est gardé.
  - Référence : histogramme glissant (cases de 0,25 dB) de la sonie momentanée, une valeur toutes les 100 ms,
    silences exclus (porte −50 LUFS), médiane ; −18 LUFS tant qu'il y a moins de 10 s de mesures.
- `src/settings-io.{hpp,cpp}` : fichier de réglages (JSON plat, comme les réglages OBS). La table `kFields`
  est l'unique description des réglages (clé, bornes, unité, aide en anglais) : le filtre et l'interface la
  reprendront. Ajouter un champ à `Settings` = ajouter sa ligne dans la table. `src/json-lite.hpp` : copie de
  celui de Flash Guard.
- `tools/analyze.cpp` : l'outil hors ligne, en flux (un set d'une heure ne tient pas en mémoire par pas).
  `synth` écrit le WAV de démonstration. `tools/wav-io.cpp` : WAV sans dépendance, positions sur 64 bits.
- `tools/core-test.cpp` : banc d'essai, code de retour non nul en cas d'échec.

## Garantie de l'anticipation

Latence `Lt` pas. Cible large bande `g[t] = min(montée, plafond)`. `m[t] = min g[t−Lt … t]` (Lt + 1 valeurs),
`s[t] = moyenne m[t−Lt+2 … t]` (Lt − 1 valeurs). Pendant le pas de sortie `u`, on joue l'entrée du pas
`u − Lt` avec un gain interpolé de `s[u−2]` à `s[u−1]`. Chaque `m[k]` qui entre dans ces deux moyennes a une
fenêtre qui contient `u − Lt`, donc les deux extrémités, et toute l'interpolation, restent ≤ `g[u − Lt]`.
`lookahead_ms` vaut au moins 2 pas.

## Mesures (banc d'essai, 2026-12-15)

- BS.1770 : sinus à 997 Hz, 0 dBFS sur un canal → −3,012 LUFS à 48 kHz, −3,007 à 44,1 kHz (attendu −3,01).
- Latence exacte : 960 trames à 48 kHz.
- Bruit rose stable : aucune réduction (saillance ≈ −9 dB sous le seuil doux).
- Saut de +20 dB après 10 s de silence (sinus à 1 kHz, niveau stable) : la sortie monte à 200 dB/s en doux,
  80 dB/s en protégé, exactement la limite ; le niveau plein est atteint en 97 ms et 291 ms.
  Sur du bruit rose, la pente mesurée sur 20 ms fluctue de ±100 dB/s : ne pas mesurer la montée sur un bruit.
- Frappes répétées à +12 dB : seule la première est réduite (−6 dB), les suivantes à 0.
- Sinus à 4 kHz aussi fort qu'une nappe : creux de 5,7 dB à 3,5 kHz. Le critère de saillance seul n'y
  suffisait pas (un sinus ne domine pas le reste du spectre) : d'où le critère de niveau.
- Passage à +16 LU : gain −5,35 dB (attendu −5,33).
- Fichier de réglages : aller-retour identique pour les deux préréglages (30 champs) ; 6 cas d'erreur reconnus.
- Démo, outil d'analyse : « unprovoked » à 0 dans les deux préréglages. La remontée lente après un passage
  est comptée à part.

## Construire et tester

```sh
cmake -S tools -B build_tools -DCMAKE_BUILD_TYPE=Release && cmake --build build_tools
build_tools/sound-guard-test
```

## Reste à faire

Phase 0 : régler les seuils sur des enregistrements du streamer (aucun pour l'instant) ; tester à 44,1 kHz
et en mono dans l'outil. Phase 1 : filtre OBS (gabarit de Flash Guard), modes doux / protégé / analyse,
OSC, guide en anglais avec la raison des alertes de sécurité (logiciel non signé) et la marche à suivre.
Phase 3 : sons purs (creux étroits), rugosité, dose.
