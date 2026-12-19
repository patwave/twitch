# Sensibilités au son : ce que disent les études, et ce qu'on peut en faire

Complément de `hyperacusis-study.md`, pour préparer des réglages de Sound Guard adaptés à chaque trouble
(plugin OBS et extension Firefox). Première collecte, du 2026-12-15 : les chiffres viennent des résumés et des
extraits des articles, pas encore de leur texte complet. Ce qui reste à vérifier est signalé.

Sound Guard ne soigne rien et ne remplace aucun suivi : il évite qu'un flux fasse mal ou fasse sursauter. Les
réglages proposés ici sont des points de départ tirés des études, que chacun ajuste.

## Une contrainte à garder en tête

Les seuils des études sont **absolus** (en dB HL ou dB SPL, mesurés au casque). Sound Guard, lui, ne connaît
pas le volume d'écoute : il travaille **relativement** au niveau habituel du flux, sur lequel le spectateur a
réglé son volume (`hyperacusis-study.md`, section 2). Un seuil d'inconfort plus bas se traduit donc ici par une
**marge plus étroite** au-dessus de ce niveau habituel : un plafond plus bas, des montées plus lentes. Cette
traduction est la nôtre, pas celle des études.

## Par trouble

### Hyperacousie (intensité)

- 381 patients, audiogrammes et seuils d'inconfort (LDL) de 0,125 à 8 kHz : LDL d'environ 85 dB HL en
  moyenne, plus bas que chez les normo-entendants **sur toutes les fréquences**, quel que soit l'audiogramme ; les auteurs y voient une cause
  centrale plutôt que périphérique (Sheldrake, Diehl et Schaette, 2015). Le LDL seul ne suffit pas à
  diagnostiquer l'hyperacousie.
- Conséquence : un **plafond large bande** relatif suffit pour cette forme ; ce n'est pas d'abord un problème
  de fréquences. C'est le réglage actuel (`balanced`).

### Hyperacousie douloureuse (noxacousie)

- Dans une enquête citée par une prépublication de 2024 (non relue par des pairs), 62,5 % des adultes
  hyperacousiques rapportent une douleur physique provoquée par le son ; ce groupe a souvent des poussées
  et tire moins de bénéfice de la thérapie sonore. Mécanismes proposés : surcharge de l'oreille moyenne
  (muscle tenseur du tympan, nerf trijumeau), ou gain central excessif après un traumatisme sonore.
- La perception de cette douleur fait partie des huit questions de recherche prioritaires d'une revue des
  lacunes.
- Conséquence : le réglage **le plus strict** : aucun pic, plafond bas, et compter la **dose** (l'exposition
  cumulée), déjà prévue dans l'étude (étape 3). C'est la forme pour laquelle un réglage trop permissif coûte
  le plus cher.

### Migraine (phonophobie)

- Entre les crises, seuil d'aversion au son d'environ 90 dB chez les migraineux, contre environ 106 dB chez
  les témoins ; pendant la crise, environ 76 dB (Ashkenazi et al., 2008, Cephalalgia). Soit une marge réduite
  d'environ 16 dB entre les crises, et d'environ 30 dB pendant.
- 55 migraineux et 49 témoins, 13 fréquences de 100 Hz à 12 kHz : seuil d'inconfort léger plus bas chez les
  migraineux à 12 fréquences sur 13, et plage confortable plus étroite (Mourgela, Vikelis et Reiss, 2023,
  Ear and Hearing).
- D'autres études concordent : seuils d'inconfort et de douleur plus bas entre les crises (Cephalalgia, 1998 ;
  Headache, 1997), seuils d'audition un peu plus bas, surtout en migraine chronique (Eur J Neurosci, 2021).
- Conséquence : deux réglages, **entre les crises** (plafond plus bas que `balanced`) et **en crise** (le plus
  bas de tous, montées très lentes), que le spectateur bascule lui-même.

### Autisme (tolérance réduite au son)

