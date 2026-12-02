'use strict';

// Room-local intentions, never authored data or a network authority.
class NpcCombatPositions {
  constructor() {
    this.rows = new Map();
    this.cells = new Map();
    this.nextPruneAt = 0;
  }

  keys(x, z, radius) {
    const keys = [];
    for (let ix = Math.floor((x - radius) / 4); ix <= Math.floor((x + radius) / 4); ix++)
      for (let iz = Math.floor((z - radius) / 4); iz <= Math.floor((z + radius) / 4); iz++)
        keys.push(`${ix}:${iz}`);
    return keys;
  }

  release(id) {
    const row = this.rows.get(id);
    if (!row) return;
    for (const key of row.cells) {
      const cell = this.cells.get(key);
      cell?.delete(id);
      if (!cell?.size) this.cells.delete(key);
    }
    this.rows.delete(id);
  }

  prune(now, alive = () => true) {
    if (now < this.nextPruneAt) return;
    this.nextPruneAt = now + 200;
    for (const [id, row] of this.rows)
      if (now >= row.until || !alive(id, row.targetId)) this.release(id);
  }

  available(id, x, z, radius, now) {
    if (![x, z, radius].every(Number.isFinite) || radius <= 0) return false;
    const seen = new Set();
    for (const key of this.keys(x, z, radius + 0.12)) {
      for (const otherId of this.cells.get(key) || []) {
        if (otherId === id || seen.has(otherId)) continue;
        seen.add(otherId);
        const other = this.rows.get(otherId);
        if (other && now < other.until
          && Math.hypot(x - other.x, z - other.z) < radius + other.radius + 0.12) return false;
      }
    }
    return true;
  }

  claim(id, targetId, point, radius, now, leaseMs = 1800) {
    if (!this.available(id, point.x, point.z, radius, now)) return null;
    this.release(id);
    const row = { x: point.x, z: point.z, radius, targetId,
      kind: point.kind || 'melee', until: now + leaseMs,
      cells: this.keys(point.x, point.z, radius) };
    this.rows.set(id, row);
    for (const key of row.cells) {
      if (!this.cells.has(key)) this.cells.set(key, new Set());
      this.cells.get(key).add(id);
    }
    return row;
  }
}

function npcBodyBlocksShot(from, to, body, radius) {
  const dx = to.x - from.x, dz = to.z - from.z;
  const length = Math.hypot(dx, dz);
  if (length < 0.01) return false;
  const along = ((body.x - from.x) * dx + (body.z - from.z) * dz) / length;
  if (along <= 0 || along >= length) return false;
  const side = Math.abs((body.x - from.x) * dz - (body.z - from.z) * dx) / length;
  return side < radius + 0.06;
}

// Measure displacement over a window, rather than the success of one step.
// A sidestep loop can report "moved" on every tick without leaving a doorway.
function noteNpcMovementProgress(actor, goal, speed, dt, now) {
  const distance = Math.hypot(goal.x - actor.x, goal.z - actor.z);
  if (distance < 0.6 || speed <= 0 || dt <= 0) {
    actor.navigationProgress = null;
    return false;
  }
  let state = actor.navigationProgress;
  if (!state || now - state.lastAt > 600 || Math.hypot(goal.x - state.gx, goal.z - state.gz) > 1.5) {
    actor.navigationProgress = { x: actor.x, z: actor.z, gx: goal.x, gz: goal.z,
      at: now, lastAt: now, requested: 0 };
    return false;
  }
  state.lastAt = now;
  state.requested += Math.min(dt, 0.25) * speed;
  if (now - state.at < 1400 || state.requested < 0.65) return false;
  const displacement = Math.hypot(actor.x - state.x, actor.z - state.z);
  actor.navigationProgress = null;
  return displacement < 0.28;
}

module.exports = { NpcCombatPositions, npcBodyBlocksShot, noteNpcMovementProgress };
