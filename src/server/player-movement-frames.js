'use strict';
const { roundMovement } = require('./movement-rounding');

// Absolute rows, not deltas: a lost volatile frame never breaks later decoding.
function movementFrameRow(player, clampVelocity = null) {
  const vx = clampVelocity ? clampVelocity(player.vx || 0, player.mountedVehicle?.speed) : player.vx || 0;
  const vz = clampVelocity ? clampVelocity(player.vz || 0, player.mountedVehicle?.speed) : player.vz || 0;
  return [player.id, Number(player.movementSeq || 0),
    roundMovement(player.x,3), roundMovement(player.z,3),
    roundMovement(vx,3), roundMovement(vz,3),
    roundMovement(player.angle,4),
    (player.moving ? 1 : 0) | (player.crouching ? 2 : 0) | (player.turning ? 4 : 0)];
}

class PlayerMovementFrames {
  constructor() { this.pending = new Map(); }

  queue(player) {
    if (!this.pending.has(player.roomId)) this.pending.set(player.roomId, new Map());
    this.pending.get(player.roomId).set(player.id, player);
  }

  discardThrough(roomId, rows) {
    const pending = this.pending.get(roomId);
    if (!pending) return 0;
    let removed = 0;
    for (const row of rows) {
      const actor = pending.get(row[0]);
      if (actor && Number(actor.movementSeq || 0) <= row[1]) { pending.delete(row[0]); removed++; }
    }
    if (!pending.size) this.pending.delete(roomId);
    return removed;
  }

  flush(isCurrent, emit, encode = movementFrameRow) {
    const pending = this.pending;
    this.pending = new Map();
    for (const [roomId, actors] of pending) {
      const rows = [];
      for (const player of actors.values()) {
        // A transition/death/disconnect between ingress and flush cannot leak
        // the old actor into the room it just left.
        if (player.roomId === roomId && !player.dead && isCurrent(player)) rows.push(encode(player));
      }
      if (rows.length) emit(roomId, rows);
    }
  }
}

module.exports = { PlayerMovementFrames, movementFrameRow };
