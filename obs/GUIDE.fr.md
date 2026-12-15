# Gentle Stream — guide du streamer

*[English version](GUIDE.md)*

Gentle Stream, ce sont deux filtres OBS gratuits qui rendent un stream plus facile à regarder et à écouter
pour les personnes sensibles :

- **Flash Guard** (vidéo) ralentit les clignotements rapides. Au-delà de trois flashes par seconde, un
  clignotement peut déclencher une crise chez les personnes atteintes d'épilepsie photosensible.
- **Sound Guard** (audio) adoucit ce qui fait mal aux personnes hyperacousiques : les attaques soudaines,
  les passages beaucoup plus forts que le reste, et les aigus agressifs. Il est fait pour la musique en
  direct, expérimentale comprise, et cherche à laisser la musique elle-même intacte.

Une seule page de contrôle, en dock dans OBS, montre ce que font les deux filtres et permet de changer
leurs réglages pendant le stream.

> Gentle Stream **réduit** l'inconfort et les risques. Ce n'est pas un dispositif médical. Il ne remplace
> pas un test de photosensibilité de vos contenus, et il ne rend pas un stream fort sans danger pour tout
> le monde.

Il faut OBS Studio 31 ou plus récent, sur macOS (12 ou plus récent, Intel ou Apple Silicon) ou Windows
10/11 (64 bits). Vous pouvez installer un seul filtre, ou les deux.

## 1. Installer

