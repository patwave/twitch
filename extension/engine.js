// SPDX-License-Identifier: GPL-2.0-or-later
// Moteur : branche chaque <video> et <audio> de la page sur Sound Guard (AudioWorklet + WASM).
// Il tourne dans le script de contenu ; si l'AudioWorklet y échoue, content.js l'injecte dans la page,
// où il démarre seul (data-gentle-processor et data-gentle-wasm sur sa balise <script>) et reçoit le changement de mode par postMessage.
// Son état s'affiche en badge sur le bouton de l'extension (voir background.js), pas seulement en console.
var GentleStream = (() => {
  const TAG = '[gentle-stream]';
  // modes du bouton, dans l'ordre où un clic les fait défiler ; preset = numéro du préréglage dans le WASM
  const MODES = [
    { name: 'balanced', badge: 'bal', preset: 1 },
    { name: 'protect', badge: 'prot', preset: 2 },
    { name: 'gentle', badge: 'gent', preset: 0 },
    { name: 'off', badge: 'off', preset: null },
  ];
  const handled = new WeakSet();
  const waiting = new WeakSet();
  const skipped = []; // { media, reason } : lecteurs laissés intacts par le garde-fou
  const nodes = []; // { node, media, lastSignal, level }
  let ctx = null;
  let wasm = null;
  let mode = 0;
  let error = null;

  const dbfs = v => (v > 0 ? (20 * Math.log10(v)).toFixed(1) : '-inf');
  const inContentScript = typeof browser !== 'undefined' && browser.runtime;

  // envoie l'état au bouton et au panneau (le mode courant en plus) : directement depuis le script de contenu, par content.js depuis la page
  function emit(state) {
    const full = { ...state, mode: MODES[mode].name };
    if (inContentScript) browser.runtime.sendMessage({ type: 'status', ...full }).catch(() => {});
    else window.postMessage({ gentleStreamStatus: full }, '*');
  }

  function status() {
    if (error) return emit({ badge: 'ERR', color: '#c62828', text: error });
    const left = skipped.filter(s => s.media.isConnected)
      .map(s => `${s.media.localName} left untouched (${s.reason})`);
    if (!ctx || nodes.length === 0) {
      if (left.length) return emit({ badge: 'skip', color: '#666666', text: left.join('\n') });
      return emit({ badge: '…', color: '#666666', text: 'waiting for a player' });
    }
    if (ctx.state !== 'running')
      return emit({ badge: '!', color: '#b26a00', text: 'click in the page: Firefox keeps the sound paused until then' });
    const now = Date.now();
    const receiving = nodes.some(n => now - n.lastSignal < 2500);
    // une ligne par élément branché encore dans la page : on voit lequel porte vraiment le son
    const lines = nodes.filter(n => n.media.isConnected || now - n.lastSignal < 2500).map((n, i) => {
      const tag = n.media.localName;
      const flags = [n.media.isConnected ? '' : 'detached', n.media.paused ? 'paused' : '',
        n.media.muted ? 'muted' : ''].filter(Boolean).join(', ');
      const sound = now - n.lastSignal < 2500 ? n.summary : 'silent';
      // le volume du lecteur à côté du niveau reçu : on voit si le son qui arrive à Sound Guard le suit
      const volume = `player volume ${Math.round(n.media.volume * 100)}%`;
      return `${tag} ${i + 1}: ${volume}, ${sound}${flags ? ` (${flags})` : ''}`;
    });
    const present = document.querySelectorAll('video, audio').length;
    emit({
      badge: MODES[mode].badge,
      color: receiving ? '#2e7d32' : '#b26a00',
      text: `Sound Guard: ${MODES[mode].name}\n`
        + `${nodes.length} attached, ${present} in the page\n` + lines.concat(left).join('\n'),
    });
  }

  function fail(message, e) {
    console.error(TAG, message, e);
    error = `${message} ${e}`;
    status();
  }

  async function start(processorUrl, wasmUrl) {
    ctx = new AudioContext();
    try {
      wasm = await (await fetch(wasmUrl)).arrayBuffer();
      await ctx.audioWorklet.addModule(processorUrl);
    } catch (e) {
      ctx.close();
      ctx = null;
      throw e;
    }
    ctx.onstatechange = () => { console.info(TAG, 'audio context', ctx.state); status(); };
    // sans geste de l'utilisateur, le contexte peut rester suspendu : le son du lecteur est alors coupé
    const resume = () => { if (ctx.state !== 'running') ctx.resume(); };
    for (const type of ['pointerdown', 'keydown']) window.addEventListener(type, resume, true);
    console.info(TAG, 'audio context', ctx.state, ctx.sampleRate, 'Hz');
    scan();
    // on observe le document lui-même, pas sa racine : un lecteur qui réécrit la page (par exemple Alternate Player)
    // en remplace la racine, et la sonde démarre avant qu'elle existe (document_start)
    new MutationObserver(scan).observe(document, { childList: true, subtree: true });
    status();
  }

  // les <audio> aussi : certains lecteurs (Alternate Player ?) séparent le son de l'image
  function scan() {
    for (const video of document.querySelectorAll('video, audio')) attach(video);
  }

  // Garde-fou : un lecteur branché sur Web Audio ne se débranche plus, et une source d'une autre origine
  // sans CORS, ou protégée (DRM), y donnerait du silence : le son serait perdu. On ne branche donc que les
  // flux construits par la page elle-même (blob: de Media Source, comme Twitch et YouTube) ou de même origine.
  function safety(media) {
    if (media.mediaKeys) return 'protected';
    if (media.srcObject) return 'safe';
    const src = media.currentSrc || media.src;
    if (!src) return 'unknown';
    const url = new URL(src, location.href);
    if (url.protocol === 'blob:' || url.origin === location.origin) return 'safe';
    return 'cross-origin';
  }

  function attach(video) {
    if (handled.has(video)) return;
    const verdict = safety(video);
    if (verdict === 'unknown') {
      // pas encore de source : on décide quand le chargement commence
      if (!waiting.has(video)) {
        waiting.add(video);
        video.addEventListener('loadstart', () => attach(video));
      }
      return;
    }
    handled.add(video);
    if (verdict !== 'safe') {
      skipped.push({ media: video, reason: verdict });
      console.info(TAG, 'left a', video.localName, 'element untouched:', verdict);
      status();
      return;
    }
    // Le traitement d'abord : s'il ne peut pas être créé, le lecteur n'est pas touché et garde son son.
    // (Brancher le lecteur puis échouer le laisserait muet : un lecteur branché ne se débranche plus.)
    let node;
    try {
      const options = {
        outputChannelCount: [2],
        processorOptions: { wasm: wasm.slice(0), preset: MODES[mode].preset ?? 1 },
      };
      // Firefox : un objet du script de contenu doit être recopié côté page pour passer à l'AudioWorklet
      node = new AudioWorkletNode(ctx, 'sound-guard',
        typeof cloneInto === 'function' ? cloneInto(options, window) : options);
    } catch (e) {
      fail('cannot start Sound Guard, player left untouched:', e);
      return;
    }
    let source;
    try {
      source = ctx.createMediaElementSource(video);
    } catch (e) {
      fail('cannot attach to the player:', e);
      return;
    }
    // si le traitement s'arrête (erreur dans l'AudioWorklet), le son passe directement, sans traitement
    // le processeur compense le volume du lecteur : il doit le connaître et suivre ses changements
    const sendVolume = () => node.port.postMessage({ type: 'volume', value: video.volume });
    sendVolume();
    video.addEventListener('volumechange', sendVolume);
    node.onprocessorerror = e => {
      source.disconnect();
      source.connect(ctx.destination);
      fail('Sound Guard stopped, sound passes untouched:', e.message || 'processor error');
    };
    if (MODES[mode].preset === null) node.port.postMessage({ type: 'bypass' });
    const entry = { node, media: video, lastSignal: 0, summary: '' };
    node.port.onmessage = e => report(entry, e.data);
    source.connect(node).connect(ctx.destination);
    nodes.push(entry);
    console.info(TAG, 'attached to a', video.localName, 'element');
    status();
  }

  function report(entry, m) {
    if (m.peakIn > 0) {
      entry.lastSignal = Date.now();
      // ce que Sound Guard a fait pendant la dernière seconde
      const seen = m.volume > 0.001 ? m.rmsIn / m.volume : m.rmsIn;
      entry.summary = `without extension ${dbfs(m.rmsIn)} dBFS, with ${dbfs(m.rmsOut)} dBFS`
        + `, Sound Guard sees ${dbfs(seen)} dBFS`
        + `, reference ${m.referenceLufs.toFixed(1)} LUFS`
        + `, gain down to ${m.minGainDb.toFixed(1)} dB, highs cut down to ${m.minCutDb.toFixed(1)} dB`;
      console.info(TAG, MODES[mode].name, '|', entry.summary, `| latency ${m.latencyMs.toFixed(1)} ms`);
    }
    status();
  }

  // choix du mode dans le panneau, par son nom (balanced, protect, gentle, off)
  function setMode(name) {
    const i = MODES.findIndex(m => m.name === name);
    if (i < 0) return;
    mode = i;
    const { preset } = MODES[mode];
    for (const { node } of nodes)
      node.port.postMessage(preset === null ? { type: 'bypass' } : { type: 'preset', preset });
    console.info(TAG, 'mode', MODES[mode].name);
    status();
  }

  const self = document.currentScript;
  if (self && self.dataset.gentleProcessor) {
    start(self.dataset.gentleProcessor, self.dataset.gentleWasm)
      .then(() => console.info(TAG, 'running in the page'))
      .catch(e => fail('AudioWorklet failed in the page too:', e));
    window.addEventListener('message', e => {
      if (e.source === window && e.data && e.data.gentleStreamMode) setMode(e.data.gentleStreamMode);
    });
  }

  return { start, setMode };
})();