- Méta-analyse de 67 études : hyperacousie chez environ 41 % des personnes autistes au moment de l'étude, et
  environ 61 % sur la vie entière (mesures par entretien et questionnaire ; 27 % avec des mesures objectives,
  sur 8 études seulement). La prévalence augmente avec l'âge dans les études à l'ADI-R (Williams, Suzman et
  Woynaroski, 2021).
- Les sons les plus cités sont **forts, aigus, ou soudains et inattendus** (revues) ; les adultes autistes
  s'adapteraient moins aux sons forts que les témoins (étude de 2015, résumé seulement, à vérifier).
- Les études confondent souvent hyperacousie et misophonie ; le questionnaire MIST-A, conçu pour l'autisme,
  a une dimension « peur, panique ».
- Conséquence : limiteur de montée **strict** (le soudain), aigus atténués plus tôt, et la **prévisibilité**
  (prévenir avant un son fort) compte autant que l'atténuation.

### Sursaut et stress post-traumatique

- Méta-analyse (Pole, 2007) : effet modéré du stress post-traumatique sur le sursaut (d = 0,41 à 0,63 selon la
  mesure). Une revue plus récente trouve un sursaut de base plus fort (g ≈ 0,3) et une **habituation plus
  lente**.
- Le temps de montée module le sursaut : 100 participants, bruit blanc à 105 dB, temps de montée de 0 à
  240 ms (Lipp et Vila) ; chez l'adulte, la fenêtre critique irait au moins jusqu'à 30 ms (Berg, 1973).
  Les seuils précis restent à lire dans ces articles.
