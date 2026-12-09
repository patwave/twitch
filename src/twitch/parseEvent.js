/**
 * Transforme le payload EventSub (req.body.event + subscription.type)
 * en un objet normalisé pour sendAlert.
 */
function parseEvent(subscriptionType, event) {
  if (!event) return null;

  const base = {
    type: subscriptionType,
    id: event.id || event.broadcaster_user_id,
  };

  switch (subscriptionType) {
    case 'channel.follow':
      return {
        ...base,
        user_name: event.user_name || event.user_login,
        user_id: event.user_id,
      };
    case 'channel.subscribe':
    case 'channel.subscription.message':
      return {
        ...base,
        user_name: event.user_name || event.user_login,
        user_id: event.user_id,
        tier: event.tier,
        message: event.message?.text,
      };
    case 'channel.cheer':
      return {
        ...base,
        user_name: event.user_name || event.user_login,
        bits: event.bits,
        message: event.message,
      };
    case 'channel.raid':
      return {
        ...base,
        from_broadcaster_user_name: event.from_broadcaster_user_name,
        viewers: event.viewers,
      };
    default:
      return { ...base, raw: event };
  }
}

module.exports = { parseEvent };
