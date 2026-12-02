'use strict';

// Match the server's absolute movement sequence to its actual client send time.
// Measuring only packet.t misses time spent before the server publishes a frame.
class MovementRoundTripSamples {
  constructor(historySize = 256) {
    this.historySize = historySize; this.actors = new Map();
    this.histogram = new Uint32Array(5001);
    this.samples = 0; this.unmatched = 0; this.max = 0;
  }
  sent(id, seq, at) {
    let actor = this.actors.get(id);
    if (!actor) { actor = { seq: new Float64Array(this.historySize), at: new Float64Array(this.historySize) }; this.actors.set(id, actor); }
    const slot = seq % this.historySize; actor.seq[slot] = seq; actor.at[slot] = at;
  }
  received(id, seq, at) {
    if (!Number.isSafeInteger(seq) || seq <= 0) return;
    const actor = this.actors.get(id), slot = seq % this.historySize;
    if (!actor || actor.seq[slot] !== seq) { this.unmatched++; return; }
    const ms = Math.max(0, at - actor.at[slot]);
    this.histogram[Math.min(this.histogram.length - 1, Math.ceil(ms))]++;
    this.samples++; this.max = Math.max(this.max, ms);
  }
  summary() {
    const percentile = q => {
      if (!this.samples) return null;
      const target = Math.min(this.samples - 1, Math.floor(this.samples * q)) + 1;
      let seen = 0;
      for (let i = 0; i < this.histogram.length; i++) { seen += this.histogram[i]; if (seen >= target) return i; }
    };
    return { samples: this.samples, unmatched: this.unmatched, p50: percentile(.5), p95: percentile(.95), max: this.samples ? this.max : null,
      histogramLimitMs: this.histogram.length - 1 };
  }
}
module.exports = { MovementRoundTripSamples };
