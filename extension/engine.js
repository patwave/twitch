// SPDX-License-Identifier: GPL-2.0-or-later
// Moteur : branche chaque <video> et <audio> de la page sur Sound Guard (AudioWorklet + WASM).
// Il tourne dans le script de contenu ; si l'AudioWorklet y échoue, content.js l'injecte dans la page,
// où il démarre seul (data-gentle-processor, data-gentle-wasm et data-gentle-config sur sa balise <script>) et reçoit
// les changements de réglage par postMessage. Les réglages sont gardés par content.js (browser.storage).
// Son état s'affiche en badge sur le bouton de l'extension (voir background.js), pas seulement en console.
var GentleStream = (() => {
  const TAG = '[gentle-stream]';
  // Types de traitement, dans l'ordre de sound_guard::Treatment (obs/sound-guard-plugin/src/sound-guard-treatments.hpp) :
  // le type i est coché si le bit i de mask l'est ; son cran (0 léger à 3 drastique) est dans les bits 2i et 2i+1 de levels.
  const TREATMENTS = ['jumps', 'restarts', 'loud', 'highs', 'tones', 'hits', 'ear'];
  const LEVELS = ['light', 'medium', 'strong', 'drastic'];
  // réglage par défaut : le préréglage Hyperacusis du panneau (sauts, passages forts, aigus et zone sensible, au cran
  // moyen) ; à garder identique à PRESETS.hyperacusis dans popup.js
  const DEFAULT_CONFIG = { on: true, mask: 0b1001101, levels: 0b01000001010001 };
  const handled = new WeakSet();
  const waiting = new WeakSet();
  const skipped = []; // { media, reason } : lecteurs laissés intacts par le garde-fou
  const nodes = []; // { node, media, lastSignal, level }
  let ctx = null;
  let wasm = null;
  let config = { ...DEFAULT_CONFIG };
  let error = null;
  let lastStatus = '';

  const dbfs = v => (v > 0 ? (20 * Math.log10(v)).toFixed(1) : '-inf');
  const inContentScript = typeof browser !== 'undefined' && browser.runtime;

  // envoie l'état au bouton et au panneau : directement depuis le script de contenu, par content.js depuis la page
  function emit(state) {
    const full = { learning: '', ...state };
    lastStatus = full.text; // recopié dans le .json des captures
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
    const learning = learningState(now);
    emit({
      badge: learning.badge || (config.on ? 'on' : 'off'),
      color: receiving && !learning.badge ? '#2e7d32' : '#b26a00',
      learning: learning.text,
      receiving,
      text: `Sound Guard: ${describe()}\n${learning.text ? `${learning.text}\n` : ''}`
        + `${nodes.length} attached, ${present} in the page\n` + lines.concat(left).join('\n'),
    });
  }

  // Apprentissage du niveau habituel, d'après le lecteur qui porte le son (le plus récent à en avoir reçu).
  // Badge : pourcentage en orange tant que la référence n'est pas fiable ; rien si le son passe intact.
  function learningState(now) {
    if (!config.on || config.mask === 0) return {};
    const n = nodes.filter(x => now - x.lastSignal < 2500 && x.learning)
      .sort((a, b) => b.lastSignal - a.lastSignal)[0];
    if (!n) return {};
    const { learnedSeconds, warmupSeconds, trusted, early, referenceLufs } = n.learning;
    if (trusted) return { text: `usual level learned: ${referenceLufs.toFixed(1)} LUFS` };
    const pct = Math.min(99, Math.floor((100 * learnedSeconds) / warmupSeconds));
    const what = early
      ? 'loud passages and harsh highs are already capped meanwhile'
      : 'loud passages and harsh highs wait for it';
    return {
      badge: `${pct}%`,
      text: `learning the usual level: ${Math.floor(learnedSeconds)} of ${warmupSeconds} s of sound; ${what}`,
    };
  }

  function fail(message, e) {
    console.error(TAG, message, e);
    error = `${message} ${e}`;
    status();
  }

  async function start(processorUrl, wasmUrl, saved) {
    setConfig(saved);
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
        processorOptions: { wasm: wasm.slice(0), mask: config.mask, levels: config.levels },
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
    if (!config.on) node.port.postMessage({ type: 'bypass' });
    const entry = { node, media: video, lastSignal: 0, summary: '', learning: null };
    // nouvelle vidéo dans le même lecteur (YouTube) : son niveau habituel est à réapprendre
    video.addEventListener('loadstart', () => relearn(entry));
    node.port.onmessage = e => (e.data.type === 'capture' ? saveCapture(e.data) : report(entry, e.data));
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
        + `, gain down to ${m.minGainDb.toFixed(1)} dB, highs cut down to ${m.minCutDb.toFixed(1)} dB`
        + (m.toneHz > 0 ? `, pure tone ${Math.round(m.toneHz)} Hz cut down to ${m.minToneCutDb.toFixed(1)} dB` : '')
        + (m.minEarCutDb < -0.05 ? `, 2-5 kHz cut down to ${m.minEarCutDb.toFixed(1)} dB` : '');
      console.info(TAG, describe(), '|', entry.summary, `| latency ${m.latencyMs.toFixed(1)} ms`);
    }
    entry.learning = m;
    status();
  }

  function relearn(entry) {
    entry.node.port.postMessage({ type: 'restart' });
    entry.learning = null;
    console.info(TAG, 'calibrating the usual level again');
  }

  // « Recalibrate now » : le spectateur recale le niveau habituel sur ce qui joue (le flux a changé)
  function restart() {
    for (const entry of nodes) relearn(entry);
    status();
  }

  // « Save the last 60 s » : le lecteur qui porte le son envoie son tampon (voir sound-guard-processor.js)
  function capture() {
    const entry = nodes.slice().sort((a, b) => b.lastSignal - a.lastSignal)[0];
    if (entry) entry.node.port.postMessage({ type: 'capture' });
  }

  // WAV flottant 32 bits stéréo, entrelacé : le format que lit l'outil d'analyse
  function wavFile(left, right, sampleRate) {
    const frames = left.length;
    const wav = new ArrayBuffer(44 + frames * 8);
    const v = new DataView(wav);
    const text = (o, s) => [...s].forEach((ch, i) => v.setUint8(o + i, ch.charCodeAt(0)));
    text(0, 'RIFF'); v.setUint32(4, 36 + frames * 8, true); text(8, 'WAVE');
    text(12, 'fmt '); v.setUint32(16, 16, true); v.setUint16(20, 3, true); v.setUint16(22, 2, true);
    v.setUint32(24, sampleRate, true); v.setUint32(28, sampleRate * 8, true);
    v.setUint16(32, 8, true); v.setUint16(34, 32, true);
    text(36, 'data'); v.setUint32(40, frames * 8, true);
    const samples = new Float32Array(wav, 44);
    for (let i = 0; i < frames; i++) {
      samples[2 * i] = left[i];
      samples[2 * i + 1] = right[i];
    }
    return wav;
  }

  // Deux WAV : <nom>.wav, ce que Sound Guard a reçu (à rejouer avec l'outil d'analyse) ; <nom>-out.wav, ce qui
  // est sorti du traitement. À côté, l'état du moment en JSON, avec la ligne d'état du panneau.
  function saveCapture(m) {
    const [inL, inR, outL, outR] = m.channels;
    const frames = inL.length;
    const wav = wavFile(inL, inR, m.sampleRate);
    const wavOut = wavFile(outL, outR, m.sampleRate);
    const stamp = new Date().toISOString().replace(/[-:]/g, '').replace('T', '-').slice(0, 15);
    const name = `${location.hostname.replace(/^www\./, '')}-${stamp}`;
    const reference = m.trusted ? ` --reference ${m.referenceLufs.toFixed(1)}` : '';
    const meta = {
      url: location.href,
      soundGuard: config.on ? treatmentsText() : 'off',
      seconds: +(frames / m.sampleRate).toFixed(1),
      sampleRate: m.sampleRate,
      referenceLufs: +m.referenceLufs.toFixed(1),
      referenceTrusted: m.trusted,
      learnedSeconds: +m.learnedSeconds.toFixed(1),
      soundUntouched: m.bypass,
      status: lastStatus,
      analyze: `sound-guard-analyze ${name}.wav ${name} --treatments ${treatmentsText(config.on ? config : DEFAULT_CONFIG)}${reference}`,
    };
    const message = { name, wav, wavOut, meta };
    if (inContentScript) browser.runtime.sendMessage({ type: 'save-capture', ...message }).catch(e => fail('cannot save the capture:', e));
    else window.postMessage({ gentleStreamCapture: message }, '*', [wav, wavOut]);
    console.info(TAG, 'capture', name, meta.seconds, 's');
  }

  // réglages du panneau : { on, mask, levels } (voir TREATMENTS) ; une valeur absente ou abîmée donne le défaut
  function setConfig(c) {
    config = c && typeof c === 'object' && Number.isInteger(c.mask) && Number.isInteger(c.levels)
      ? { on: c.on !== false, mask: c.mask & 0x7f, levels: c.levels & 0x3fff }
      : { ...DEFAULT_CONFIG };
    for (const { node } of nodes)
      node.port.postMessage(config.on ? { type: 'configure', mask: config.mask, levels: config.levels } : { type: 'bypass' });
    console.info(TAG, 'settings', describe());
    if (ctx) status();
  }

  // « jumps:2,loud:2,highs:2 » : la forme qu'attend l'option --treatments de l'outil d'analyse
  function treatmentsText(c = config) {
    return TREATMENTS.map((t, i) => ((c.mask >> i) & 1 ? `${t}:${(c.levels >> (2 * i)) & 3}` : null))
      .filter(Boolean).join(',') || 'none';
  }

  function describe() {
    if (!config.on) return 'off';
    const list = TREATMENTS.map((t, i) => ((config.mask >> i) & 1 ? `${t} ${LEVELS[(config.levels >> (2 * i)) & 3]}` : null))
      .filter(Boolean);
    return list.length ? list.join(', ') : 'nothing checked';
  }

  const self = document.currentScript;
  if (self && self.dataset.gentleProcessor) {
    let saved = null;
    try { saved = JSON.parse(self.dataset.gentleConfig || 'null'); } catch (e) { /* réglage par défaut */ }
    start(self.dataset.gentleProcessor, self.dataset.gentleWasm, saved)
      .then(() => console.info(TAG, 'running in the page'))
      .catch(e => fail('AudioWorklet failed in the page too:', e));
    window.addEventListener('message', e => {
      if (e.source !== window || !e.data) return;
      if ('gentleStreamConfig' in e.data) setConfig(e.data.gentleStreamConfig);
      if (e.data.gentleStreamRestart) restart();
      if (e.data.gentleStreamCaptureRequest) capture();
    });
  }

  return { start, setConfig, restart, capture };
})();
