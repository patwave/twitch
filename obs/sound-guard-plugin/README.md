# Sound Guard — filtre OBS pour les personnes hyperacousiques

Filtre audio OBS qui atténue les passages difficiles d'un live musical (attaques brutales,
excursions de niveau, aigus agressifs) sans toucher au reste. Il est pensé pour un streamer qui joue
sa propre musique en direct : rien n'est connu d'avance, tout se décide sur le son entendu, avec 20 ms
d'anticipation. Étude préalable : [`../hyperacusis-study.md`](../hyperacusis-study.md).
Installation et usage pour les streamers : **[GUIDE.md](../GUIDE.md)** (en anglais, commun à Gentle Stream).

**Il réduit l'inconfort ; il ne promet aucune protection médicale.**

État : **phase 0**, c'est-à-dire le cœur de traitement et un outil d'analyse hors ligne. Le filtre OBS
viendra en phase 1, une fois les seuils réglés sur de vrais enregistrements.

## Outil d'analyse

Il passe un WAV dans le même code que le filtre et écrit, dans un dossier :

- `processed.wav` : le son traité, aligné sur l'original (la latence est retirée) ;
- `settings.json` : toutes les valeurs de réglage utilisées ;
- `report.txt` : le temps passé sous atténuation, détecteur par détecteur, et la liste des passages ;
- `events.csv` : les passages atténués, avec la réduction de chaque détecteur ;
- `timeline.csv` : un point toutes les 100 ms (sonie, référence, gains), pour tracer une courbe ;
- `clips/NNN-before.wav`, `NNN-after.wav`, `NNN-ab.wav` : des extraits avant / après autour de chaque
  passage, à faire écouter aux testeurs (`-ab` enchaîne les deux, séparés par 0,5 s de silence).

```sh
cmake -S tools -B build_tools -DCMAKE_BUILD_TYPE=Release && cmake --build build_tools
build_tools/sound-guard-test                                    # banc d'essai du cœur
build_tools/sound-guard-analyze synth demo.wav                  # WAV de démonstration, 46 s
build_tools/sound-guard-analyze demo.wav out --preset gentle    # ou --preset protect
build_tools/sound-guard-analyze capture.wav out --treatments jumps:3,restarts:2,loud:1 --reference -23.4   # réglages de l'extension
```

`--treatments` rejoue les types de traitement de l'extension, avec leurs crans de 0 à 3 (`src/sound-guard-treatments.cpp`) ; `--reference` part d'un niveau
habituel déjà appris, jugé fiable d'emblée : celui du `.json` d'une capture de l'extension.

Options : `--lookahead-ms`, `--event-threshold-db`, `--clip-pre-s`, `--clip-post-s`, `--max-clips`,
`--no-clips`. Sans argument, l'outil affiche son aide.

### Fichier de réglages

Tous les seuils se règlent dans un fichier JSON plat, le même que reprendra le filtre OBS :

```sh
build_tools/sound-guard-analyze settings mine.json --preset protect   # modèle avec toutes les valeurs
build_tools/sound-guard-analyze set.wav out --settings mine.json
```

Le fichier part du préréglage nommé par `"preset"`, puis chaque clé présente remplace la valeur : on peut
n'y garder que les clés changées. Une clé inconnue, un mauvais type ou une valeur hors bornes est refusé,
avec un message qui le nomme. Chaque analyse recopie dans `settings.json` toutes les valeurs utilisées. La
liste des clés, leurs bornes et leur aide sont dans `src/settings-io.cpp`.

Ce qu'il faut du streamer : quelques enregistrements de ses sets, en WAV, sans la voix si possible, et
variés (passages calmes, denses, les plus durs).

## Trois préréglages

| | doux (`gentle`) | équilibré (`balanced`) | protégé (`protect`) |
|---|---|---|---|
| montée permise au-dessus du plancher | 200 dB/s | 130 dB/s | 80 dB/s |
| saut de +20 dB étalé sur (mesuré) | 115 ms | 179 ms | 300 ms |
| plancher (sous la référence), tolérance | −10 LU, 3 dB | −14 LU, 2,5 dB | −18 LU, 2 dB |
| niveau tenu après une montée | 2 s, puis −10 dB/s | 3 s, puis −7 dB/s | 4 s, puis −5 dB/s |
| plafond relatif, taux, retour | +8 LU, 3 : 1, 3 dB/s | +6 LU, 3,5 : 1, 2 dB/s | +4 LU, 4 : 1, 1,5 dB/s |
| aigus : saillance au-dessus du rose, niveau de bande | +8 dB, −3 LU | +5,5 dB, −6 LU | +3 dB, −9 LU |
| aigus : taux, creux maximal | 3 : 1, 9 dB | 3,5 : 1, 12 dB | 4 : 1, 15 dB |

Le plafond et le critère de niveau des aigus n'agissent qu'après dix secondes de son mesuré : avant, le
niveau habituel n'est pas connu. Une pause ou un saut dans le lecteur ne fait pas oublier ce niveau, et
seule une coupure de plus d'une seconde remet le traitement à zéro (les horodatages d'une source VLC
varient de quelques centaines de ms ; une remise à zéro à chaque écart faisait baisser le son puis revenir).

Dans OBS, chaque préréglage a son raccourci clavier (Réglages → Raccourcis clavier, sous le nom du
filtre) : un Stream Deck le déclenche par l'action Raccourci d'Elgato, ou par Companion. En OSC :
`/obs/sound/preset` avec `gentle`, `balanced`, `protect`, `custom` (ou 0, 1, 2, 3).

