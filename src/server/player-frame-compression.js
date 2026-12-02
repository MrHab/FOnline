'use strict';
const { gzipSync, constants } = require('node:zlib');
const { performance } = require('node:perf_hooks');
const MAX_PLAYER_FRAME_BYTES = 256 * 1024;

// Opt-in payload compression, once per broadcast, rather than per transport.
// Rows remain the same absolute JSON data and the Socket.IO envelope is unchanged.
class PlayerFrameCompression {
  constructor() {
    this.stats = { examined: 0, compressed: 0, sourceRowBytes: 0, packedRowBytes: 0,
      fanoutBytesAvoided: 0, totalMs: 0, maxMs: 0 };
  }

  encode(rows, recipients = 1) {
    this.stats.examined++;
    const json = JSON.stringify(rows), sourceBytes = Buffer.byteLength(json);
    if (sourceBytes < 1024 || sourceBytes > MAX_PLAYER_FRAME_BYTES) return { players: rows };
    const started = performance.now();
    const fields = { playersGzip: gzipSync(json, { level: constants.Z_BEST_SPEED }).toString('base64'),
      playersBytes: sourceBytes };
    const elapsed = performance.now() - started;
    this.stats.totalMs += elapsed; this.stats.maxMs = Math.max(this.stats.maxMs, elapsed);
    const before = Buffer.byteLength('"players":') + sourceBytes;
    const after = Buffer.byteLength(JSON.stringify(fields)) - 2;
    if (after >= before * .85) return { players: rows };
    this.stats.compressed++; this.stats.sourceRowBytes += before; this.stats.packedRowBytes += after;
    this.stats.fanoutBytesAvoided += (before - after) * recipients;
    return fields;
  }

  metrics() { return { ...this.stats, totalMs: Number(this.stats.totalMs.toFixed(3)), maxMs: Number(this.stats.maxMs.toFixed(3)) }; }
}

module.exports = { PlayerFrameCompression, MAX_PLAYER_FRAME_BYTES };
