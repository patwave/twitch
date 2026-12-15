# Étude — protéger les personnes hyperacousiques pendant un live de musique expérimentale

État : étude préalable, 2026-12-15. Phase 0 commencée le 2026-12-15 : `obs/sound-guard-plugin/` (Sound Guard).

**Décisions (2026-12-15).** Le plugin est destiné à **un streamer qui joue sa propre musique**, en direct, puis
à être donné à d'autres. Pas de banque, pas de partition connue d'avance : **tout se décide en temps réel**,
avec pour seule anticipation les quelques millisecondes de retard du filtre. Les réglages par défaut doivent
tenir sans réglage, l'interface et la doc sont en anglais, le plugin est testé sur Windows, et il ne promet
aucune protection médicale.

## 1. Le problème

L'hyperacousie, c'est une tolérance réduite à des sons que la plupart des gens supportent. Ce n'est pas
de la surdité, et ce n'est pas la misophonie (le rejet de sons précis pour leur sens). On distingue
souvent quatre formes, seules ou combinées (Tyler et al., 2014) :

| Forme | Ce qui gêne | Conséquence pour l'outil |
|---|---|---|
| Intensité | le niveau : le seuil d'inconfort (LDL) est bien plus bas | plafonner les excursions de niveau |
| Douleur (noxacousie) | douleur physique, parfois retardée, parfois durable | la plus grave : ne jamais laisser passer un pic, compter aussi la dose |
| Gêne | le caractère du son plus que son niveau | traiter le timbre : aigus, rugosité, sons purs |
| Peur | l'anticipation, l'imprévisible | **prévenir** compte autant qu'atténuer |

Ce que disent les études, même si la recherche reste jeune et repose sur de petits effectifs :

- **Déclencheurs rapportés :** aigus, graves, bruit large bande, et surtout les **sons soudains et forts**.
  Le niveau seul n'explique pas l'inconfort.
- **Région du désagréable :** chez tout le monde, la gêne se concentre sur les fréquences d'environ
  **2,5 à 5,5 kHz** et les modulations temporelles de **1 à 16 Hz** (Kumar et al., 2008). C'est le
  territoire des crissements, des larsens et des bruits rugueux.
- **Sursaut :** il dépend du **temps de montée**. Un son qui atteint son niveau en quelques dizaines de
  millisecondes fait sursauter ; une montée plus lente (100 à 200 ms) l'évite en grande partie. Ces
  chiffres viennent surtout d'études animales ; chez l'adulte humain, la fenêtre critique irait au moins
  jusqu'à 30 ms.

La musique expérimentale concentre précisément ces déclencheurs : noise, larsens, sinus aigus tenus,
attaques brutales après un silence, nappes rugueuses, dynamique extrême. Les instruments
électroniques et les sirènes y ajoutent des sons quasi purs, aigus, et des glissandi.

## 2. Contraintes qui structurent tout

1. **Le niveau d'écoute est inconnu.** Chaque spectateur règle son volume, et le flux ne connaît pas la
   pression acoustique réelle. On ne peut donc pas viser un niveau absolu en dB SPL. On peut en revanche
   agir sur ce que le spectateur ne contrôle pas : **les écarts** par rapport au niveau auquel il s'est
   réglé, la vitesse des montées, et le timbre.
2. **Un live Twitch n'a qu'une piste audio.** La piste VOD sert à l'enregistrement, pas au choix du
   spectateur, et aucune annonce ne montre que Twitch offre ce choix en direct. Tout traitement fait dans
   OBS s'applique donc **à tout le monde**. C'est le cœur du dilemme « protéger sans trop perdre l'œuvre ».
3. **Anticiper, c'est retarder.** Pour attraper une attaque avant qu'elle ne passe, il faut voir l'audio
   en avance, donc le retarder de quelques millisecondes. OBS ne compense pas seul ce retard d'un filtre
   audio : il faut décaler la vidéo à la main. Pour de la musique, 10 à 50 ms passent inaperçus.
4. **OBS n'a pas de filtre sur le mixage final.** Un filtre audio se pose sur une source. Le streamer doit
   donc faire arriver sa musique sur une source (ou un groupe) à part de sa voix, qui ne doit pas être traitée.
   C'est à expliquer dans la doc.