Le quatrième, **personnalisé** (`custom`), garde les derniers réglages faits à la main : toucher un
curseur y fait passer, et le choisir (liste, raccourci, OSC) rappelle ces réglages.

Ces valeurs sont des points de départ, pas des réglages validés. Elles seront revues sur les enregistrements
du streamer et avec des personnes hyperacousiques.

## Alertes de sécurité de macOS et de Windows

Je ne perçois pas d'argent pour mes logiciels. Je ne finance donc pas les licences de signature de code
(Apple Developer Program, certificat de signature Windows), qui coûtent chaque année. C'est la seule raison
des alertes de sécurité du système : le logiciel n'est pas signé, il n'est pas dangereux pour autant.

Pour les passer :

- **macOS** : au premier lancement, macOS refuse d'ouvrir le programme (« développeur non identifié »).
  Cliquer sur **OK**, puis ouvrir **Réglages Système → Confidentialité et sécurité**, descendre jusqu'au
  message sur le programme bloqué et cliquer sur **Ouvrir quand même**, puis confirmer (mot de passe ou
  Touch ID). Pour un outil en ligne de commande, on peut aussi retirer la quarantaine dans le Terminal :
  `xattr -d com.apple.quarantine sound-guard-analyze`.
- **Windows** : si SmartScreen affiche « Windows a protégé votre ordinateur », cliquer sur
  **Informations complémentaires**, puis **Exécuter quand même**. Pour une archive `.zip`, avant de
  l'extraire : clic droit → **Propriétés** → cocher **Débloquer** → **OK**.

Le guide d'installation en anglais, pour les streamers, viendra avec le filtre OBS (phase 1).

## Sources

Les choix du code et les études ou normes qui les fondent :

| Choix dans le code | Source |
|---|---|
| Quatre formes d'hyperacousie (intensité, douleur, gêne, peur) : trois détecteurs, plus l'avertissement prévu en phase 2 | Tyler R. S. et al. (2014), « A review of hyperacusis and future directions: part I », *American Journal of Audiology* 23(4), doi:10.1044/2014_AJA-14-0010 ; revue clinique StatPearls : https://www.ncbi.nlm.nih.gov/books/NBK557713/ |
| Déclencheurs rapportés : sons soudains et forts, aigus, bruit large bande | https://pmc.ncbi.nlm.nih.gov/articles/PMC6122267 , https://pmc.ncbi.nlm.nih.gov/articles/PMC8642094 , https://pmc.ncbi.nlm.nih.gov/articles/PMC11001428/ |
| Limiteur de montée : un saut de 20 dB étiré sur 100 à 300 ms (200 et 80 dB/s) | Le sursaut dépend du temps de montée ; une montée de 100 à 200 ms l'évite en grande partie : https://pmc.ncbi.nlm.nih.gov/articles/PMC4393208 , https://www.taylorfrancis.com/books/9781317783299/chapters/10.4324/9781315807355-6 |
| Bandes surveillées de 2,5 à 7 kHz | Kumar S. et al. (2008), « Mapping unpleasantness of sounds to their auditory representation », *JASA* 124(6) : la gêne se concentre entre 2,5 et 5,5 kHz : https://pubmed.ncbi.nlm.nih.gov/19206807/ |
| Bandes à 10 et 14 kHz | Pas d'étude : mesure sur Ground Zero (2026-12-15), autant d'énergie par octave entre 8 et 20 kHz qu'entre 2 et 8 kHz, et des aigus jugés agressifs à l'écoute en mode protégé. Mêmes critères que les autres bandes. |
| EQ dynamique qui ne creuse une bande que lorsqu'elle dépasse | Principe des suppresseurs de résonances : https://www.musicradar.com/reviews/oeksound-soothe2 , https://www.soundonsound.com/reviews/waves-curves-equator |
| Pondération K, sonie momentanée sur 400 ms, unité LUFS | ITU-R BS.1770 : https://www.itu.int/rec/R-REC-BS.1770 ; EBU Tech 3341 : https://tech.ebu.ch/publications/tech3341 |
| Coefficients K recalculés pour toute fréquence d'échantillonnage | libebur128 : https://github.com/jiixyj/libebur128 |
| Filtres passe-bande et en cloche | RBJ, *Audio EQ Cookbook* : https://www.w3.org/TR/audio-eq-cookbook/ |
| Calcul du gain en dB, attaque et relâche | Giannoulis D., Massberg M., Reiss J. D. (2012), « Digital Dynamic Range Compressor Design — A Tutorial and Analysis », *JAES* 60(6) |
| Bruit rose des tests et de la démo | Filtre de Paul Kellet : https://www.firstpr.com.au/dsp/pink-noise/ |
| Retard du filtre à compenser par le décalage de synchronisation d'OBS | https://docs.obsproject.com/ , https://www.github.com/norihiro/obs-async-audio-filter |

Choix qui ne viennent pas d'une étude :

- **La référence glissante** (sonie médiane des 3 dernières minutes) découle d'une contrainte : chaque
  spectateur règle son volume, on ne connaît pas le niveau réel d'écoute, on agit donc sur les écarts.
- **La fenêtre de minimum suivie d'une moyenne** pour l'anticipation est notre construction ; sa garantie est
  démontrée dans `CLAUDE.md` et mesurée par le banc d'essai.
- **Les seuils des préréglages** sont choisis par défaut, en attendant les enregistrements et les testeurs.
