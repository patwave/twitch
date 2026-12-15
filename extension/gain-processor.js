// SPDX-License-Identifier: GPL-2.0-or-later
// Processeur de test : gain fixe et mesure des niveaux (une fois par seconde), pour vérifier que
// l'AudioWorklet reçoit bien le son du lecteur. Sera remplacé par le cœur de Sound Guard compilé en WASM.
class GentleGainProcessor extends AudioWorkletProcessor {
  static get parameterDescriptors() {
    return [{ name: 'gain', defaultValue: 1, minValue: 0, maxValue: 4, automationRate: 'k-rate' }];
  }

  constructor() {
    super();
    this.reset();
  }

  reset() {
    this.frames = 0;
    this.channels = 0;
    this.sumIn = 0;
    this.sumOut = 0;
    this.peakIn = 0;
    this.peakOut = 0;
  }

  process(inputs, outputs, parameters) {
    const input = inputs[0];
    const output = outputs[0];
    const g = parameters.gain[0];
    const length = output[0].length;
    for (let c = 0; c < output.length; c++) {
      // une entrée mono alimente les deux canaux de sortie
      const x = input[c] || input[0];
      const y = output[c];
      if (!x) { y.fill(0); continue; }
      for (let i = 0; i < length; i++) {
        const v = x[i];
        const w = v * g;
        y[i] = w;
        this.sumIn += v * v;
        this.sumOut += w * w;
        const a = Math.abs(v);
        const b = Math.abs(w);
        if (a > this.peakIn) this.peakIn = a;
        if (b > this.peakOut) this.peakOut = b;
      }
    }
    this.channels = Math.max(this.channels, input.length);
    this.frames += length;
    if (this.frames >= sampleRate) {
      const count = this.frames * output.length;
      this.port.postMessage({
        inputChannels: this.channels,
        rmsIn: Math.sqrt(this.sumIn / count),
        rmsOut: Math.sqrt(this.sumOut / count),
        peakIn: this.peakIn,
        peakOut: this.peakOut,
      });
      this.reset();
    }
    return true;
  }
}

registerProcessor('gentle-gain', GentleGainProcessor);
