'use strict';

// Keep the compact movement packet unchanged. Each authoritative arrival owns
// a disjoint range of its existing safe-integer sequence number. Frames queued
// before the arrival cannot move the new body, even within the same room.
const SPAN = 2 ** 32;
const MAX_BASE = (2 ** 21 - 1) * SPAN;
function initial(version) { return Number(version) === 1 ? SPAN : 0; }
function advance(player) {
  if (player.movementSequenceVersion !== 1) return 0;
  const base = Number(player.movementSequenceBase || SPAN);
  if (!Number.isSafeInteger(base) || base % SPAN || base >= MAX_BASE)
    throw new RangeError('Movement arrival sequence exhausted; reconnect required');
  player.movementSequenceBase = base + SPAN;
  player.lastAcceptedMovementSeq = player.movementSequenceBase;
  player.movementSeq = player.movementSequenceBase;
  return player.movementSequenceBase;
}
function accepts(player, sequence) {
  if (player.movementSequenceVersion !== 1) return true;
  const base = player.movementSequenceBase;
  return Number.isSafeInteger(sequence) && Number.isSafeInteger(base)
    && sequence > base && sequence < base + SPAN;
}
module.exports = { SPAN, MAX_BASE, initial, advance, accepts };
