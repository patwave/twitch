const https = require('https');

const TWITCH_API = 'api.twitch.tv';

function normalizeToken(token) {
  return token && token.startsWith('oauth:') ? token.slice(6) : token;
}

/**
 * Récupère l'ID du broadcaster à partir du login.
 */
function getBroadcasterId(clientId, accessToken, login) {
  const token = normalizeToken(accessToken);
  return new Promise((resolve, reject) => {
    const path = `/helix/users?login=${encodeURIComponent(login)}`;
    const opts = {
      hostname: TWITCH_API,
      path,
      method: 'GET',
      headers: {
        'Client-Id': clientId,
        Authorization: `Bearer ${token}`,
      },
    };
    const req = https.request(opts, (res) => {
      let data = '';
      res.on('data', (chunk) => { data += chunk; });
      res.on('end', () => {
        try {
          const json = JSON.parse(data);
          if (json.error || res.statusCode >= 400) {
            reject(new Error(json.message || json.error || `HTTP ${res.statusCode}`));
            return;
          }
          const user = json.data?.[0];
          if (user) resolve(user.id);
          else reject(new Error('Broadcaster not found'));
        } catch (e) {
          reject(e);
        }
      });
    });
    req.on('error', reject);
    req.end();
  });
}

/**
 * Récupère tous les followers d'un broadcaster (pagination).
 * Scope requis : moderator:read:followers
 */
function getAllFollowers(clientId, accessToken, broadcasterId) {
  const token = normalizeToken(accessToken);
  const list = [];

  function fetchPage(cursor) {
    const q = new URLSearchParams({ broadcaster_id: broadcasterId, first: '100' });
    if (cursor) q.set('after', cursor);
    const path = `/helix/channels/followers?${q}`;
    return new Promise((resolve, reject) => {
      const opts = {
        hostname: TWITCH_API,
        path,
        method: 'GET',
        headers: {
          'Client-Id': clientId,
          Authorization: `Bearer ${token}`,
        },
      };
      const req = https.request(opts, (res) => {
        let data = '';
        res.on('data', (chunk) => { data += chunk; });
        res.on('end', () => {
          try {
            const json = JSON.parse(data);
            if (json.error || res.statusCode >= 400) {
              const msg = json.message || json.error || `HTTP ${res.statusCode}`;
              reject(new Error(msg));
              return;
            }
            const items = json.data || [];
            items.forEach((f) => list.push({ user_id: f.user_id, user_name: f.user_name || f.user_login }));
            const next = json.pagination?.cursor;
            if (next) resolve(fetchPage(next));
            else resolve(list);
          } catch (e) {
            reject(e);
          }
        });
      });
      req.on('error', reject);
      req.end();
    });
  }

  return fetchPage();
}

module.exports = { getBroadcasterId, getAllFollowers };
