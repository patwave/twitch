const { getBroadcasterId, getAllFollowers } = require('../twitch/helix');

/** Map user_id -> { user_name, addedAt } */
const store = new Map();

function add(userId, userName) {
  if (!userId) return;
  store.set(String(userId), {
    user_name: userName || '?',
    added_at: new Date().toISOString(),
  });
}

function remove(userId) {
  store.delete(String(userId));
}

function isAllowed(userId) {
  return userId ? store.has(String(userId)) : false;
}

function getAll() {
  return Array.from(store.entries()).map(([user_id, v]) => ({
    user_id,
    user_name: v.user_name,
    added_at: v.added_at,
  }));
}

/**
 * Charge la liste depuis l'API Helix (followers du canal).
 * Utilise CHAT_OAUTH_TOKEN et CHAT_CHANNEL (scope moderator:read:followers).
 */
async function refreshFromHelix(config) {
  const { clientId } = config.twitch;
  const { channel, oauthToken } = config.chat;

  if (!clientId || !channel || !oauthToken) {
    console.warn('Impossible de rafraîchir les followers : clientId, CHAT_CHANNEL et CHAT_OAUTH_TOKEN requis.');
    return { count: 0 };
  }

  const broadcasterId = await getBroadcasterId(clientId, oauthToken, channel);
  const followers = await getAllFollowers(clientId, oauthToken, broadcasterId);

  store.clear();
  followers.forEach((f) => add(f.user_id, f.user_name));

  console.log(`Viewers autorisés (followers) : ${store.size} chargés.`);
  return { count: store.size };
}

module.exports = {
  add,
  remove,
  isAllowed,
  getAll,
  refreshFromHelix,
};
