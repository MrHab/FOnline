'use strict';
const { gunzipSync, gzipSync, constants } = require('node:zlib');
const MAX_BYTES = 256 * 1024;
const { encodeRows, decodeRows } = require('./player-frame-binary');

// Only absolute, volatile movement can be replaced. Keep the newest row of
// EVERY actor, including actors absent from later partial frames. A reliable
// message or membership command fences merging, preserving per-peer order.
class OutgoingMovementQueue {
  constructor() { this.rows = []; this.cursor = 0; this.pending = new Map(); this.coalesced = 0; }
  get length() { return this.rows.length - this.cursor; }
  push(message) {
    const frame = message.args?.[0];
    const eligible = message.op === 'emit' && message.event === 'playerFrame' && message.volatile
      && frame && frame.reliable === false && (Array.isArray(frame.players) || typeof frame.playersGzip === 'string' || frame.playersBinary);
    if (!eligible) { this.pending.clear(); this.rows.push(message); return; }
    const key = JSON.stringify([message.rooms, message.except, frame.roomId, frame.playersBinary ? 2 : Array.isArray(frame.players) ? 0 : 1]);
    const previous = this.pending.get(key);
    if (previous) {
      const decode = packet => packet.players || (packet.playersBinary ? decodeRows(Buffer.from(packet.playersBinary))
        : JSON.parse(gunzipSync(Buffer.from(packet.playersGzip, 'base64'), { maxOutputLength: MAX_BYTES }).toString('utf8')));
      const actors = new Map(decode(previous.args[0]).map(row => [row[0], row]));
      for (const row of decode(frame)) if (!actors.has(row[0]) || actors.get(row[0])[1] <= row[1]) actors.set(row[0], row);
      const players = [...actors.values()];
      if (frame.playersBinary) {
        let packed;
        try { packed = encodeRows(players, id => id); }
        catch { this.rows.push(message); this.pending.set(key, message); return; }
        previous.args = [{ ...frame, playersBinary: packed }];
      }
      else if (Array.isArray(frame.players)) previous.args = [{ ...frame, players }];
      else {
        const json = JSON.stringify(players), bytes = Buffer.byteLength(json);
        // A merged frame may span more actors than one input. Preserve the
        // client decoder bound: if too large, retain both original frames.
        if (bytes > MAX_BYTES) { this.rows.push(message); this.pending.set(key, message); return; }
        previous.args = [{ ...frame, playersGzip: gzipSync(json, { level: constants.Z_BEST_SPEED }).toString('base64'), playersBytes: bytes }];
      }
      if (message._networkCredits) previous._networkCredits = (previous._networkCredits || 0) + message._networkCredits;
      this.coalesced++; return;
    }
    this.pending.set(key, message); this.rows.push(message);
  }
  shift() {
    const message = this.rows[this.cursor]; this.rows[this.cursor++] = null;
    for (const [key, value] of this.pending) if (value === message) this.pending.delete(key);
    if (this.cursor === this.rows.length) { this.rows = []; this.cursor = 0; }
    else if (this.cursor >= 4096) { this.rows = this.rows.slice(this.cursor); this.cursor = 0; }
    return message;
  }
}
module.exports = { OutgoingMovementQueue };
