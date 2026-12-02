'use strict';
const assert = require('node:assert/strict');
const { PeriodicActorPhases } = require('../src/server/periodic-actor-phases');
const scheduler = new PeriodicActorPhases(1000);
const actors = Array.from({ length: 1000 }, (_, i) => ({ id: 'connection_' + i }));
const counts = new Map(actors.map(actor => [actor, []])), batches = [];
for (let now = 100000; now <= 105000; now += 50) {
  let sent = 0;
  for (const actor of actors) if (scheduler.due(actor, now)) { counts.get(actor).push(now); sent++; }
  batches.push(sent);
}
assert.equal(batches[0], 0); assert(Math.max(...batches) < 85, '1000 snapshots reconverged into one burst');
for (const times of counts.values()) {
  assert.equal(times.length, 5);
  for (let i = 1; i < times.length; i++) assert.equal(times[i] - times[i-1], 1000);
}
const actor = actors[0]; assert(scheduler.due(actor, 200000)); assert(!scheduler.due(actor, 200000));
const replacement = { id: actor.id }; assert(!scheduler.due(replacement, 200000));
assert(scheduler.due(replacement, 201000));
console.log('Periodic actor phases OK: 1000 independent 1 Hz snapshots, bounded 50 ms batches, no catch-up burst or reused-actor deadline.');
