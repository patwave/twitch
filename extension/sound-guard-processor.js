// SPDX-License-Identifier: GPL-2.0-or-later
// Processeur de l'AudioWorklet : le cœur de Sound Guard, compilé en WASM (wasm/sound-guard-wasm.cpp).
// Le moteur lui passe les octets du WASM (un AudioWorklet ne peut pas les charger lui-même) ; chaque lecteur
// branché a sa propre instance. Une fois par seconde, il envoie les niveaux et ce que Sound Guard a fait.
class SoundGuardProcessor extends AudioWorkletProcessor {
  constructor(options) {
    super();
    const { wasm, mask, levels } = options.processorOptions; // types de traitement : voir TREATMENTS dans engine.js
    const instance = new WebAssembly.Instance(new WebAssembly.Module(wasm), {
      env: { emscripten_notify_memory_growth: () => {} },
    });
    this.api = instance.exports;
    this.api._initialize();
    this.latencyFrames = this.api.sg_create(sampleRate, mask | 0, levels | 0);
    this.maxFrames = this.api.sg_max_frames();
    this.bypass = false;
    this.volume = 1; // volume du lecteur, déjà appliqué par Firefox au son reçu
    this.memory = null;
    // les 60 dernières secondes, pour « Save the last 60 s » : canaux 0-1, ce que Sound Guard reçoit (à rejouer hors
    // ligne avec l'outil d'analyse) ; 2-3, ce qui sort du traitement (pour vérifier qu'il agit sur ce qu'on entend).
    // Les deux sans le volume du lecteur, à la même échelle.
    this.ring = [0, 1, 2, 3].map(() => new Float32Array(Math.round(60 * sampleRate)));
    this.ringPos = 0;
    this.ringFilled = 0;
    this.reset();
    this.port.onmessage = e => {
      const m = e.data;
      if (m.type === 'configure') { this.api.sg_configure(m.mask | 0, m.levels | 0); this.bypass = false; }
      else if (m.type === 'restart') this.api.sg_restart();
      else if (m.type === 'bypass') this.bypass = true;
      else if (m.type === 'volume') this.volume = m.value;
      else if (m.type === 'capture') this.sendCapture();
    };
  }

  // copie du tampon circulaire dans l'ordre du temps, envoyée au moteur avec l'état du moment
  sendCapture() {
    const n = this.ringFilled;
    const size = this.ring[0].length;
    const start = (this.ringPos - n + size) % size;
    const channels = this.ring.map(r => {
      const out = new Float32Array(n);
      const first = Math.min(n, size - start);
      out.set(r.subarray(start, start + first), 0);
      out.set(r.subarray(0, n - first), first);
      return out;
    });
    this.port.postMessage({
      type: 'capture',
      channels,
      sampleRate,
      referenceLufs: this.api.sg_reference_lufs(),
      trusted: this.api.sg_trusted() === 1,
      learnedSeconds: this.api.sg_learned_seconds(),
      bypass: this.bypass,
    }, channels.map(c => c.buffer));
  }

  record(input, output, v) {
    const size = this.ring[0].length;
    const length = input[0].length;
    for (let c = 0; c < 4; c++) {
      const x = c < 2 ? input[c] || input[0] : output[c - 2] || output[0];
      const r = this.ring[c];
      for (let i = 0, p = this.ringPos; i < length; i++) {
        r[p] = x[i] / v;
        if (++p === size) p = 0;
      }
    }
    this.ringPos = (this.ringPos + length) % size;
    this.ringFilled = Math.min(size, this.ringFilled + length);
  }

  // vues sur les tampons du WASM, refaites si sa mémoire a grandi (l'ancienne est alors détachée)
  buffers() {
    if (this.memory !== this.api.memory.buffer) {
      this.memory = this.api.memory.buffer;
      this.views = [0, 1].map(c => new Float32Array(this.memory, this.api.sg_buffer(c), this.maxFrames));
    }
    return this.views;
  }

  reset() {
    this.frames = 0;
    this.sumIn = 0;
    this.sumOut = 0;
    this.peakIn = 0;
    this.peakOut = 0;
  }

  measure(x, y) {
    for (let i = 0; i < x.length; i++) {
      this.sumIn += x[i] * x[i];
      this.sumOut += y[i] * y[i];
      const a = Math.abs(x[i]);
      const b = Math.abs(y[i]);
      if (a > this.peakIn) this.peakIn = a;
      if (b > this.peakOut) this.peakOut = b;
    }
  }

  process(inputs, outputs) {
    const input = inputs[0];
    const output = outputs[0];
    const length = output[0].length;
    if (input.length === 0) {
      for (const y of output) y.fill(0);
    } else if (this.bypass) {
      for (let c = 0; c < output.length; c++) output[c].set(input[c] || input[0]);
    } else {
      const views = this.buffers();
      // une entrée mono alimente les deux canaux du cœur
      // Firefox applique le volume du lecteur avant Web Audio (mesuré) : Sound Guard reçoit le son à son
      // niveau d'origine (÷ volume), et le volume est réappliqué après (× volume). Sans ça, sa référence
      // et ses seuils dépendraient du curseur de volume.
      const v = this.volume > 0.001 ? this.volume : 1;
      for (let c = 0; c < 2; c++) {
        const x = input[c] || input[0];
        const buf = views[c];
        for (let i = 0; i < length; i++) buf[i] = x[i] / v;
      }
      this.api.sg_process(length);
      for (let c = 0; c < output.length; c++) {
        const y = output[c];
        const buf = views[c];
        for (let i = 0; i < length; i++) y[i] = buf[i] * v;
      }
    }
    if (input.length > 0) this.record(input, output, this.volume > 0.001 ? this.volume : 1);
    for (let c = 0; c < output.length; c++) this.measure(input[c] || input[0] || output[c], output[c]);
    this.frames += length;
    if (this.frames >= sampleRate) {
      const count = this.frames * output.length;
      this.port.postMessage({
        type: 'report',
        // in : ce qu'on entendrait sans l'extension ; out : ce qu'on entend
        rmsIn: Math.sqrt(this.sumIn / count),
        volume: this.volume,
        rmsOut: Math.sqrt(this.sumOut / count),
        peakIn: this.peakIn,
        peakOut: this.peakOut,
        referenceLufs: this.api.sg_reference_lufs(),
        momentaryLufs: this.api.sg_momentary_lufs(),
        minGainDb: this.api.sg_min_gain_db(),
        minCutDb: this.api.sg_min_cut_db(),
        minToneCutDb: this.api.sg_min_tone_cut_db(),
        toneHz: this.api.sg_tone_hz(),
        minEarCutDb: this.api.sg_min_ear_cut_db(),
        latencyMs: (1000 * this.latencyFrames) / sampleRate,
        // apprentissage du niveau habituel
        learnedSeconds: this.api.sg_learned_seconds(),
        warmupSeconds: this.api.sg_warmup_seconds(),
        trusted: this.api.sg_trusted() === 1,
        early: this.api.sg_protects_while_learning() === 1,
      });
      this.api.sg_reset_report();
      this.reset();
    }
    return true;
  }
}

registerProcessor('sound-guard', SoundGuardProcessor);
