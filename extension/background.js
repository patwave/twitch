// SPDX-License-Identifier: GPL-2.0-or-later
// Garde le dernier état signalé par chaque onglet : le bouton l'affiche en badge, le panneau (popup.html)
// le lit et le recopie. Enregistre aussi les captures (« Save the last 60 s ») dans Téléchargements/gentle-stream/.
const statuses = new Map();

// une capture : le son reçu, le son sorti du traitement (-out) et, à côté, l'état du moment et la commande d'analyse
async function saveCapture({ name, wav, wavOut, meta }) {
  const safe = String(name).replace(/[^A-Za-z0-9._-]/g, '_').slice(0, 80);
  const files = [
    [`${safe}.wav`, new Blob([wav], { type: 'audio/wav' })],
    [`${safe}-out.wav`, new Blob([wavOut], { type: 'audio/wav' })],
    [`${safe}.json`, new Blob([JSON.stringify(meta, null, 2)], { type: 'application/json' })],
  ];
  for (const [file, blob] of files) {
    const url = URL.createObjectURL(blob);
    try {
      await browser.downloads.download({ url, filename: `gentle-stream/${file}`, saveAs: false });
    } finally {
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    }
  }
}

browser.runtime.onMessage.addListener((message, sender) => {
  if (message.type === 'get-status') return Promise.resolve(statuses.get(message.tabId) || null);
  if (message.type === 'save-capture' && sender.tab) return saveCapture(message);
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
