const config = require('./src/config');
const { startServer } = require('./src/server');
const { startChatClient } = require('./src/chat/client');
const allowedViewers = require('./src/data/allowedViewers');

startServer(config)
  .then(async () => {
    if (config.chat.enabled) {
      try {
        await allowedViewers.refreshFromHelix(config);
      } catch (err) {
        console.warn('Chargement initial des followers:', err.message);
      }
      startChatClient(config);
    }
  })
  .catch((err) => {
    console.error(err);
    process.exit(1);
  });
