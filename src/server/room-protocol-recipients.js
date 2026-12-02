'use strict';

// Room membership changes invalidate the protocol partition immediately, even
// when a leave and a join keep the same population size.
class RoomSocketSet extends Set {
  constructor(values) { super(values); this.revision = 0; }
  add(id) { if (!this.has(id)) { super.add(id); this.revision = (this.revision || 0) + 1; } return this; }
  delete(id) { const removed = super.delete(id); if (removed) this.revision++; return removed; }
  clear() { if (this.size) { super.clear(); this.revision++; } }
}
const partitions = new WeakMap();
const none = Object.freeze([]);
function legacyRoomViewers(room, players, isLive, excludeId) {
  const sockets = room?.sockets;
  if (!sockets?.size) return none;
  let partition = sockets instanceof RoomSocketSet ? partitions.get(sockets) : null;
  if (!partition || partition.revision !== sockets.revision) {
    const ids = [];
    for (const id of sockets) if (players.get(id)?.playerFrameVersion !== 1) ids.push(id);
    partition = { revision: sockets.revision, ids };
    if (sockets instanceof RoomSocketSet) partitions.set(sockets, partition);
  }
  if (!partition.ids.length) return none;
  // Liveness and current room are checked at delivery, never cached.
  return partition.ids.filter(id => {
    const viewer = players.get(id);
    return id !== excludeId && viewer?.roomId === room.id && viewer.playerFrameVersion !== 1 && isLive(id);
  });
}
module.exports = { RoomSocketSet, legacyRoomViewers };
