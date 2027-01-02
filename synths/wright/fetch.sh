#!/bin/bash
# Récupère les sources de Wright Instruments dans synths/wright/source (hors du dépôt), à la version ci-dessous, avec nos correctifs.
# Lancé par build-wright.sh et server/build-synth.sh ; ne refait rien tant que ni la version ni les correctifs n'ont changé.
#   ensemble-envelope.patch   Ensemblewright : chute et tenue des cordes, nouvelle attaque des notes répétées. Au repos, les sons d'usine
#                             sont identiques au bit près (vérifié le 2026-12-30).
#   drums-gm.patch            Beatwright et Drumwright : les notes de batterie General MIDI, avec l’élément le plus proche pour ce qui manque au kit.
set -euo pipefail
cd "$(dirname "$0")"
URL=https://github.com/diellirexhaj/wright-instruments
VERSION=de26400601ae07e5978bb0b1f5393baf70f4868d
STAMP="$VERSION $(cat ./*.patch | shasum | cut -d' ' -f1)"
[ "$(cat source/.stamp 2>/dev/null || true)" = "$STAMP" ] && exit 0
rm -rf source
git clone --quiet "$URL" source
git -C source checkout --quiet "$VERSION"
for PATCH in "$PWD"/*.patch; do
  git -C source apply "$PATCH"
done
echo "$STAMP" > source/.stamp
