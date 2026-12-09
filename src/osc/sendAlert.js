const { send } = require('./client');

/**
 * Envoie un événement normalisé vers Pure Data en OSC.
 * Adresses utilisées (à brancher dans Pd) :
 *   /twitch/follow   s user_name
 *   /twitch/sub      s user_name s tier
 *   /twitch/bits     s user_name i bits
 *   /twitch/raid     s from_broadcaster i viewers
 *   /twitch/event    s type ...
 */
function sendAlert(event) {
  const { type, user_name, from_broadcaster_user_name, bits, viewers, tier } = event;
  const name = user_name || from_broadcaster_user_name || '';

  const map = {
    'channel.follow': () => send('/twitch/follow', name),
    'channel.subscribe': () => send('/twitch/sub', name, tier || '1000'),
    'channel.subscription.message': () => send('/twitch/sub', name, tier || '1000'),
    'channel.cheer': () => send('/twitch/bits', name, bits),
    'channel.raid': () => send('/twitch/raid', name, viewers),
  };

  const fn = map[type];
  if (fn) {
    fn().catch((err) => console.error('OSC send error:', err));
  } else {
    send('/twitch/event', type, JSON.stringify(event)).catch((err) =>
      console.error('OSC send error:', err)
    );
  }
}

module.exports = { sendAlert };
