'use strict';
// Group viewers by spatial cell, never build/encode a frame per viewer.
// All reliable starts/stops/actions retain room-wide delivery. Far movement is
// still absolute and refreshed every 200 ms; membership/models stay unchanged.
class PlayerMovementInterest {
  constructor({ cellSize = 32, nearCells = 2, farIntervalMs = 200, enabled = true } = {}) {
    this.cellSize = cellSize; this.nearCells = nearCells; this.farIntervalMs = farIntervalMs; this.enabled = enabled;
    this.rooms = new WeakMap();
    this.stats = { groups: 0, baselineRows: 0, rowsDelivered: 0, rowsAvoided: 0, farRefreshes: 0 };
  }
  group(room, rows, viewers, now, reliable = false, isCurrent = id => room.sockets.has(id)) {
    if (!viewers.length) return [];
    if (!this.enabled) return [{ viewers, rows }];
    this.stats.baselineRows += rows.length * viewers.length;
    let state = this.rooms.get(room);
    if (!state) { state = { latest: new Map(), cells: new Map() }; this.rooms.set(room, state); }
    for (const id of state.latest.keys()) if (!isCurrent(id)) state.latest.delete(id);
    for (const row of rows) state.latest.set(row[0], row);
    if (reliable) {
      for (const cell of state.cells.values()) for (const row of rows)
        if ((cell.pending.get(row[0])?.[1] ?? -1) <= row[1]) cell.pending.delete(row[0]);
      this.stats.rowsDelivered += rows.length * viewers.length;
      return [{ viewers, rows }];
    }
    let minX = Infinity, minZ = Infinity, maxX = -Infinity, maxZ = -Infinity;
    const include = (x, z) => {
      const cx = Math.floor(x / this.cellSize), cz = Math.floor(z / this.cellSize);
      minX = Math.min(minX, cx); maxX = Math.max(maxX, cx); minZ = Math.min(minZ, cz); maxZ = Math.max(maxZ, cz);
    };
    for (const row of state.latest.values()) include(row[2], row[3]);
    for (const viewer of viewers) include(viewer.x, viewer.z);
    const dense = maxX - minX <= this.nearCells && maxZ - minZ <= this.nearCells;
    if (dense) {
      const selected = state.dense === false ? [...state.latest.values()] : rows;
      state.cells.clear(); state.dense = true;
      this.stats.groups++; this.stats.rowsDelivered += selected.length * viewers.length;
      this.stats.rowsAvoided = Math.max(0, this.stats.baselineRows - this.stats.rowsDelivered);
      return [{ viewers, rows: selected }];
    }
    state.dense = false;
    const cells = new Map();
    for (const viewer of viewers) {
      const x = Math.floor(viewer.x / this.cellSize), z = Math.floor(viewer.z / this.cellSize), key = x + ':' + z;
      if (!cells.has(key)) cells.set(key, { x, z, key, viewers: [] }); cells.get(key).viewers.push(viewer);
    }
    const merged = new Map();
    for (const cell of cells.values()) {
      const ids = new Set(cell.viewers.map(viewer => viewer.id));
      let previous = state.cells.get(cell.key);
      const changed = !previous || previous.ids.size !== ids.size || [...ids].some(id => !previous.ids.has(id));
      if (!previous) { previous = { pending: new Map(), farAt: 0 }; state.cells.set(cell.key, previous); }
      previous.ids = ids;
      for (const row of changed ? state.latest.values() : rows) previous.pending.set(row[0], row);
      const far = changed || now >= previous.farAt;
      if (far) { previous.farAt = now + this.farIntervalMs; this.stats.farRefreshes++; }
      let selected = [];
      for (const [id, row] of previous.pending) {
        if (!isCurrent(id)) { previous.pending.delete(id); continue; }
        if (far || Math.abs(Math.floor(row[2] / this.cellSize) - cell.x) <= this.nearCells
          && Math.abs(Math.floor(row[3] / this.cellSize) - cell.z) <= this.nearCells) {
          selected.push(row); previous.pending.delete(id);
        }
      }
      if (selected.length === rows.length && selected.every((row, index) => row === rows[index])) selected = rows;
      this.stats.groups++; this.stats.rowsDelivered += selected.length * ids.size;
      if (selected.length) {
        if (!merged.has(selected)) merged.set(selected, { viewers: [], rows: selected });
        merged.get(selected).viewers.push(...cell.viewers);
      }
    }
    // Keep latest undelivered far rows across volatile clock ticks, but remove
    // departed actors using live room membership before the next publication.
    for (const key of state.cells.keys()) if (!cells.has(key)) state.cells.delete(key);
    this.stats.rowsAvoided = Math.max(0, this.stats.baselineRows - this.stats.rowsDelivered);
    return [...merged.values()];
  }
  metrics() { return { ...this.stats }; }
}
module.exports = { PlayerMovementInterest };
