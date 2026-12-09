const crypto = require('crypto');

/**
 * Vérifie la signature Twitch EventSub (HMAC SHA256).
 * Header attendu : Twitch-Eventsub-Message-Signature: sha256=<hex>
 */
function verifySignature(secret, signatureHeader, rawBody) {
  if (!secret || !signatureHeader) return false;

  const match = signatureHeader.match(/^sha256=([a-f0-9]+)$/i);
  if (!match) return false;

  const expected = crypto
    .createHmac('sha256', secret)
    .update(rawBody)
    .digest('hex');

  return crypto.timingSafeEqual(Buffer.from(match[1], 'hex'), Buffer.from(expected, 'hex'));
}

module.exports = { verifySignature };
