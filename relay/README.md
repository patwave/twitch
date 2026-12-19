# Relais SRT → Twitch

Étape 1 du stream depuis le téléphone : OBS envoie en SRT à un serveur, qui pousse vers Twitch.
Si la connexion du téléphone tombe, le serveur bascule sur une boucle vidéo et Twitch continue de
recevoir un flux sans coupure ; au retour de la connexion, le direct reprend tout seul.

```
OBS (partage de connexion) ──SRT, chiffré──► relais ──RTMP──► Twitch
                                              │
                                  boucle vidéo si rien
                                  ne vient depuis 2 s
```

- **SRT** plutôt que RTMP sur le lien fragile : il retransmet les paquets perdus dans une fenêtre de
  latence (2 s par défaut) et survit aux trous de réseau courts.
- **Bascule** : `fallbacksrc` (gst-plugins-rs). Il relance seul l'écoute SRT et repasse sur le direct
  quand un émetteur se reconnecte. Le son de la boucle est repris aussi (sans boucle : noir et silence).
- **Réencodage sur le serveur** (x264 + AAC) : Twitch reçoit toujours les mêmes paramètres et des
  horodatages continus, quelle que soit la source. Coût : environ un cœur et demi pour du 720p30.
- **Image Docker sur Ubuntu 26.04** : premier LTS qui empaquette `fallbacksrc`. La même image tourne
  sur le Mac (arm64) et sur les serveurs Ampere d'Oracle (arm64).

## Fichiers

| Fichier | Rôle |
|---|---|
| `relay.sh` | pipeline GStreamer, relancé s'il s'arrête ; tout se règle par variables d'environnement |
| `Dockerfile`, `compose.yaml` | l'image et le service |
| `.env.example` | modèle de `.env` (clé de stream, phrase SRT) ; `.env` n'est jamais commité |
| `loop/loop.mp4` | boucle de secours, à fournir (hors dépôt) |
| `test/local-test.sh` | essai complet sur le Mac, sans Twitch |

## Essai local

Il faut Docker Desktop et le `ffmpeg` de Homebrew.

```bash
./test/local-test.sh
```

Un `ffmpeg` sur le Mac joue le serveur RTMP de Twitch et enregistre ce qu'il reçoit. Un conteneur
imite OBS (mire, 440 Hz), puis on lui coupe le réseau sans prévenir, comme une coupure du partage de
connexion ; 15 s plus tard, un nouvel émetteur se connecte. La boucle de test est une balle sur
fond noir à 880 Hz. Le script affiche les trous d'horodatage du flux reçu (il ne doit pas y en avoir)
et quelle source on entend toutes les 2 s, et laisse une image par phase dans `test/out/`.

