// SPDX-License-Identifier: GPL-2.0-or-later
// Script de contenu, lancé dès le début du chargement (document_start) : essaie l'AudioWorklet ici ; sinon injecte le moteur dans la page.
(() => {
  const TAG = '[gentle-stream]';
  const processorUrl = browser.runtime.getURL('sound-guard-processor.js');
  const wasmUrl = browser.runtime.getURL('sound-guard.wasm');
  let inPage = false;

  browser.runtime.sendMessage({ type: 'status', badge: '…', color: '#666666', text: 'starting' }).catch(() => {});

  GentleStream.start(processorUrl, wasmUrl)
    .then(() => console.info(TAG, 'running in the content script'))
    .catch(e => {
      console.warn(TAG, 'AudioWorklet failed in the content script, trying the page:', e);
      inPage = true;
      const script = document.createElement('script');
      script.src = browser.runtime.getURL('engine.js');
      script.dataset.gentleProcessor = processorUrl;
      script.dataset.gentleWasm = wasmUrl;
      // au démarrage (document_start), la page peut encore être vide
      const inject = () => (document.head || document.documentElement).append(script);
      if (document.documentElement) inject();
      else document.addEventListener('readystatechange', inject, { once: true });
    });

  // le moteur injecté dans la page n'a pas accès à l'API de l'extension : son état passe par ici
  window.addEventListener('message', e => {
    if (e.source === window && e.data && e.data.gentleStreamStatus)
      browser.runtime.sendMessage({ type: 'status', ...e.data.gentleStreamStatus }).catch(() => {});
  });

  browser.runtime.onMessage.addListener(message => {
    if (message.type !== 'mode') return;
    if (inPage) window.postMessage({ gentleStreamMode: message.mode }, '*');
    else GentleStream.setMode(message.mode);
  });
})();