- **Windows :** un seul installeur pour les deux filtres, `gentle-stream-…-windows-x64-setup.exe`, sur
  la page de la release [Gentle Stream 0.2.0](https://github.com/patwave/twitch/releases/tag/gentle-stream/0.2.0).
- **macOS :** un `…-macos-universal.pkg` par filtre, sur la même page
  [Gentle Stream 0.2.0](https://github.com/patwave/twitch/releases/tag/gentle-stream/0.2.0).

Les versions suivantes, quand il y en aura, sont sur la [page des releases](https://github.com/patwave/twitch/releases).
**Fermez OBS avant d'installer.**

### Pourquoi votre ordinateur affiche une alerte

Gentle Stream est gratuit, et son auteur ne tire aucun revenu de ses logiciels. Il n'y a donc pas de
budget pour les licences annuelles de signature de code (Apple Developer Program, certificat de signature
Windows). C'est la seule raison des alertes de macOS et de Windows : les fichiers ne sont pas signés, et le
système ne sait pas qui les a faits. C'est attendu. Voici comment passer l'alerte.

### macOS

1. Double-cliquez sur le `.pkg`. macOS dit qu'il ne peut pas vérifier le développeur. Cliquez sur
   **Terminé** (ou **OK**).
2. Ouvrez **Réglages Système → Confidentialité et sécurité**, descendez jusqu'au message qui parle de
   l'installeur, et cliquez sur **Ouvrir quand même**. Confirmez avec votre mot de passe ou Touch ID.
3. Suivez l'installeur.

Sur macOS 14 et plus ancien, vous pouvez aussi faire un clic droit sur le `.pkg`, choisir **Ouvrir**, puis
**Ouvrir** à nouveau.

### Windows

1. Double-cliquez sur `gentle-stream-…-setup.exe`. Windows affiche **Windows a protégé votre ordinateur** :
   cliquez sur **Informations complémentaires**, puis **Exécuter quand même**. Windows demande ensuite
   d'autoriser les modifications : cliquez sur **Oui**. Les filtres vont dans le dossier d'OBS commun à
   tous les utilisateurs, ce qui demande cette autorisation.
2. Choisissez la langue, puis les filtres : les deux sont cochés, décochez-en un pour n'installer que
   l'autre.
3. Cliquez sur **Installer**. Si OBS est ouvert, l'installeur vous demande d'abord de le fermer.
   Il installe aussi le runtime Microsoft Visual C++ dont OBS et les filtres ont besoin, si votre
   ordinateur ne l'a pas encore (utile sur un ordinateur qui n'est pas connecté à internet).

Pour retirer Gentle Stream : **Paramètres → Applications → Applications installées → Gentle Stream (OBS
filters) → Désinstaller**.

Sans l'installeur, la page de release de chaque filtre propose aussi un `…-windows-x64.zip` :
décompressez-le et déplacez le dossier `obs-flash-guard` ou `obs-sound-guard` dans
`C:\ProgramData\obs-studio\plugins\` (créez le dossier `plugins` s'il n'existe pas). Si Windows a
marqué le zip comme venant d'internet, faites d'abord clic droit → **Propriétés** → cochez **Débloquer**.

Puis lancez OBS.

## 2. Vidéo : Flash Guard

Posez Flash Guard sur la scène que voient vos spectateurs, pour qu'il couvre tout : jeu, caméra, alertes,
vidéos.

1. Dans **Scènes**, clic droit sur votre scène → **Filtres**.
2. Sous **Filtres d'effets**, cliquez sur **+** → **Flash Guard (photosensibilité)**.
3. Gardez les réglages par défaut : ils suivent les seuils des WCAG.

Si vous passez d'une scène à l'autre, le plus simple pour toutes les couvrir est une scène « principale »
qui contient vos autres scènes comme sources, avec Flash Guard dessus.

| Mode | Ce qu'il fait |
|---|---|
| **Automatique** (par défaut) | Ralentit seulement les zones qui clignotent, et seulement pendant qu'elles clignotent. Le mouvement reste net : seule la luminosité de la zone est ralentie. |
| **Toujours** | Ralentit les changements de luminosité de toute l'image, en permanence. Le plus sûr, mais les scènes claires et les changements de plan apparaissent plus lentement. |
| **Analyse seule** | Mesure sans rien changer. Utile pour vérifier vos contenus. |

Pour voir ce que fait Flash Guard, cochez **Teinter les zones filtrées** : les zones ralenties prennent une
teinte bleue. **Cette teinte est visible par vos spectateurs** : décochez-la avant de passer en direct.

Par défaut, Flash Guard suit la règle de taille de la WCAG : une zone qui clignote ne compte que si elle
couvre au moins un quart d'un champ visuel de 10°, soit environ 3 % de l'écran. Les petites zones,
comme le grain ou le scintillement d'un vieux film en noir et blanc, sont laissées telles quelles. Cochez
**Atténuer aussi les petites zones qui clignotent** pour les ralentir aussi : plus strict, mais les vieux
films et les images chargées sont plus souvent brouillés.

## 3. Audio : Sound Guard

Posez Sound Guard sur votre **musique** seulement : l'interface audio, l'entrée de table de mixage ou la
source média qui la porte. Pas sur votre micro : il n'est pas fait pour la voix.

1. Dans le **Mixeur audio**, cliquez sur les trois points (ou la roue dentée) à côté de votre source de
   musique → **Filtres**.
2. Sous **Filtres audio**, cliquez sur **+** → **Sound Guard (hyperacousie)**.
3. Choisissez un préréglage (voir plus bas).

### Garder le son et l'image synchrones

Pour adoucir une attaque *avant* qu'elle n'arrive aux spectateurs, Sound Guard écoute 20 ms en avance, ce
qui retarde votre musique de 20 ms. La plupart des gens ne le remarqueront jamais. Si vous jouez face
caméra et voulez que ce soit exact, ajoutez un filtre **Render Delay** de 20 ms sur votre caméra (ou sur la
scène). Si vous changez l'**Anticipation** dans les réglages avancés, mettez la même valeur.

### Entendre ce qu'entendent vos spectateurs

Par défaut, OBS ne vous fait pas entendre une source. Pour écouter à travers Sound Guard : **Édition →
Propriétés audio avancées**, réglez le **monitoring audio** de votre source de musique sur **monitoring et
sortie** (en anglais *Monitor and Output*), et choisissez votre casque dans **Paramètres → Audio →
Périphérique de monitoring**.

### Préréglages

| Préréglage | Pour qui |
|---|---|
| **Doux** (par défaut) | Touche rarement la musique. Adoucit les attaques soudaines, les passages très forts et les aigus agressifs seulement quand ils ressortent nettement. |
| **Équilibré** | Entre les deux. |
| **Protégé** | Pour les spectateurs sensibles. Agit plus tôt et plus fort. |
| **Personnalisé** | Vos réglages, conservés : toucher un réglage fait passer en Personnalisé, et choisir Personnalisé à nouveau rappelle vos réglages. |

Ce que fait Sound Guard, en clair :

- **Attaques soudaines.** Un son qui passe de faible à fort en quelques millisecondes fait sursauter.
  Sound Guard étire ce saut sur environ 0,1 s (Doux) à 0,3 s (Protégé). Les coups répétés au même niveau ne
  sont pas touchés : seul le premier est adouci.
- **Passages forts.** Il apprend le niveau habituel de votre musique sur les dernières minutes. Un passage
  beaucoup plus fort est baissé, en douceur : il reste plus fort que le reste, juste moins écrasant.
- **Aigus agressifs.** Il surveille six bandes aiguës, de 2,5 kHz à 14 kHz. Quand l'une d'elles est bien
  plus forte que dans un son naturel, ou bien plus forte que votre niveau habituel, seule cette bande est
  baissée.

Il lui faut une dizaine de secondes de musique pour apprendre votre niveau habituel. Jusque-là, seules les
attaques soudaines sont adoucies.

Les réglages principaux sont en haut des propriétés du filtre ; tout le reste est sous **Réglages
avancés**, avec une bulle d'aide pour chacun.

## 4. La page de contrôle

![La page de contrôle de Gentle Stream, avec des données d'exemple](docs/control-page.png)

La page de contrôle montre les deux filtres dans un seul panneau, en direct : ce que chacun fait en ce
moment, une courbe des 30 dernières secondes, les boutons de préréglage et de mode, et les réglages
principaux. Elle tourne dans OBS ; il n'y a rien d'autre à installer. Elle ne clignote jamais et n'émet
aucun son. Ses textes sont en anglais.

### L'ajouter comme dock

1. Ouvrez les propriétés de l'un ou l'autre filtre. La première ligne donne l'adresse de la page :
   `http://127.0.0.1:9002/` pour Flash Guard, `http://127.0.0.1:9020/` pour Sound Guard. Les deux adresses
   montrent les deux filtres.
2. Dans OBS, ouvrez **Docks → Docks de navigateur personnalisés**, entrez un nom (par exemple *Gentle
   Stream*) et cette adresse, puis **Appliquer**.
3. La page apparaît comme un panneau. Placez-la où vous voulez dans la fenêtre d'OBS ; elle tient dans une
   colonne étroite.

Ne l'ajoutez qu'une fois. La page trouve seule les deux filtres et n'affiche que ceux qui tournent. Si OBS
est fermé, elle attend et se reconnecte. Elle n'accepte que les connexions venant de votre ordinateur.

### Lire la courbe

Chaque filtre a sa courbe des 30 dernières secondes ; le bord droit, c'est maintenant.

- La **fine ligne en haut** veut dire que rien n'est modifié.
- La **zone dorée suspendue dessous** montre combien a été adouci, instant par instant. Plus elle descend,
  plus le filtre travaille.
- Pour **Sound Guard**, la profondeur est la réduction en décibels, sur tout le son ou dans la bande aiguë
  la plus creusée. Le chiffre en haut à droite est la réduction la plus forte des deux dernières secondes.
- Pour **Flash Guard**, la profondeur est le nombre de flashes par seconde ; la ligne grise marque 3 par
  seconde, le seuil de danger.

Au-dessus de la courbe, une courte phrase dit ce que le filtre a fait ces dernières secondes : « Listening.
Nothing to soften. » (rien à adoucir), « Softening sudden attacks and taming harsh highs around 5 kHz. »
(attaques adoucies, aigus calmés vers 5 kHz)… Quand un filtre travaille, sa phrase passe en doré. Une
nouvelle action s'affiche tout de suite ; sinon la phrase reste quelques secondes, le temps de la lire.

En dessous, une ligne plus discrète garde ce qui s'est passé dans les trois dernières minutes, pour que des
actions qui se suivent de près ne se perdent pas : « Earlier: sudden attacks a moment ago; harsh highs
around 10 kHz 2 minutes ago. »

Si votre système demande aux applications de réduire les animations, la courbe n'est redessinée qu'à
l'arrivée de nouvelles données.

## 5. Raccourcis clavier et Stream Deck

### Les préréglages de Sound Guard sur une touche

Chaque filtre Sound Guard a un raccourci par préréglage : **Paramètres → Raccourcis clavier**, puis cherchez
le nom du filtre (« Sound Guard : préréglage protégé », etc.). Avec l'application Elgato Stream Deck,
utilisez son action **Raccourci clavier** (*Hotkey*) et la même combinaison de touches.

### Bitfocus Companion

L'application Elgato ne parle pas OSC, mais **Bitfocus Companion**, oui. Companion est gratuit, et il pilote
les Stream Deck à la place de l'application Elgato. Un seul des deux peut piloter l'appareil à la fois.

**Flash Guard : page toute prête.**

1. Installez Companion (version 5.1 ou plus récente) depuis bitfocus.io et lancez-le. Quittez
   l'application Elgato.
2. Téléchargez
   [`flash-guard.companionconfig`](https://github.com/patwave/twitch/raw/main/obs/flash-guard-plugin/companion/flash-guard.companionconfig).
3. Dans l'interface web de Companion, ouvrez **Import / Export** → **Import**, et choisissez le fichier.
   Laissez-le créer la connexion **flash_guard**, et acceptez s'il propose d'installer le module
   **Generic: OSC**.
4. Dans OBS, dans les réglages du filtre Flash Guard, cochez **Recevoir des commandes en OSC** (port `9001`)
   et **Envoyer l'état en OSC** (hôte `127.0.0.1`, port `9000`).
5. Appuyez une fois sur **FILTERING** : Flash Guard renvoie son état et le bouton du mode s'allume.

La page a quatre boutons : **AUTO**, **ALWAYS**, **OFF** s'allument selon le mode en cours, et **FILTERING**
s'allume pendant qu'une partie de l'image est ralentie.

**Sound Guard : à la main.**

1. Dans OBS, dans les réglages du filtre Sound Guard, cochez **Recevoir des commandes en OSC** (port
   `9004`) et **Envoyer l'état en OSC** (hôte `127.0.0.1`, port `9000`).
2. Dans Companion, ouvrez **Connections**, ajoutez **Generic: OSC** : cible `127.0.0.1`, port `9004`, UDP.
   Sound Guard écoute sur son propre port : il lui faut sa propre connexion, même si vous utilisez la page
   de Flash Guard.
3. Faites un bouton par préréglage. Action : **Send string**, chemin `/obs/sound/preset`, valeur `gentle`,
   `balanced`, `protect` ou `custom`.
4. Pour allumer un bouton selon le préréglage en cours, ajoutez le retour **Listen for OSC messages**,
   chemin `/obs/sound/preset`, et cochez **Listen for Feedback** sur une connexion dont le port source est
   `9000` (celle de Flash Guard l'a déjà). Envoyez une fois `/obs/sound/query` pour recevoir l'état.

Un seul programme peut écouter sur le port 9000. Si vous l'utilisez déjà pour autre chose, choisissez un
autre port et mettez le même numéro dans OBS et dans Companion.

Companion a un **émulateur**, un Stream Deck virtuel dans le navigateur : vous pouvez construire et essayer
les boutons avant d'acheter un appareil.

## 6. Référence OSC

Pour les musiciens et les utilisateurs avancés (Pure Data, Max, TouchOSC…). Chaque filtre a un préfixe
d'adresse dans ses réglages ; avec plusieurs filtres du même type, donnez à chacun le sien (par exemple
`/obs/sound2`).

**Flash Guard** écoute sur `9001` et envoie vers `9000`, préfixe `/obs/flash`.

| Adresse | Sens | Valeur |
|---|---|---|
| `/obs/flash/mode` | entrée et sortie | `0`, `1`, `2` ou `auto`, `always`, `off` |
| `/obs/flash/max_rate` | entrée et sortie | flashes par seconde permis, 0,5 à 3 |
| `/obs/flash/trigger` | entrée et sortie | seuil de détection, 1 à 3 |
| `/obs/flash/hold` | entrée et sortie | secondes, 0,5 à 5 |
| `/obs/flash/debug` | entrée et sortie | `0` ou `1` : teinte des zones filtrées |
| `/obs/flash/small_spots` | entrée et sortie | `0` ou `1` : atténuer aussi les petites zones |
| `/obs/flash/query` | entrée | sans argument : renvoie réglages et état |
| `/obs/flash/rate` | sortie | flashes par seconde, zone la plus touchée |
| `/obs/flash/danger` | sortie | part de l'image (0–1) au-delà de 3 flashes par seconde |
| `/obs/flash/area` | sortie | part de l'image (0–1) en cours de ralentissement |
| `/obs/flash/active` | sortie | `1` pendant un ralentissement |

**Sound Guard** écoute sur `9004` et envoie vers `9000`, préfixe `/obs/sound`.

| Adresse | Sens | Valeur |
|---|---|---|
| `/obs/sound/preset` | entrée et sortie | `gentle`, `balanced`, `protect`, `custom` (ou `0` à `3`) |
| `/obs/sound/<réglage>` | entrée et sortie | n'importe quel réglage par sa clé, par exemple `/obs/sound/ceiling_lu 6` ; en changer un fait passer en Personnalisé |
| `/obs/sound/query` | entrée | sans argument : renvoie le préréglage et les réglages principaux |
| `/obs/sound/gain` | sortie | réduction sur tout le son, en dB (0 ou moins), toutes les 100 ms |
| `/obs/sound/rise`, `/ceiling` | sortie | part due aux attaques soudaines, aux passages forts |
| `/obs/sound/highs` | sortie | creux le plus profond d'une bande aiguë, en dB |
| `/obs/sound/momentary`, `/reference` | sortie | sonie actuelle et niveau habituel, en LUFS |
| `/obs/sound/active` | sortie | `1` pendant une réduction de plus de 1 dB |

Les clés des réglages et leurs bornes sont dans le README de Sound Guard.

## Dépannage

- **Un filtre n'est pas dans la liste :** OBS était ouvert pendant l'installation, ou les fichiers ne sont
  pas dans le bon dossier. Fermez complètement OBS et reprenez l'étape d'installation.
- **La page de contrôle ne s'affiche pas :** vérifiez l'adresse dans les propriétés du filtre. Si un autre
  programme utilise le port, le filtre prend le suivant libre (9003, 9021…), et les propriétés l'indiquent.
- **La musique est en retard sur l'image :** ajoutez le filtre Render Delay décrit en section 3.
- **Sound Guard semble ne rien faire au début :** il apprend votre niveau habituel pendant les dix
  premières secondes de musique.
- **Journal d'OBS :** Aide → Fichiers journaux → Afficher le journal actuel, puis cherchez
  `obs-flash-guard` ou `obs-sound-guard`.

## D'où viennent les choix

Chaque seuil vient d'une recherche ou d'une norme publiée quand il en existe une. Les tableaux complets,
réglage par réglage, sont dans le [README de Flash Guard](flash-guard-plugin/README.md) et le
[README de Sound Guard](sound-guard-plugin/README.md).

- Clignotements : WCAG 2.3.1, *Three Flashes or Below Threshold*,
  https://www.w3.org/WAI/WCAG22/Understanding/three-flashes-or-below-threshold
- Hyperacousie et tolérance au son : Tyler R. S. et al. (2014), *A review of hyperacusis and future
  directions*, American Journal of Audiology, doi:10.1044/2014_AJA-14-0010
- La région désagréable, d'environ 2,5 à 5,5 kHz : Kumar S. et al. (2008), *Mapping unpleasantness of
  sounds to their auditory representation*, JASA 124(6), https://pubmed.ncbi.nlm.nih.gov/19206807/
- Le sursaut dépend du temps de montée : https://pmc.ncbi.nlm.nih.gov/articles/PMC4393208
- Mesure de la sonie : UIT-R BS.1770 et EBU Tech 3341.

Les bandes aiguës au-dessus de 8 kHz ne viennent pas d'une étude : elles ont été ajoutées après des écoutes
sur de la musique expérimentale très brillante.