Résultat mesuré le 2026-12-19 : aucun trou d'horodatage, ni image ni son, sur 48 s avec une coupure
et une reconnexion ; les quatre phases ont la bonne source. À la coupure, l'image se fige environ
3 s (délai de bascule de 2 s + latence de l'entrée), puis la boucle apparaît ; son son arrive 2 à 3 s
plus tard, et le mélangeur comble l'attente par du silence.

## Déploiement sur Oracle Cloud (offre gratuite)

### 1. Compte et serveur (à la main, dans la console Oracle)

1. Créer le compte « Always Free ». Une carte bancaire est demandée pour vérifier l'identité ; rien
   n'est débité tant qu'on ne passe pas le compte en paiement à l'usage (ne jamais cliquer *Upgrade*).
   **La région d'origine est définitive** : Paris (`eu-paris-1`) ou Marseille (`eu-marseille-1`).
2. Créer une instance : *Compute > Instances > Create instance*.
   - Image : celle proposée par défaut, **Oracle Linux 9**, convient (utilisateur `opc`) ; le relais
     tourne dans Docker, le système de l'hôte importe peu.
   - Shape : choisir **VM.Standard.A1.Flex** (série Ampere, arm64) **avant** de toucher à l'image ;
     4 OCPU et 24 Go, le maximum gratuit, avec l'étiquette *Always Free-eligible*. La forme par défaut
     (E2.1.Micro, x86) est trop petite pour réencoder et refuse les images ARM.
   - Réseau : *Create new public subnet*. L'option d'adresse publique peut rester grisée dans ce
     formulaire : l'ajouter après la création (point 3).
   - *Paste public keys* : sa clé SSH publique (`pbcopy < ~/.ssh/id_ed25519.pub`).
   - Si la console répond *Out of capacity*, réessayer plus tard, ou avec 2 OCPU et 12 Go.
3. Adresse publique, une fois l'instance créée : page de l'instance > *Networking* > la VNIC >
   *IP administration* > ⋯ *Edit* sur l'adresse privée > **Ephemeral public IP**.
4. Ouvrir le port SRT dans le réseau Oracle : *Networking > Virtual cloud networks > (le VCN) >
   Security Lists > Default* (ou la liste du sous-réseau) → *Add Ingress Rules* : source `0.0.0.0/0`,
   protocole **UDP**, port de destination **9000**. La phrase SRT empêche quiconque d'autre d'envoyer.

### 2. Préparer le serveur

Le système a son propre pare-feu (`firewalld`) qui ne laisse passer que SSH, en plus de la règle du
réseau Oracle : il faut ouvrir le port aux deux endroits. Puis Docker, depuis le dépôt de Docker.

```bash
ssh opc@<ip>
```

```bash
sudo firewall-cmd --permanent --add-port=9000/udp && sudo firewall-cmd --reload
```

```bash
sudo dnf -y install dnf-plugins-core && sudo dnf config-manager --add-repo https://download.docker.com/linux/rhel/docker-ce.repo && sudo dnf -y install docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin && sudo systemctl enable --now docker && sudo usermod -aG docker opc
```

Se déconnecter et se reconnecter pour que le groupe `docker` soit pris en compte.

### 3. Envoyer et lancer le relais

Depuis le Mac, à la racine du dépôt (`COPYFILE_DISABLE` évite les fichiers `._*` de macOS) :

```bash
COPYFILE_DISABLE=1 tar --exclude test/out --exclude .env -czf - -C relay . | ssh opc@<ip> 'mkdir -p relay && tar -xzf - -C relay'
```

Sur le serveur : copier `.env.example` en `.env`, y mettre la clé de stream Twitch et une phrase
SRT (10 à 79 lettres ou chiffres), déposer la boucle dans `relay/loop/loop.mp4`, puis :

```bash
cd relay && docker compose up -d --build && docker compose logs -f
```

**Dès que le relais tourne, la chaîne est en direct** (sur la boucle). L'arrêter après le stream :

```bash
cd relay && docker compose down
```

L'arrêt et le démarrage automatiques viendront à l'étape 2 (`stream-up.fsx` / `stream-down.fsx`).

### 4. OBS

*Paramètres > Stream* : service **Personnalisé**, serveur :

```
srt://<ip>:9000?mode=caller&passphrase=<phrase>&latency=2000000
```

Clé de stream vide. Dans l'URL d'OBS, `latency` est en **microsecondes** (2 s ici) ; côté relais,
`SRT_LATENCY_MS` est en millisecondes. Réglages vidéo conseillés : 720p30, 2000 à 2500 kbps,
image clé toutes les 2 s.

### 5. Le test qui compte

Lancer un stream de test, le regarder sur Twitch depuis un autre appareil, puis couper le partage de
connexion du téléphone pendant 20 s et le rétablir. Attendu : la boucle apparaît environ 3 s après la
coupure, Twitch ne passe jamais hors ligne, et OBS se reconnecte seul (il retente de lui-même ; sinon,
cocher la reconnexion automatique dans *Paramètres > Avancé*).

## Réglages

Variables de `.env` (valeurs par défaut entre parenthèses) :

| Variable | Rôle |
|---|---|
| `RTMP_URL` | `rtmp://live.twitch.tv/app/<clé>` (obligatoire) |
| `SRT_PASSPHRASE` | phrase de chiffrement SRT, la même dans OBS (obligatoire) |
| `SRT_PORT` | port UDP d'écoute (9000) |
| `SRT_LATENCY_MS` | fenêtre de retransmission SRT (2000) ; à monter si l'image saute sur un réseau mauvais |
| `WIDTH`, `HEIGHT`, `FPS` | format envoyé à Twitch (1280, 720, 30) |
| `VIDEO_KBPS`, `AUDIO_KBPS` | débits envoyés à Twitch (2500, 160) |
| `FALLBACK_TIMEOUT_MS` | silence de l'entrée avant la bascule sur la boucle (2000) |
| `RESTART_TIMEOUT_MS` | délai sans image décodée avant de relancer l'écoute SRT (10000) ; plus court, il coupe une connexion avant sa première image clé (OBS en intervalle automatique en espace 8 à 10 s) |
| `MUX_LATENCY_MS` | marge des mélangeurs (3000) : les données arrivent en retard à la bascule ; sans marge, elles sont jetées. Retarde d'autant l'image sur Twitch |

## Points à surveiller

- **Ne pas laisser tourner le relais** hors des streams : il diffuse la boucle en continu.
- Oracle peut récupérer une instance gratuite restée **inactive** (processeur sous 20 % pendant 7 jours) ;
  sans gravité ici, l'étape 2 créera et détruira le serveur à chaque stream.
- Trafic sortant : ~1,2 Go par heure de stream à 2,7 Mbit/s, loin des 10 To mensuels gratuits.
