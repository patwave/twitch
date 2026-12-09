const tmi = require('tmi.js');
const { send } = require('../osc/client');
const allowedViewers = require('../data/allowedViewers');

/**
 * Connexion au chat Twitch via tmi.js.
 * - Tous les messages → /twitch/chat s username s message
 * - Commandes (prefix !) des followers uniquement → /twitch/command s username s command s args...
 */
function startChatClient(config) {
  const { channel, username, oauthToken, commandPrefix } = config.chat;

  if (!channel || !oauthToken) {
    console.warn('Chat désactivé : CHAT_CHANNEL et CHAT_OAUTH_TOKEN requis.');
    return null;
  }

  const login = username || channel;
  const prefix = (commandPrefix || '!').trim() || '!';

  const client = new tmi.Client({
    options: { debug: false },
    connection: { reconnect: true },
    identity: {
      username: login,
      password: oauthToken.startsWith('oauth:') ? oauthToken : `oauth:${oauthToken}`,
    },
    channels: [channel],
  });

  client.on('message', (_channel, tags, message, _self) => {
    const name = tags['display-name'] || tags.username || '?';
    const userId = tags['user-id'];

    send('/twitch/chat', name, message).catch((err) =>
      console.error('OSC chat send error:', err)
    );

    if (message.startsWith(prefix) && allowedViewers.isAllowed(userId)) {
      const rest = message.slice(prefix.length).trim();
      const firstSpace = rest.indexOf(' ');
      const command = firstSpace === -1 ? rest : rest.slice(0, firstSpace);
      const args = firstSpace === -1 ? '' : rest.slice(firstSpace + 1);
      send('/twitch/command', name, command, args).catch((err) =>
        console.error('OSC command send error:', err)
      );
    }
  });

  client
    .connect()
    .then(() => {
      console.log(`Chat connecté au canal #${channel}`);
    })
    .catch((err) => {
      console.error('Erreur connexion chat Twitch:', err.message);
    });

  return client;
}

module.exports = { startChatClient };
