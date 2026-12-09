require('dotenv').config();

module.exports = {
  twitch: {
    clientId: process.env.TWITCH_CLIENT_ID || '',
    clientSecret: process.env.TWITCH_CLIENT_SECRET || '',
    webhookSecret: process.env.TWITCH_WEBHOOK_SECRET || '',
    oauthRedirectUri: process.env.OAUTH_REDIRECT_URI || 'http://localhost:3000/oauth/callback',
  },
  server: {
    port: parseInt(process.env.PORT, 10) || 3000,
  },
  osc: {
    host: process.env.OSC_HOST || '127.0.0.1',
    port: parseInt(process.env.OSC_PORT, 10) || 9000,
  },
  chat: {
    enabled: process.env.CHAT_ENABLED === 'true',
    channel: (process.env.CHAT_CHANNEL || '').toLowerCase().replace(/^#/, ''),
    username: process.env.CHAT_USERNAME || '',
    oauthToken: process.env.CHAT_OAUTH_TOKEN || '',
    commandPrefix: process.env.CHAT_COMMAND_PREFIX || '!',
  },
};