5. **Rien n'est connu d'avance.** Le streamer improvise ou joue sa propre musique en direct : le filtre ne
   peut réagir qu'à ce qu'il entend, avec quelques millisecondes d'avance au mieux. Il ne peut pas annoncer
   un passage difficile ; seul le streamer le peut, par exemple avec un raccourci clavier qui affiche un
   avertissement.

## 3. Ce qui existe

- **Limiteurs de navigateur** (par exemple l'extension Firefox SleepSafe Sound Audio Normalizer) : un
  limiteur de crête côté spectateur, avec un profil « oreilles sensibles », sur Twitch, YouTube et
  d'autres. C'est du volume brut : rien sur le timbre, les montées ou l'anticipation. Ça montre aussi que
  l'approche **côté spectateur** fonctionne techniquement.
- **Suppresseurs de résonances** (soothe2, Curves Equator, Smooth Operator) : des EQ dynamiques qui
  repèrent en continu les pics spectraux agressifs et les creusent, seulement quand ils dépassent. C'est
  exactement le genre de traitement « dur sans dénaturer » qu'il faut pour les aigus. Ils sont
  commerciaux et fermés ; je n'ai pas trouvé d'équivalent libre.
- **Normes de mesure :**
  - ITU-R BS.1770 / EBU R128 pour la sonie (LUFS momentané à 400 ms, court terme à 3 s) ;
  - ISO 532-1 (Zwicker) et ECMA-418-2 (modèle de Sottek) pour la sonie perçue, la rugosité et la
    tonalité ;
  - DIN 45692 pour l'acuité (sharpness).

  Des implémentations ouvertes existent, en MATLAB et hors ligne ; aucune en temps réel trouvée.
- **Côté outils pour streamers :** rien de dédié à l'hyperacousie n'a été trouvé.

## 4. Où agir : quatre architectures

| | Où | Pour qui | Œuvre préservée ? | Coût |
|---|---|---|---|---|
| A | Filtre OBS sur la source musique | tout le monde | partiellement : tout le monde entend la version adoucie | moyen |
| B | Second flux « version douce » | qui le choisit | oui | double débit et double diffusion : lourd pour un streamer seul |
| C | Extension navigateur chez le spectateur | qui l'installe | oui, et réglable selon sa forme d'hyperacousie | élevé (WASM, publication, pas de mobile) |
| D | Prévenir : bandeau et chat avant un passage difficile | tout le monde | oui, rien n'est modifié | faible, mais l'annonce dépend du streamer |

**Recommandation : A + D, avec C en option plus tard.**

- **A** a deux modes : *doux* par défaut, qui ne touche presque jamais l'œuvre, et *protégé*,
  que le streamer active par un raccourci clavier ou en OSC, par exemple à la demande d'un spectateur.
- **D** coûte peu, ne dénature rien, et sert directement la forme « peur ». Sans partition, l'annonce vient
  du streamer : un raccourci clavier « passage intense à venir » qui affiche un bandeau. Le filtre, lui, peut
  signaler ce qu'il est en train d'atténuer (indicateur à l'écran, OSC).
- **C** se fera en réutilisant le même cœur de traitement compilé en WebAssembly. C'est la seule option
  qui donne à chaque spectateur ses propres seuils. À garder pour une seconde phase.

Le cœur de traitement s'écrit en C++ portable, sans dépendance, comme le détecteur de Flash Guard. Il se
branche dans OBS, dans un outil d'analyse hors ligne (section 6), et plus tard dans une extension (WASM).

## 5. Le traitement : atténuer sans dénaturer

Principe directeur : **ne rien faire tant qu'on est sous les seuils**. On ne compresse pas tout en
permanence : on agit seulement sur les excursions, avec des gains lents et lisses, et **par bande**
plutôt que sur tout le spectre.

### Détecteurs, du plus important au moins important

1. **Montées brutales (sursaut).**
   - Mesure : la vitesse de montée de la sonie à court terme, en dB par seconde, sur des fenêtres de
     5 à 50 ms.
   - Traitement : un limiteur de vitesse de montée, l'équivalent sonore de Flash Guard. Le gain de sortie
     ne peut monter que de N dB par seconde au-dessus d'un plancher, avec 5 à 20 ms d'anticipation pour
     arrondir l'attaque.
   - Ce qui reste de l'œuvre : le geste reste, mais l'attaque passe de « claque » à « crescendo très
     court ».
2. **Excursions de niveau.**
   - Mesure : la sonie momentanée (BS.1770, 400 ms) comparée à une **référence glissante**, la sonie
     médiane des dernières minutes. C'est sur cette référence que le spectateur a réglé son volume.
   - Traitement : un plafond relatif, par exemple +6 LU au-dessus de la référence, appliqué avec un
     taux (3:1 par exemple) plutôt qu'en mur. Un fortissimo reste plus fort que le reste ; il est juste
     moins écrasant.
3. **Aigus agressifs.**
   - Mesure : l'énergie par bande critique (Bark), surtout entre 2 et 8 kHz, comparée à une pente de
     référence (le spectre moyen du morceau, ou un rose incliné).
   - Traitement : un EQ dynamique par bandes qui creuse une bande seulement quand elle dépasse son
     plafond, lissé entre bandes voisines pour éviter les trous.
   - Pour les **sons purs tenus** (sinus, larsen, sirène) : une détection de tonalité (pic étroit et
     stable) avec un creux étroit, comme les suppresseurs de résonances.
4. **Rugosité et battements** (modulations de 1 à 16 Hz, puis jusqu'à environ 70 Hz pour la rugosité).
   - Mesure : la profondeur de modulation de l'enveloppe par bande.
   - Traitement : un lissage de l'enveloppe, plus délicat, car c'est souvent la matière même de l'œuvre.
     Phase 2.
5. **Graves envahissants.** Un plafond sur les bandes sous 100 Hz, même principe que le point 3.
6. **Dose.** Une sonie intégrée sur 30 à 60 s. Si un passage dense dure, le plafond baisse doucement.
   Utile pour la forme douleur, où l'effet est cumulatif.

### Garder l'œuvre

- Les seuils sont **relatifs à la pièce**, pas absolus : un morceau calme et un noise saturé ont chacun
  leur référence.
- Le traitement est **par bande** : on ne baisse pas tout parce que les aigus dépassent.
- Le contraste survit : on applique des taux, pas des murs, et on garde l'ordre des intensités.
- Sans anticipation possible, on préfère des **réductions qui s'installent vite et se relâchent lentement** :
  après un passage dur, le filtre reste un peu plus prudent quelques secondes, au lieu de pomper.
- L'outil publie en OSC ce qu'il fait (réduction par détecteur), comme Flash Guard. On peut ainsi écouter,
  mesurer et régler sur la vraie musique du streamer.

### Technique

- **Banc de filtres :**
  - Filtres IIR (passe-bande à la Bark, ou croisements Linkwitz-Riley) : pas de latence hormis
    l'anticipation choisie.
  - Ou une STFT : plus précise pour les pics étroits, mais 10 à 20 ms de latence et le risque
    d'artefacts de phase.
  - À trancher par l'écoute : je commencerais par les IIR, plus la STFT seulement pour les creux étroits.
- **Charge CPU :** 24 bandes en stéréo à 48 kHz, c'est léger.
- **Dans OBS :** un filtre audio (`filter_audio`) sur la source musique, plus OSC et l'affichage des
  réductions. La latence d'anticipation se compense par le décalage de synchronisation des sources vidéo,
  à documenter.

## 6. Valider : la partie la plus difficile

On ne peut pas valider ça sans personnes concernées.

- Le **réglage** se fait sur la vraie musique du streamer, pas sur des signaux de synthèse. D'où un **outil
  d'analyse hors ligne** (voir plus bas).
- Il faut des **testeurs hyperacousiques**, en ligne ou via une association (France Acouphènes traite
  aussi l'hyperacousie). Ils écoutent des extraits avant et après traitement, à leur propre volume.
- Comme pour Flash Guard, on ne promet aucune protection médicale : l'outil **réduit l'inconfort**,
  il ne garantit rien.

### Outil d'analyse hors ligne : nécessaire

En direct, on ne peut ni rejouer un passage, ni comparer deux réglages, ni faire écouter un extrait
avant / après à un testeur. Il faut donc un petit outil en ligne de commande, construit sur **le même cœur
C++ que le filtre** (le même code, donc les mêmes décisions) :

- **Entrée :** un enregistrement WAV d'un set du streamer, et un jeu de réglages.
- **Sortie :**
  - un rapport horodaté des passages détectés : montée brutale, excursion, aigus, son pur, avec leur
    intensité et la réduction appliquée ;
  - le WAV traité, pour l'écoute A/B ;
  - des extraits courts avant / après autour de chaque passage, prêts à envoyer aux testeurs.
- **Usage :**
  - régler les seuils par défaut sur la vraie musique ;
  - vérifier qu'un réglage ne dénature pas les passages calmes : la réduction doit y rester à zéro ;
  - servir de test de non-régression à chaque version du plugin.

Ce qu'il faut du streamer : **quelques enregistrements de ses sets**, en WAV, sans la voix si possible,
plutôt des passages variés (calmes, denses, les plus durs).

## 7. Plan proposé

| Phase | Contenu | Résultat |
|---|---|---|
| 0 | Cœur C++ (sonie BS.1770, montée, bandes Bark, tonalité) + outil d'analyse hors ligne, sur des enregistrements des sets du streamer | carte des passages difficiles de sa musique ; seuils de départ ; extraits avant / après pour les testeurs |
| 1 | Filtre OBS : limiteur de montée + plafond relatif + EQ dynamique des aigus ; modes doux / protégé / analyse ; OSC | utilisable en live |
| 2 | Avertissements : raccourci du streamer → bandeau ; indicateur de ce que le filtre atténue | forme « peur » couverte en partie |
| 3 | Sons purs et rugosité, dose ; extension navigateur (WASM) si la demande est là | réglage par spectateur |

## 8. Questions pour Patrice

1. Y a-t-il **une personne précise** à l'origine de l'idée ? Connaître sa forme d'hyperacousie (niveau,
   douleur, aigus, sursaut) orienterait les priorités. Et pourrait-elle tester ?
2. ~~Contenu connu d'avance ?~~ Non : musique propre au streamer, jouée en direct, sans banque.
3. Version adoucie **pour tous** en permanence (mode doux), **à la demande** (commande ou vote), ou les
   deux ?
4. Quelle **latence** acceptes-tu sur la musique ? Je propose 20 ms par défaut.
5. ~~Plugin à donner ?~~ Oui, tranché le 2026-12-15 (voir en tête).

## Sources

- Hyperacousie, revue clinique (StatPearls / NCBI) : https://www.ncbi.nlm.nih.gov/books/NBK557713/
- Hyperacousie, revues et études qualitatives : https://pmc.ncbi.nlm.nih.gov/articles/PMC6122267 ,
  https://pmc.ncbi.nlm.nih.gov/articles/PMC8642094 , https://pmc.ncbi.nlm.nih.gov/articles/PMC11001428/ ,
  https://en.wikipedia.com/wiki/Hyperacusis
- Kumar et al. 2008, « Mapping unpleasantness of sounds to their auditory representation », JASA 124(6) :
  https://pubmed.ncbi.nlm.nih.gov/19206807/
- Réflexe de sursaut et temps de montée : https://pmc.ncbi.nlm.nih.gov/articles/PMC4393208 ,
  https://www.taylorfrancis.com/books/9781317783299/chapters/10.4324/9781315807355-6
- Pistes audio Twitch (VOD seulement) : https://twitch.uservoice.com/forums/923368-video-features/suggestions/46517305-multiple-audio-channels ,
  https://psistream.com/guides/keep-twitch-vods-unmuted , https://github.com/streamlink/streamlink/discussions/4468
- Limiteur côté spectateur : https://addons.mozilla.org/addon/sleepsafe-sound-normalizer/
- ECMA-418-2 (Sottek) et implémentation ouverte : https://ecma-international.org/wp-content/uploads/ECMA-418-2_4th_edition_june_2025.pdf ,
  https://dael.euracoustics.org/confs/fa2025/data/articles/000951.pdf
- Suppresseurs de résonances : https://www.musicradar.com/reviews/oeksound-soothe2 ,
  https://www.soundonsound.com/reviews/waves-curves-equator
- Filtres audio OBS et décalage : https://docs.obsproject.com/ ,
  https://www.github.com/norihiro/obs-async-audio-filter
