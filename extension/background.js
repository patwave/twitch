// SPDX-License-Identifier: GPL-2.0-or-later
// Le bouton de la barre d'outils bascule le gain de test dans l'onglet courant,
// et affiche l'état de la sonde de cet onglet (badge et infobulle).
browser.browserAction.onClicked.addListener(tab => {
  browser.tabs.sendMessage(tab.id, { type: 'toggle' }).catch(() => {});
});

browser.runtime.onMessage.addListener((message, sender) => {
  if (message.type !== 'status' || !sender.tab) return;
  const tabId = sender.tab.id;
  browser.browserAction.setBadgeText({ tabId, text: message.badge });
  browser.browserAction.setBadgeBackgroundColor({ tabId, color: message.color });
  browser.browserAction.setTitle({ tabId, title: `Gentle Stream: ${message.text}` });
});

// une nouvelle page dans l'onglet efface l'état : il ne reste que ce que la sonde de cette page signale
browser.tabs.onUpdated.addListener((tabId, change) => {
  if (change.status !== 'loading' || !change.url) return;
  browser.browserAction.setBadgeText({ tabId, text: '' });
  browser.browserAction.setTitle({ tabId, title: 'Gentle Stream: not active on this page' });
});
