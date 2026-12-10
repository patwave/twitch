# pd — patchs Pure Data

Pd 0.55-1, avec ELSE (objets appelés en `else/…`). Aucun chemin en dur dans un patch : les fichiers
arrivent par message, les ressources par le chemin de recherche de Pd.

## ecoute.pd — lecteur d'écoute de la banque

`open` ouvre un MIDI par la boîte de dialogue, `1` lance, `pause` / `continue` / `stop`, vitesse en %,
cases pour couper une piste (1 solo, 2 violon I, 3 violon II, 4 alto, 5 basse pour les Quatre
Saisons), forcer un programme sur un canal (ex. 45 = pizzicato), `panic`. Volume et DSP sur
`[else/out~]`.

La soundfont `FluidR3_GM.sf2` est cherchée dans le chemin de recherche de Pd : ajouter le dossier
`soundfonts/` de la banque dans Préférences → Chemins.
