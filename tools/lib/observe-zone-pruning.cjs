'use strict';

// Loaded only in the network scenario's child server. Report actual removals
// without changing the idle timer, the owner checks or the room collection.
const lifecycle = require('../../src/server/room-lifecycle');
const prune = lifecycle.pruneIdleRooms;
lifecycle.pruneIdleRooms = function (rooms, options) {
  const removed = prune(rooms, options);
  for (const id of removed) {
    if (!rooms.has(id)) console.log('[room-pruned]', JSON.stringify(id));
  }
  return removed;
};
