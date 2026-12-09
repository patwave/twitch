const express = require('express');
const path = require('path');
const https = require('https');
const { verifySignature } = require('./twitch/verifySignature');
const { parseEvent } = require('./twitch/parseEvent');
const { sendAlert } = require('./osc/sendAlert');
const allowedViewers = require('./data/allowedViewers');

const OAUTH_SCOPES = 'chat:read+moderator:read:followers';

function oauthResultPage(success, token, errorMessage) {
  const back = '<p><a href="/" style="color:#9146ff;">← Retour à la page principale</a></p>';
  if (success && token) {
    const escaped = token.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    return `<!DOCTYPE html>
<html lang="fr">
<head><meta charset="utf-8"><title>Token renouvelé</title>
<style>body{font-family:system-ui,sans-serif;margin:1rem;max-width:560px;}
h1{font-size:1.2rem;color:#0d8050;} pre{background:#f5f5f5;padding:1rem;overflow:auto;word-break:break-all;}
button{background:#9146ff;color:#fff;border:none;padding:0.5rem 1rem;border-radius:6px;cursor:pointer;margin-top:0.5rem;}
button:hover{background:#772ce8;} .msg{color:#555;margin:1rem 0;}</style></head>
<body>
<h1>Token renouvelé</h1>
<p class="msg">Collez la valeur ci-dessous dans votre fichier <code>.env</code>, dans <code>CHAT_OAUTH_TOKEN=</code>, puis redémarrez l’app.</p>
<pre id="token">${escaped}</pre>
<button type="button" id="copy">Copier</button>
<p class="msg" id="copy-ok" style="display:none;color:#0d8050;">Copié dans le presse-papier.</p>
${back}
<script>
document.getElementById('copy').onclick = function() {
  navigator.clipboard.writeText(document.getElementById('token').textContent).then(function() {
    document.getElementById('copy-ok').style.display = 'block';
  });
};
</script>
</body></html>`;
  }
  return `<!DOCTYPE html>
<html lang="fr">
<head><meta charset="utf-8"><title>Erreur</title>
<style>body{font-family:system-ui,sans-serif;margin:1rem;max-width:560px;} .err{color:#c00;} a{color:#9146ff;}</style></head>
<body>
<h1 class="err">Erreur</h1>
<p class="err">${(errorMessage || 'Erreur inconnue').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')}</p>
${back}
</body></html>`;
}

function startServer(config) {
  const app = express();

  // EventSub : garder le corps brut pour la vérification de signature
  app.use(express.json({
    verify: (req, _res, buf) => { req.rawBody = buf; },
  }));

  app.get('/health', (req, res) => {
    res.json({ ok: true });
  });

  app.get('/api/followers', (_req, res) => {
    res.json(allowedViewers.getAll());
  });

  app.post('/api/refresh-followers', (req, res) => {
    allowedViewers.refreshFromHelix(config).then((r) => res.json(r)).catch((err) => {
      console.error('Refresh followers:', err);
      res.status(500).json({ error: err.message });
    });
  });

  app.get('/oauth/start', (_req, res) => {
    const { clientId, oauthRedirectUri } = config.twitch;
    if (!clientId || !oauthRedirectUri) {
      return res.status(500).send('TWITCH_CLIENT_ID et OAUTH_REDIRECT_URI requis dans .env');
    }
    const url = `https://id.twitch.tv/oauth2/authorize?client_id=${encodeURIComponent(clientId)}&redirect_uri=${encodeURIComponent(oauthRedirectUri)}&response_type=code&scope=${encodeURIComponent(OAUTH_SCOPES.replace(/\+/g, ' '))}&force_verify=true`;
    res.redirect(url);
  });

  app.get('/oauth/callback', (req, res) => {
    const { code, error: errParam, error_description } = req.query;
    if (errParam) {
      return res.send(oauthResultPage(false, null, error_description || errParam));
    }
    if (!code) {
      return res.send(oauthResultPage(false, null, 'Paramètre code manquant.'));
    }
    const { clientId, clientSecret, oauthRedirectUri } = config.twitch;
    if (!clientId || !clientSecret) {
      return res.send(oauthResultPage(false, null, 'TWITCH_CLIENT_ID ou TWITCH_CLIENT_SECRET manquant.'));
    }
    const body = new URLSearchParams({
      client_id: clientId,
      client_secret: clientSecret,
      code,
      grant_type: 'authorization_code',
      redirect_uri: oauthRedirectUri,
    }).toString();
    const opts = {
      hostname: 'id.twitch.tv',
      path: '/oauth2/token',
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded', 'Content-Length': Buffer.byteLength(body) },
    };
    const reqOAuth = https.request(opts, (resOAuth) => {
      let data = '';
      resOAuth.on('data', (chunk) => { data += chunk; });
      resOAuth.on('end', () => {
        try {
          const json = JSON.parse(data);
          if (json.error) {
            return res.send(oauthResultPage(false, null, json.message || json.error));
          }
          const token = json.access_token;
          res.send(oauthResultPage(true, token, null));
        } catch (e) {
          res.send(oauthResultPage(false, null, e.message));
        }
      });
    });
    reqOAuth.on('error', (e) => res.send(oauthResultPage(false, null, e.message)));
    reqOAuth.write(body);
    reqOAuth.end();
  });

  app.use(express.static(path.join(__dirname, 'public')));

  app.post('/webhooks/twitch', (req, res) => {
    const rawBody = req.rawBody ? req.rawBody.toString() : JSON.stringify(req.body);
    const signature = req.headers['twitch-eventsub-message-signature'];

    if (!config.twitch.webhookSecret || !verifySignature(config.twitch.webhookSecret, signature, rawBody)) {
      return res.status(403).send('Invalid signature');
    }

    const { message_type, subscription, challenge } = req.body;

    if (message_type === 'webhook_callback_verification') {
      return res.type('text/plain').send(challenge);
    }

    if (message_type === 'notification') {
      const event = parseEvent(subscription.type, req.body.event);
      if (event) {
        sendAlert(event);
        if (subscription.type === 'channel.follow') {
          allowedViewers.add(event.user_id, event.user_name);
        }
      }
    }

    res.status(204).send();
  });

  const port = config.server.port;
  return new Promise((resolve) => {
    app.listen(port, () => {
      console.log(`Serveur HTTP sur le port ${port}. Webhook: POST /webhooks/twitch`);
      resolve();
    });
  });
}

module.exports = { startServer };
