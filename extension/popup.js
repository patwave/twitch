// SPDX-License-Identifier: GPL-2.0-or-later
// Panneau : lit l'état de l'onglet courant (gardé par background.js) une fois par seconde, et envoie le
// mode choisi à l'onglet.
(async () => {
  const [tab] = await browser.tabs.query({ active: true, currentWindow: true });
  const modes = document.getElementById('modes');
  const statusBox = document.getElementById('status');
  const copied = document.getElementById('copied');

  async function refresh() {
    const s = await browser.runtime.sendMessage({ type: 'get-status', tabId: tab.id });
    if (!s) return;
    statusBox.textContent = s.text;
    modes.disabled = false;
    const current = modes.querySelector(`input[value="${s.mode}"]`);
    if (current && !current.checked) current.checked = true;
  }

  modes.addEventListener('change', e => {
    browser.tabs.sendMessage(tab.id, { type: 'mode', mode: e.target.value }).catch(() => {});
  });

  document.getElementById('copy').addEventListener('click', async () => {
    await navigator.clipboard.writeText(`${tab.url}\n${statusBox.textContent}`);
    copied.textContent = 'Copied.';
  });

  await refresh();
  setInterval(refresh, 1000);
})();
