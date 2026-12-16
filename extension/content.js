// SPDX-License-Identifier: GPL-2.0-or-later
// Script de contenu, lancé dès le début du chargement (document_start) : essaie l'AudioWorklet ici ; sinon injecte le moteur dans la page.
// Les réglages sont gardés dans browser.storage.local (clé « soundGuard » : { on, mask, levels }, voir engine.js) :
// les mêmes pour tous les onglets, appliqués à tous dès qu'ils changent (le panneau les écrit, chaque onglet les suit
// par storage.onChanged).
(async () => {
  const TAG = '[gentle-stream]';
  const processorUrl = browser.runtime.getURL('sound-guard-processor.js');
  const wasmUrl = browser.runtime.getURL('sound-guard.wasm');
  let inPage = false;
  let captureAsked = 0;

  // Extension rechargée sans recharger l'onglet : l'ancien moteur reste branché sur le lecteur (un lecteur branché
  // ne se débranche plus) et garde son profil, sans plus écouter le panneau. Firefox lance en plus ce nouveau
  // script dans la page : il n'agirait pas sur le son entendu et le panneau afficherait son état à lui. On s'arrête
  // donc, et le badge demande de recharger l'onglet. La marque est sur le document, que les scripts partagent.
  const root = document.documentElement;
  if (root && root.dataset.gentleStream) {
    browser.runtime.sendMessage({
      type: 'status', badge: '↻', color: '#b26a00', learning: '',
      text: 'Gentle Stream was reloaded: reload this tab, the sound still goes through the previous version',
    }).catch(() => {});
    return;
  }
  const mark = () => { if (document.documentElement) document.documentElement.dataset.gentleStream = 'running'; };
  if (root) mark();
  else document.addEventListener('readystatechange', mark, { once: true });

  browser.runtime.sendMessage({ type: 'status', badge: '…', color: '#666666', text: 'starting' }).catch(() => {});

  const { soundGuard = null } = await browser.storage.local.get('soundGuard').catch(() => ({}));

  GentleStream.start(processorUrl, wasmUrl, soundGuard)
    .then(() => console.info(TAG, 'running in the content script'))
    .catch(e => {
      console.warn(TAG, 'AudioWorklet failed in the content script, trying the page:', e);
      inPage = true;
      const script = document.createElement('script');
      script.src = browser.runtime.getURL('engine.js');
      script.dataset.gentleProcessor = processorUrl;
      script.dataset.gentleWasm = wasmUrl;
      script.dataset.gentleConfig = JSON.stringify(soundGuard);
      // au démarrage (document_start), la page peut encore être vide
      const inject = () => (document.head || document.documentElement).append(script);
      if (document.documentElement) inject();
      else document.addEventListener('readystatechange', inject, { once: true });
    });

  // le moteur injecté dans la page n'a pas accès à l'API de l'extension : son état passe par ici
  window.addEventListener('message', e => {
    if (e.source === window && e.data && e.data.gentleStreamStatus)
      browser.runtime.sendMessage({ type: 'status', ...e.data.gentleStreamStatus }).catch(() => {});
    // seulement en réponse à une demande du panneau : la page peut aussi poster ce message
    if (e.source === window && e.data && e.data.gentleStreamCapture && Date.now() - captureAsked < 10000) {
      captureAsked = 0;
      browser.runtime.sendMessage({ type: 'save-capture', ...e.data.gentleStreamCapture }).catch(() => {});
    }
  });

  browser.storage.onChanged.addListener((changes, area) => {
    if (area !== 'local') return;
    if (changes.soundGuard) {
      const config = changes.soundGuard.newValue;
      // objet de l'extension recopié côté page (Firefox), comme les options de l'AudioWorklet
      if (inPage) window.postMessage({ gentleStreamConfig: typeof cloneInto === 'function' ? cloneInto(config, window) : config }, '*');
      else GentleStream.setConfig(config);
    }
  });

  // « Recalibrate now » et « Save the last 60 s » dans le panneau : pour l'onglet courant seulement
  browser.runtime.onMessage.addListener(message => {
    if (message.type === 'restart') {
      if (inPage) window.postMessage({ gentleStreamRestart: true }, '*');
      else GentleStream.restart();
    } else if (message.type === 'capture') {
      captureAsked = Date.now();
      if (inPage) window.postMessage({ gentleStreamCaptureRequest: true }, '*');
      else GentleStream.capture();
    }
  });
})();
