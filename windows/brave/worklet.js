// Cuts the sound into 20 ms pieces of 48 kHz stereo, 16 bit.
registerProcessor('tap', class extends AudioWorkletProcessor {
  constructor() { super(); this.b = new Int16Array(1920); this.n = 0; }
  process([input]) {
    const l = input[0], r = input[1] || l;
    for (let i = 0; i < 128; i++) {
      for (const c of [l, r]) { const v = c ? Math.max(-1, Math.min(1, c[i])) : 0; this.b[this.n++] = v * 32767; }
      if (this.n === 1920) { this.port.postMessage(this.b.buffer, [this.b.buffer]); this.b = new Int16Array(1920); this.n = 0; }
    }
    return true;
  }
});
