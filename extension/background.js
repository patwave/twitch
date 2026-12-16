// SPDX-License-Identifier: GPL-2.0-or-later
// Garde le dernier état signalé par chaque onglet : le bouton l'affiche en badge, le panneau (popup.html)
// le lit et le recopie.
const statuses = new Map();

browser.runtime.onMessage.addListener((message, sender) => {
  if (message.type === 'get-status') return Promise.resolve(statuses.get(message.tabId) || null);
  if (message.type !== 'status' || !sender.tab) return;
  const tabId = sender.tab.id;
  statuses.set(tabId, message);
  browser.browserAction.setBadgeText({ tabId, text: message.badge });
  browser.browserAction.setBadgeBackgroundColor({ tabId, color: message.color });
});

// une nouvelle page dans l'onglet efface l'état : il ne reste que ce que la page suivante signale
browser.tabs.onUpdated.addListener((tabId, change) => {
  if (change.status !== 'loading' || !change.url) return;
  statuses.delete(tabId);
  browser.browserAction.setBadgeText({ tabId, text: '' });
});

browser.tabs.onRemoved.addListener(tabId => statuses.delete(tabId));
