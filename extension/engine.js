// SPDX-License-Identifier: GPL-2.0-or-later
// Moteur de la sonde : branche chaque <video> et <audio> de la page sur l'AudioWorklet de test.
// Il tourne dans le script de contenu ; si l'AudioWorklet y échoue, content.js l'injecte dans la page,
// où il démarre seul (data-gentle-processor sur sa balise <script>) et reçoit la bascule par postMessage.
// Son état s'affiche en badge sur le bouton de l'extension (voir background.js), pas seulement en console.
var GentleStream = (() => {
  const TAG = '[gentle-stream]';
  const TEST_GAIN = Math.pow(10, -12 / 20);
  const handled = new WeakSet();
  const waiting = new WeakSet();
  const skipped = []; // { media, reason } : lecteurs laissés intacts par le garde-fou
  const nodes = []; // { node, media, lastSignal, level }
  let ctx = null;
  let enabled = true;
  let error = null;

  const dbfs = v => (v > 0 ? (20 * Math.log10(v)).toFixed(1) : '-inf');
  const inContentScript = typeof browser !== 'undefined' && browser.runtime;

  // envoie l'état au bouton : directement depuis le script de contenu, par content.js depuis la page
  function emit(state) {
    if (inContentScript) browser.runtime.sendMessage({ type: 'status', ...state }).catch(() => {});
    else window.postMessage({ gentleStreamStatus: state }, '*');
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
      const sound = now - n.lastSignal < 2500 ? `${n.level} dBFS` : 'silent';
      return `${tag} ${i + 1}: ${sound}${flags ? ` (${flags})` : ''}`;
    });
    const present = document.querySelectorAll('video, audio').length;
    emit({
      badge: enabled ? '-12' : 'off',
      color: receiving ? '#2e7d32' : '#b26a00',
      text: `test gain ${enabled ? '-12 dB' : 'off'} (click to toggle)\n`
        + `${nodes.length} attached, ${present} in the page\n` + lines.concat(left).join('\n'),
    });
  }

  function fail(message, e) {
    console.error(TAG, message, e);
    error = `${message} ${e}`;
    status();
  }

  async function start(processorUrl) {
    ctx = new AudioContext();
    try {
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
    try {
      const source = ctx.createMediaElementSource(video);
      const node = new AudioWorkletNode(ctx, 'gentle-gain', { outputChannelCount: [2] });
      node.parameters.get('gain').value = enabled ? TEST_GAIN : 1;
      const entry = { node, media: video, lastSignal: 0, level: null };
      node.port.onmessage = e => report(entry, e.data);
      source.connect(node).connect(ctx.destination);
      nodes.push(entry);
      console.info(TAG, 'attached to a', video.localName, 'element');
      status();
    } catch (e) {
      fail('cannot attach to the player:', e);
    }
  }

  function report(entry, m) {
    if (m.peakIn > 0) {
      entry.lastSignal = Date.now();
      entry.level = dbfs(m.rmsIn);
      console.info(TAG,
        `in rms ${dbfs(m.rmsIn)} peak ${dbfs(m.peakIn)} dBFS (${m.inputChannels} ch)`,
        `| out rms ${dbfs(m.rmsOut)} peak ${dbfs(m.peakOut)} dBFS`,
        `| test gain ${enabled ? '-12 dB' : 'off'}`);
    }
    status();
  }

  function toggle() {
    enabled = !enabled;
    for (const { node } of nodes) node.parameters.get('gain').value = enabled ? TEST_GAIN : 1;
    console.info(TAG, 'test gain', enabled ? '-12 dB' : 'off');
    status();
  }

  const self = document.currentScript;
  if (self && self.dataset.gentleProcessor) {
    start(self.dataset.gentleProcessor)
      .then(() => console.info(TAG, 'running in the page'))
      .catch(e => fail('AudioWorklet failed in the page too:', e));
    window.addEventListener('message', e => {
      if (e.source === window && e.data && e.data.gentleStream === 'toggle') toggle();
    });
  }

  return { start, toggle };
})();
