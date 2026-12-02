#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const wire = value => JSON.parse(JSON.stringify(value));
const saved = world => wire(core.snapshot(world));
const ownerId = 'retention_owner';
const world = core.createWorld({ sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none',
  maxActionsPerHour: 1, agents: [{ id: ownerId, role: 'hunter', tier: 1, species: 'gari', mode: 'pve',
    premium: false, wallet: 1000, inventory: [{ id: 'pistol', qty: 1 }, { id: 'skinningKnife', qty: 1 },
      { id: 'ammo9', qty: 200 }, { id: 'medkit', qty: 5 }, { id: 'repairKit', qty: 5 }] }] });
world.agents.get(ownerId).timeRemainingMs = core.HOUR;
assert.equal(core.hunt(world, ownerId, { species: 'gari', tier: 1, mode: 'pve' }).ok, true);
const carcass = world.resources.find(row => row.id.startsWith(`carcass_${ownerId}_`));
assert(carcass && carcass.charges > 0, 'Native hunt did not create its finite carcass');
const expiresAt = world.now, through = world.now + core.HOUR;
function descriptor(id, itemId, expiry, extra = {}) {
  return { id, itemId, tier: 1, mode: 'pve', charges: 2, maxCharges: 2,
    ...(expiry === undefined ? {} : { expiresAt: expiry }), ...extra };
}
const expired = [descriptor('retention_expired_absent_reserved', carcass.itemId, expiresAt),
  descriptor('retention_expired_zero_reserved', carcass.itemId, expiresAt, { reserved: 0 })];
const retained = [descriptor('retention_permanent', 'ore', undefined),
  descriptor('retention_respawning', 'ore', undefined, { charges: 0, respawnAt: through + 1000, respawnMs: 900000 }),
  descriptor('retention_expired_renewable', 'ore', expiresAt, { respawnAt: through + 1000 }),
  descriptor('retention_expired_reserved', 'ore', expiresAt, { reserved: 1, reservedUntil: through + 1000 }),
  descriptor('retention_live', 'hideT2', through + core.HOUR)];
world.resources.push(...expired, ...retained);
const noEarlyOutput = core.conservation(world);
world.phaseState = { hour: world.hour, from: world.now, through,
  activeIds: [ownerId], reservedIds: [], queue: [], order: 0 };
const pending = core.gather(world, ownerId, carcass.itemId);
assert.equal(pending.pending, true);
assert.equal(world.resources.find(row => row.id === carcass.id).reserved, 1);
assert.deepEqual(core.conservation(world), noEarlyOutput, 'Pending start granted stock/cash before actual completion');
const action = world.pendingActions[ownerId];
assert.equal(action.kind, 'gather'); assert.equal(action.args.nodeId, carcass.id);
world.phaseState.queue.push({ at: action.finishAt, order: ++world.phaseState.order,
  agentId: ownerId, round: world.options.maxActionsPerHour, complete: true });

// Replay the same paid pending work from its actual JSON checkpoint. Pruning
// must not run during this single completion cell before the hour boundary.
const resumed = core.restore(saved(world));
assert.deepEqual(saved(resumed), saved(world));
assert.equal(core.step(world, { maxEvents: 1 }).complete, false);
assert.equal(core.step(resumed, { maxEvents: 1 }).complete, false);
assert.deepEqual(saved(resumed), saved(world));
assert.equal(Object.keys(resumed.pendingActions).length, 0);
const gathers = resumed.events.filter(row => row.kind === 'gather' && row.itemId === carcass.itemId);
assert.equal(gathers.length, 1); assert(gathers[0].qty > 0);
assert.equal(resumed.resources.some(row => row.id === carcass.id), true);
for (const row of expired) assert.equal(resumed.resources.some(value => value.id === row.id), true,
  'Descriptor cleanup ran inside an unfinished hour');
assert.deepEqual(core.conservation(resumed), core.conservation(world));

// Same real core, with known already-expired descriptors manually absent in
// the control before the boundary. No further native action is queued; the
// existing carcass will also expire by the boundary and is checked explicitly.
const control = core.restore(saved(resumed));
const expiredIds = new Set(expired.map(row => row.id));
control.resources = control.resources.filter(row => !expiredIds.has(row.id));
const liveRefs = new Map(resumed.resources.filter(row => row.id !== carcass.id && !expiredIds.has(row.id))
  .map(row => [row.id, row]));
const expectedIds = [...liveRefs.keys()];
assert(carcass.expiresAt <= through, 'Fixture needs native carcass expiry within its completed hour');
const rngBefore = resumed.randomState, flowBefore = wire(resumed.book.itemFlows);
core.step(resumed); core.step(control);
assert.equal(resumed.hour, 1); assert.equal(resumed.now, through);
assert.deepEqual(resumed.resources.map(row => row.id), expectedIds, 'Lost protected IDs/order or retained expired carcasses');
for (const [id, row] of liveRefs) assert.equal(resumed.resources.find(value => value.id === id), row,
  `Recreated protected descriptor ${id}`);
assert.equal(resumed.randomState, rngBefore, 'Descriptor collection consumed RNG');
assert.deepEqual(saved(resumed), saved(control));
assert.deepEqual(core.conservation(resumed), core.conservation(control));
// Native hourly book sampling is allowed; no descriptor garbage is recorded as
// manufactured/world/consumed/destroyed physical items by that transition.
assert.deepEqual(wire(resumed.book.itemFlows.byItem), flowBefore.byItem);

// A native hide gather has already used the resource index before pruning.
// Fresh actual carcass insertion and another gather must now see the current
// array, never resurrect an expired row or lose a newly appended global ID.
for (const current of [resumed, control]) {
  assert.equal(core.hunt(current, ownerId, { species: 'gari', tier: 1, mode: 'pve' }).ok, true);
}
const newId = `carcass_${ownerId}_${resumed.agents.get(ownerId).huntHead}`;
assert(resumed.resources.some(row => row.id === newId));
const result = core.gather(resumed, ownerId, carcass.itemId), expected = core.gather(control, ownerId, carcass.itemId);
assert.equal(result.ok, true); assert.deepEqual(result, expected);
assert.equal(resumed.events.filter(row => row.kind === 'gather').at(-1).nodeId, newId);
assert.deepEqual(saved(resumed), saved(control));
assert.deepEqual(core.conservation(resumed), core.conservation(control));
const restarted = core.restore(saved(resumed)); assert.deepEqual(saved(restarted), saved(resumed)); core.conservation(restarted);

// Exact equality expiresAt == boundary is expired; renewables/reservations
// remain. With no newly expired rows, keep the existing resources array too.
core.step(restarted, { activeIds: [] });
assert.deepEqual(restarted.resources.map(row => row.id), retained.filter(row => row.id !== 'retention_live').map(row => row.id));
const sameArray = restarted.resources, sameRefs = restarted.resources.slice();
core.step(restarted, { activeIds: [] });
assert.equal(restarted.resources, sameArray); assert.deepEqual(restarted.resources, sameRefs);
core.conservation(restarted);
console.log(JSON.stringify({ ok: true, check: 'reward-world-resource-retention',
  scope: ['native hunt and pending hide gather', 'JSON restart once', 'hour-boundary expired descriptors',
    'protected IDs/order/references', 'native cash/itemFlow/RNG parity', 'resource index after pruning', 'expiry equality/no-op identity'],
  meaning: 'Expired spawn descriptors are not physical items; no timing or full-simulation assertion.' }));