- Conséquence : c'est le cœur du **limiteur de montée** ; pour ce profil, une montée permise plus lente, et
  pas de relâchement rapide (l'habituation est lente). Les jeux (tirs, explosions) sont le cas typique.

### Misophonie

- Définition de consensus (Delphi, Swedo et al., 2022) : tolérance réduite à des sons **précis**, souvent
  produits par le corps d'une autre personne : mastication, bruits de bouche, déglutition, raclement de
  gorge, respiration, reniflement. Les déclencheurs ne se limitent pas aux sons de bouche (Hansen, Leber et
  Saygin, 2021).
- La réaction dépend de **l'identification** de la source (Savard et al., 2022). Masquer avec de la musique ne
  réduit pas la réaction physiologique (Savard et Coffey, à vérifier : la date de publication annoncée est
  incohérente).
- Conséquence : le niveau ne règle rien ici ; il faudrait **détecter** les sons déclencheurs (un streamer qui
  mange ou boit au micro est le cas typique) et les atténuer assez pour qu'ils ne soient plus reconnus. Rien
  ne dit encore qu'une atténuation suffit : c'est une question ouverte, et un chantier à part (détection).

### Acouphènes

- Musique « encochée » (sans la bande d'une demi-octave autour de la fréquence de l'acouphène), 2 heures par
  jour pendant 3 mois : la **sonie** de l'acouphène baisse, la détresse globale ne change pas nettement
  (essai randomisé en double aveugle, 100 participants, Stein et al., 2016 ; après Okamoto et al., 2010).
- C'est une **thérapie**, pas une protection : Sound Guard ne doit pas la promettre. Une encoche réglable
  pourrait être une option pour qui la pratique déjà avec un professionnel ; l'hyperacousie, fréquente chez
  les personnes acouphéniques, relève des autres profils.

## Pistes de profils (à discuter)

| Profil | Montées | Plafond | Aigus | En plus |
|---|---|---|---|---|
| Hyperacousie | comme `balanced` | comme `balanced` | comme `balanced` | |
| Douleur (noxacousie) | très lentes | bas | atténués tôt | dose cumulée |
| Migraine, entre les crises | lentes | plus bas | atténués | |
| Migraine, en crise | très lentes | le plus bas | atténués tôt | |
| Autisme | strictes | moyen | atténués tôt | prévenir avant un son fort |
| Sursaut, stress post-traumatique | les plus lentes | moyen | comme `balanced` | relâchement lent |
| Misophonie | — | — | — | détection des sons déclencheurs (à étudier) |

Les valeurs chiffrées de chaque profil restent à fixer : à partir des marges ci-dessus, puis à l'écoute, avec
des personnes concernées si possible.

## À vérifier dans les textes complets

- Ashkenazi et al. 2008 : conditions de mesure (casque, sons purs ou bruit), dispersion.
- Mourgela et al. 2023 : les valeurs par fréquence (une bande plus touchée que les autres ?).
- Lipp et Vila ; Berg 1973 : le temps de montée à partir duquel le sursaut diminue nettement.
- Savard et Coffey : la référence exacte et sa date.
- L'étude de 2015 sur l'adaptation aux sons forts chez les adultes autistes.

## Sources

- Sheldrake, Diehl, Schaette 2015, LDL dans l'hyperacousie : https://pmc.ncbi.nlm.nih.gov/articles/PMC4432660 ;
  modèle associé : https://www.frontiersin.org/journals/neurology/articles/10.3389/fneur.2015.00157/pdf
- Noxacousie : prépublication 2024 https://medrxiv.org/content/10.1101/2024.06.19.24309185v1.full ;
  Jahn, gain central https://pmc.ncbi.nlm.nih.gov/articles/PMC9448410 ; lacunes de la recherche
  https://pmc.ncbi.nlm.nih.gov/articles/PMC5928178 ; formes de l'hyperacousie (Tyler et al. 2014)
  https://pubs.asha.org/doi/abs/10.1044/2014_AJA-14-0010
- Migraine : Ashkenazi et al. 2008 https://pmc.ncbi.nlm.nih.gov/articles/PMC5011402 ; Mourgela et al. 2023
  https://www.ncbi.nlm.nih.gov/pmc/articles/PMC10426780/ ; Cephalalgia 1998 https://pubmed.ncbi.nlm.nih.gov/9673802/ ;
  Headache 1997 https://pubmed.ncbi.nlm.nih.gov/9329231/ ; Eur J Neurosci 2021 https://pubmed.ncbi.nlm.nih.gov/33305448/
- Autisme : Williams, Suzman, Woynaroski 2021 https://www.pubmed.gov/33577214/ ; revues
  https://pmc.ncbi.nlm.nih.gov/articles/PMC7855558 , https://pmc.ncbi.nlm.nih.gov/articles/PMC8544234 ,
  https://discovery.ucl.ac.uk/10205392/1/Poulsen%20et%20al%202024.pdf ; adaptation aux sons forts
  https://link.springer.com/10.1038/srep16157 ; MIST-A https://ir.vanderbilt.edu/items/a9e54a3e-61db-467b-b2cf-2eb0e9f8b977
- Sursaut : Pole et al. 2009 https://pmc.ncbi.nlm.nih.gov/articles/PMC2776729/table/T2 ; méta-analyse récente
  https://data.mendeley.com/datasets/b83szms9gd/1 ; temps de montée https://digibug.ugr.es/rdf/handle/10481/96899 ,
  https://www.taylorfrancis.com/books/9781317783299/chapters/10.4324/9781315807355-6
- Misophonie : Swedo et al. 2022 https://www.frontiersin.org/journals/neuroscience/articles/10.3389/fnins.2022.841816/pdf ;
  commentaire https://www.ncbi.nlm.nih.gov/pmc/articles/PMC9300890/ ; Savard et al. 2022
  https://www.ncbi.nlm.nih.gov/pmc/articles/PMC9179422/ ; masquage https://www.eurekalert.org/news-releases/1153979
- Acouphènes : Stein et al. 2016 https://pmc.ncbi.nlm.nih.gov/articles/PMC4797223 ; Okamoto et al. 2010
  https://pubmed.ncbi.nlm.nih.gov/20080545/
