const { Client } = require('node-osc');
const config = require('../config');

let client = null;

function getClient() {
  if (!client) {
    client = new Client(config.osc.host, config.osc.port);
  }
  return client;
}

function send(address, ...args) {
  return new Promise((resolve, reject) => {
    getClient().send(address, ...args, (err) => {
      if (err) reject(err);
      else resolve();
    });
  });
}

module.exports = { getClient, send };
