# Twitch → OSC (Pure Data)

Serveur F# (.NET 10, ASP.NET Core) qui reçoit EventSub + chat Twitch et envoie tout en OSC vers Pure Data.

---

## Démarrage rapide

```bash
cp .env.example .env   # remplir les variables ci-dessous
dotnet run
```

Pour un live (serveur + tunnel ngrok, URL du webhook affichée) :

```bash
bash scripts/start-live.sh
```

- **EventSub** : exposer l'app en HTTPS (ngrok, etc.) et configurer les abonnements EventSub (URL webhook = `https://ton-tunnel/webhooks/twitch`, secret = `TWITCH_WEBHOOK_SECRET`).
- **Page locale** : `http://localhost:3000` → liste des followers, rafraîchir la liste, renouveler le token.

---

## Créer l'application sur dev.twitch.tv

1. Aller sur **[dev.twitch.tv/console](https://dev.twitch.tv/console)** et se connecter.
2. **Applications** → **Create Application** (ou **Register your application**).
3. Renseigner :
   - **Name** : un nom sans le mot « Twitch » (ex. `stream2osc`, `osc-trashooters`). Twitch refuse les noms contenant la marque.
   - **OAuth Redirect URL(s)** : l'URL de callback, ex. `http://localhost:3000/oauth/callback` (à reprendre dans `OAUTH_REDIRECT_URI` du `.env`). Si tu utilises ngrok pour la page, mettre la même URL ngrok + `/oauth/callback`.
   - **Category** : « Other » convient.
   - **Client type** : choisir **Confidential** (pas Public), sinon pas de Client Secret.
4. Accepter les conditions (case à cocher) puis **Create**.
5. **Double authentification (2FA)** : Twitch l'exige pour créer ou gérer des applications. L'activer dans les paramètres du compte si ce n'est pas déjà fait.
6. Une fois l'app créée :
   - **Client ID** : visible sur la fiche de l'app → à mettre dans `TWITCH_CLIENT_ID`.
   - **Client Secret** : cliquer sur **Manage** (ou **New secret**) à côté de « Client secret », valider en 2FA si demandé, copier la valeur une seule fois → à mettre dans `TWITCH_CLIENT_SECRET`.

Ensuite : configurer les abonnements EventSub (webhook) et, pour le chat + followers, générer un token OAuth avec les scopes nécessaires (ou utiliser le bouton « Renouveler le token » sur la page locale).

---

## Exposer l'app avec ngrok

Twitch EventSub envoie les webhooks sur une URL **publique en HTTPS**. Ngrok crée un tunnel : une URL publique pointe vers ton serveur local (ex. `http://localhost:3000`).

1. **Compte** : s'inscrire sur [ngrok.com](https://ngrok.com) (offre gratuite suffit).
2. **Authtoken** : dans le dashboard, récupérer ton authtoken puis l'installer une fois :
   ```bash
   ngrok config add-authtoken TON_TOKEN
   ```
3. **Lancer le tunnel** : avec l'app déjà démarrée (`dotnet run`) sur le port 3000 (ou `PORT`) :
   ```bash
   ngrok http 3000
   ```
4. Ngrok affiche une URL du type `https://xxxx-xx-xx-xx.ngrok-free.app`. C'est l'URL de base à utiliser pour Twitch :
   - **Webhook EventSub** : `https://xxxx-xx-xx-xx.ngrok-free.app/webhooks/twitch` (à mettre dans la config de chaque abonnement EventSub).
   - **OAuth** (optionnel) : si tu veux renouveler le token via la page en passant par ngrok, mettre dans la console Twitch et dans `OAUTH_REDIRECT_URI` : `https://xxxx-xx-xx-xx.ngrok-free.app/oauth/callback`.
5. **Note** : en gratuit, ngrok affiche parfois une page « Visit Site » avant d'atteindre ton app. Les serveurs Twitch qui envoient les webhooks peuvent recevoir cette page au lieu du JSON. Si les événements EventSub n'arrivent pas, essayer un autre tunnel (ex. [localtunnel](https://github.com/localtunnel/localtunnel) : `npx localtunnel --port 3000`) ou un plan ngrok qui supprime cette page.

En résumé : `dotnet run` dans un terminal (ou `bash scripts/start-live.sh` qui fait les deux), `ngrok http 3000` dans un autre, puis utiliser l'URL HTTPS ngrok pour les webhooks (et éventuellement OAuth).

---

## Variables d'environnement (.env)

| Variable | Rôle |
|----------|------|
| `TWITCH_CLIENT_ID` | Console Twitch → ton application |
| `TWITCH_CLIENT_SECRET` | Idem (client confidentiel) |
| `TWITCH_WEBHOOK_SECRET` | Tu le génères (ex. `openssl rand -hex 32`), même valeur dans l'abonnement EventSub |
| `PORT` | Port HTTP (défaut 3000) |
| `OSC_HOST` | Où Pd écoute (défaut 127.0.0.1) |
| `OSC_PORT` | Port OSC (défaut 9000) |
| `CHAT_ENABLED` | `true` pour activer le chat |
| `CHAT_CHANNEL` | Nom du canal (sans #) |
| `CHAT_USERNAME` | Optionnel (sinon = canal) |
| `CHAT_OAUTH_TOKEN` | Token OAuth (scopes `chat:read` + `moderator:read:followers`) |
| `CHAT_COMMAND_PREFIX` | Préfixe des commandes (défaut `!`) |
| `OAUTH_REDIRECT_URI` | URL de callback pour « Renouveler le token » (ex. `http://localhost:3000/oauth/callback`), à déclarer dans la console Twitch |

---

## Réception dans Pure Data

L'app envoie en **UDP** vers `OSC_HOST:OSC_PORT` (défaut **127.0.0.1:9000**). Dans Pd : ouvrir une réception OSC sur ce port (ex. `[oscparse]` / `[udpreceive 9000]` selon ton setup).

### Adresses OSC envoyées

| Adresse | Arguments (types) | Quand |
|---------|-------------------|------|
| `/twitch/follow` | `s` user_name | Nouveau follower (EventSub) |
| `/twitch/sub` | `s` user_name `s` tier | Abonnement (EventSub) |
| `/twitch/bits` | `s` user_name `i` bits | Cheer / bits (EventSub) |
| `/twitch/raid` | `s` from_broadcaster `i` viewers | Raid (EventSub) |
| `/twitch/event` | `s` type `s` JSON (payload `event` brut) | Autre événement EventSub |
| `/twitch/chat` | `s` username `s` message | Chaque message du chat |
| `/twitch/command` | `s` username `s` command `s` args | Message du chat commençant par `!` **et** auteur dans la liste des followers |

- **Types** : `s` = string, `i` = integer.
- **Commandes** : un viewer envoie `!bass 80` → Pd reçoit `/twitch/command` avec username, `bass`, `80`. Seuls les **followers** déclenchent `/twitch/command`.

### Résumé pour le patch Pd

- Écouter le port **9000** (ou `OSC_PORT`).
- Routes utiles : `/twitch/follow`, `/twitch/sub`, `/twitch/bits`, `/twitch/raid`, `/twitch/chat`, `/twitch/command`.
- Chaque route a 1 à 3 arguments (strings et/ou int selon le tableau ci-dessus).

---

## Structure du projet

```
twitch/
├── TwitchOsc.fsproj
├── src/
│   ├── Config.fs          # .env + variables d'environnement
│   ├── Osc.fs             # encodage OSC (s, i) + envoi UDP
│   ├── Signature.fs       # vérif HMAC EventSub
│   ├── Events.fs          # EventSub → événement typé → adresse OSC
│   ├── Helix.fs           # API Helix (broadcaster, followers)
│   ├── Followers.fs       # liste followers (viewers autorisés)
│   ├── Chat.fs            # chat IRC (TLS) → OSC
│   ├── OAuth.fs           # « Renouveler le token »
│   └── Program.fs         # serveur HTTP, routes
├── wwwroot/               # UI (index.html)
├── scripts/start-live.sh  # serveur + ngrok
└── pd/                    # tes patches
```

---

## Reprise plus tard

1. `bash scripts/start-live.sh` (ou `dotnet run` + ngrok) pour EventSub.
2. Ouvrir `http://localhost:3000` pour followers + renouveler le token si expiré.
3. Dans Pd : réception OSC sur le port configuré (`OSC_PORT`), brancher les adresses ci-dessus.
