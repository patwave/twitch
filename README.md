# twitch

Outils pour les lives Twitch : pont chat/alertes → Pure Data, plugins OBS, emotes du chat.

| Dossier | Contenu |
|---------|---------|
| [`osc/`](osc/) | Serveur F# : EventSub + chat Twitch → OSC vers Pure Data (alertes, commandes `!` des followers) |
| [`obs/face-props/`](obs/face-props/) | Accessoires qui suivent le visage, en source Navigateur OBS (MediaPipe) |
| [`obs/face-props-plugin/`](obs/face-props-plugin/) | Le même en filtre OBS natif (C++, YuNet + ONNX Runtime), Mac et Windows |
| [`emotes/`](emotes/) | Emotes du chat : sources (Git LFS) et exports aux tailles Twitch |

## Démarrage rapide

```bash
cd osc && cp .env.example .env && dotnet run      # pont Twitch → OSC
bash osc/scripts/start-live.sh                    # même chose + tunnel ngrok pour un live
```

Chaque dossier a son propre README.

## Plugin OBS : builds et releases

La CI (`.github/workflows/obs-plugin-*.yaml`) compile le plugin pour macOS et Windows à chaque push
qui touche `obs/face-props-plugin/`. Une release brouillon avec les installateurs se crée en poussant
un tag `face-props-plugin/X.Y.Z` :

```bash
git tag face-props-plugin/0.3.0 && git push origin face-props-plugin/0.3.0
```

Les releases 0.1.0 à 0.2.1 sont restées sur l'ancien dépôt
[patwave/obs-face-props-plugin](https://github.com/patwave/obs-face-props-plugin/releases).

## Licence

Le bot et le serveur de musique (`osc/`, `bank/`, `pd/`, `relay/`, `server/`) sont gratuits et réutilisables, même sur une chaîne qui gagne de l'argent.
Une condition : **aucun LLM ne lit le chat ni n'y répond**, et les versions modifiées gardent la même règle (texte complet : [`LICENSE`](LICENSE)).
Une partie du code a été écrite avec une IA ; la règle porte sur l'usage dans le chat. Les plugins OBS et l'extension ont leur propre licence.
La boîte à rythmes analogique ([`synths/`](synths/)) est sous licence MIT ([`synths/LICENSE`](synths/LICENSE)).
