'use strict';
// Stable per-connection phases spread periodic PRIVATE snapshots over a whole
// interval. First delivery remains the join/action's responsibility. Missed
// periods never create a catch-up burst, and disconnected actors are not held.
class PeriodicActorPhases {
  constructor(intervalMs = 1000) { this.intervalMs = intervalMs; this.next = new WeakMap(); }
  deadline(actor, now) {
    let hash = 2166136261;
    for (const char of String(actor.id)) hash = Math.imul(hash ^ char.charCodeAt(0), 16777619) >>> 0;
    const at = Math.floor(now / this.intervalMs) * this.intervalMs + hash % this.intervalMs;
    return at > now ? at : at + this.intervalMs;
  }
  due(actor, now) {
    const at = this.next.get(actor);
    if (at === undefined) { this.next.set(actor, this.deadline(actor, now)); return false; }
    if (now < at) return false;
    this.next.set(actor, this.deadline(actor, now)); return true;
  }
}
module.exports = { PeriodicActorPhases };
