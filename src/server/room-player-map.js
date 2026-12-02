'use strict';

// Preserve native Map insertion order when a room's socket Set has a different
// join order after transfers. The extra index contains keys only and follows
// Map deletion/clear; no player state or ordering metadata enters saves.
class RoomPlayerMap extends Map {
  #order = new Map();
  #next = 0;
  constructor(entries) {
    super();
    if (entries != null) for (const [key, value] of entries) this.set(key, value);
  }
  set(key, value) {
    if (!super.has(key)) this.#order.set(key, this.#next++);
    super.set(key, value); return this;
  }
  delete(key) { this.#order.delete(key); return super.delete(key); }
  clear() { super.clear(); this.#order.clear(); }
  liveInRoom(room, isLive) {
    // Legacy synthetic rooms without membership still retain Map semantics.
    if (!room.sockets) return [...this.values()].filter(p => p.roomId === room.id && isLive(p.id));
    const keys = [];
    for (const key of room.sockets) {
      const player = this.get(key);
      if (player && player.roomId === room.id && isLive(player.id)) keys.push(key);
    }
    keys.sort((a, b) => this.#order.get(a) - this.#order.get(b));
    return keys.map(key => this.get(key));
  }
}
module.exports = { RoomPlayerMap };
