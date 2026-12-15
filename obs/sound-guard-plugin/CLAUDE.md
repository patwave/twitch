# CLAUDE.md — Sound Guard

Filtre audio OBS pour les personnes hyperacousiques, destiné à un streamer qui joue **sa propre musique en
direct**, puis à être donné à d'autres. **Jamais la banque, Pd ni le pont F#** : rien n'est connu d'avance.
Étude : `../hyperacusis-study.md`. Usage et sources : `README.md`. Même modèle que Flash Guard
(`../flash-guard-plugin`).

État : phase 1 en cours. Le filtre OBS compile (macOS) et est installé sur ce Mac, pas encore essayé dans OBS. Gabarit obs-plugintemplate et CI (`obs-plugin-sound-guard-push.yaml`, `-pr.yaml`) en place. Page de contrôle commune (`../common/web/index.html`), servie sur 127.0.0.1:9020 (dix essais) : registre des filtres sous `g_registry_mtx`, état JSON (`state_json`), commandes par `apply_command` comme l'OSC.

## Architecture

- `src/sound-guard-core.{hpp,cpp}` : tout le traitement, sans dépendance à OBS. Pas de contrôle de 1 ms
  (`round(sr × 0,001)` échantillons). Analyse sur l'entrée non retardée, sortie retardée de `lookahead_ms`.
  - Montées : niveau rapide pondéré K (10 ms), « niveau permis » qui monte au plus de `rise_db_per_s`, reste
    tenu `rise_hold_s`, puis redescend ; cible = permis + tolérance − niveau, plancher relatif à la référence.
  - Plafond : sonie momentanée (400 ms) au-dessus de référence + `ceiling_lu`, avec un taux ; descente
    immédiate, retour à `ceiling_release_db_per_s`.
  - Aigus : 6 passe-bandes (2,5 / 3,5 / 5 / 7 / 10 / 14 kHz, Q 2, une demi-octave d'écart) sur 50 ms ; deux critères, le plus fort
    l'emporte : saillance (bande / reste, comparée au même rapport pour un bruit rose, intégré numériquement
    sur la réponse réelle du filtre) et niveau de la bande comparé à la référence. Le creux s'applique par
    6 cloches en série sur le signal retardé ; les coefficients changent au pas, l'état des filtres est gardé.
  - Référence : histogramme glissant (cases de 0,25 dB) de la sonie momentanée, une valeur toutes les 100 ms,
    silences exclus (porte −50 LUFS), médiane ; −18 LUFS tant qu'il y a moins de 10 s de mesures.
- `src/settings-io.{hpp,cpp}` : fichier de réglages (JSON plat, comme les réglages OBS). La table `kFields`
  est l'unique description des réglages (clé, bornes, unité, aide en anglais) : le filtre et l'interface la
  reprendront. Ajouter un champ à `Settings` = ajouter sa ligne dans la table. JSON minimal : `../common/src/json-lite.hpp`.
- `src/sound-guard-filter.cpp` : filtre OBS (`sound_guard_filter`, `filter_audio`). Le `Processor` ne vit que dans
  le fil audio ; `update` prépare les réglages sous `mtx`, repris au bloc suivant. Les clés OBS sont celles de
  la table des réglages ; liste Préréglage (gentle, balanced, protect, custom ; custom garde ses valeurs dans `custom_values`,
  au format du fichier de réglages), un raccourci clavier OBS par préréglage
  (`sound_guard.preset.<nom>`) : choisir un préréglage recopie ses
  valeurs, toucher un champ qui s'en écarte fait passer en custom (rappels `modified`). Quatre curseurs
  principaux aux bornes étroites (`kMain`), le reste dans « Advanced ». OSC : préfixe `/obs/sound`, sortie
  9000 (gain, rise, ceiling, highs, momentary, reference, active, toutes les 100 ms de son), entrée 9004
  (Flash Guard écoute sur 9001) ; `/query` renvoie le préréglage et les réglages principaux. Une coupure du
  flux de plus d'une seconde réinitialise le traitement (pas le niveau habituel) ; les écarts plus courts,
  fréquents avec VLC, sont ignorés et notés dans le journal (`audio timestamp gap`).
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
- Baisses brusques entendues dans OBS (2026-12-15) : causées par OBS, pas par le traitement. Le filtre se
  remettait à zéro à chaque écart d'horodatage de plus de 50 ms (VLC : 186 ms relevés), ce qui vidait la
  ligne à retard et ramenait le niveau permis au plancher ; et la référence sautait de −18 à la vraie valeur
  à la fin du rodage. Hors ligne, Alèmyé (Mahmoud Ahmed) n'est touché que 0,5 % du temps en doux.
  Un essai de préréglages plus doux (plafond +12 LU, aigus jugés après le plafond) a été retiré : Patrice
  a jugé que le filtre ne protégeait plus.
- Aigus au-dessus de 8 kHz (2026-12-15) : sur Ground Zero, autant d'énergie par octave entre 8 et 20 kHz
  qu'entre 2 et 8 kHz (souffle, crissements), hors de portée des 4 bandes d'origine. Bandes 10 et 14 kHz
  ajoutées. Ground Zero : creux moyens de 5,5 à 8 dB sur les six bandes entre 120 et 180 s en protégé ;
  part du temps où le filtre agit : doux 65 %, protégé 88 %. Alèmyé : doux 0,4 %, protégé 17 %.

## Piège OBS : ordre des appels quand un réglage change

La fenêtre des propriétés (OBS 31, `properties-view.cpp`, `WidgetInfo::ControlChanged`) appelle `update`
**tout de suite** (rappel « visuel » du dialogue des filtres), **puis** le rappel `modified`, puis un second
`update` 500 ms plus tard, perdu si `modified` a demandé un rafraîchissement (le widget qui porte le minuteur
est détruit). Résultat observé par Patrice : choisir « protect » n'agissait qu'après avoir désactivé puis
réactivé le filtre. D'où : `sg_update` tranche seul entre préréglage et champs (`last_preset`), les rappels
`modified` ne servent qu'à l'affichage. Au chargement, OBS appelle aussi les rappels mais ignore leur réponse.

## Construire et tester

Filtre OBS sur ce Mac :

```sh
printf 0 > cmake/.CMakeBuildNumber   # build local hors CI
cmake --preset macos && cmake --build --preset macos
rm -rf ~/Library/Application\ Support/obs-studio/plugins/obs-sound-guard.plugin
cp -R build_macos/RelWithDebInfo/obs-sound-guard.plugin ~/Library/Application\ Support/obs-studio/plugins/
```
Journal : chercher `[obs-sound-guard]`.

Cœur et outil :

```sh
cmake -S tools -B build_tools -DCMAKE_BUILD_TYPE=Release && cmake --build build_tools
build_tools/sound-guard-test
```

## Reste à faire

Phase 0 : régler les seuils sur des enregistrements du streamer (aucun pour l'instant) ; tester à 44,1 kHz
et en mono dans l'outil. Phase 1 : essayer le filtre dans OBS, build Windows (CI), guide en anglais avec la raison des alertes de sécurité (logiciel non signé) et la marche à suivre.
Phase 3 : sons purs (creux étroits), rugosité, dose.
