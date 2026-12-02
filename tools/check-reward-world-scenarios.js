'use strict';

const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const scenarios = require('./reward-world-scenarios');
const runner = require('./analyze-reward-world');
const starting = require('../src/server/starting-loadout');

const solo = scenarios.definitions().find(row => row.id === 'solo-young-week');
const world = runner.prepareWorld(solo), a = [...world.agents.values()][0];
assert.equal(a.role, 'hybrid'); assert.equal(a.tier, 1); assert.equal(a.stationTier, 1);
for (const row of starting.buildTutorialSupplies({ traits: [] }))
  assert.equal(row.id === 'silver' ? a.wallet : a.inventory.get(row.id), row.qty);
assert.equal(core.conservation(world).cash.opening, a.wallet);
assert.equal(a.conditions.get('pistol')[0].c, 55);
assert.equal(a.conditions.get('pistol')[0].record.loaded, 0);
assert(a.conditions.get('pistol')[0].record.itemRuntimeId, 'Native base combat key must receive a unique physical owner record');
const two = runner.prepareWorld({ ...solo, population: 2 });
assert.equal(new Set([...two.agents.values()].map(owner => owner.conditions.get('pistol')[0].record.itemRuntimeId)).size, 2,
  'Native base weapon key duplicated physical ownership across characters');
const original = JSON.stringify(core.snapshot(world));
assert.deepEqual(JSON.parse(JSON.stringify(core.snapshot(core.restore(JSON.parse(original))))), JSON.parse(original));

const shock = scenarios.definitions().find(row => row.id === 'online-shock-retained-wealth');
const demo = core.createWorld({ ...shock, population: 10 });
const all = scenarios.activeIds(demo, shock, 0), few = scenarios.activeIds(demo, shock, 24);
assert.equal(all.length, 10); assert.equal(few.length, 1);
assert.deepEqual(scenarios.activeIds(demo, shock, 48), all);
assert.equal(demo.agents.size, 10, 'Attendance erased offline owners');

const events = scenarios.schedule(world, solo);
assert.ok(events.some(event => event.kind === 'quest'));
assert.ok(events.some(event => event.kind === 'cache'));
assert.ok(events.every(event => scenarios.activeIds(world, solo, event.hour).includes(event.agentId)));
const group = [{ hour: 0, agentId: 'one', participants: [{ agentId: 'two' }, { agentId: 'offline' }] }];
assert.deepEqual(scenarios.reservedIds(group, 0, ['one', 'two']), ['one', 'two']);
assert.equal(scenarios.activeIds(world, solo, 8).length, 0);

// The 3 completion participants take all 8 reserved activity hours. Their
// regular hunting must not also use those hours; the fourth is free at hour7.
const quick = scenarios.definitions('quick').find(row => row.activities);
const result = runner.runScenario({ ...quick, hours: 24 }, { returnWorld: true });
assert.equal(result.conservation.cash.difference, 0);
assert.equal(result.conservation.items.difference, 0);
assert.equal(result.activities.kinds.quest.applied, 4);
assert.equal(result.activities.kinds.publicEvent.applied, 1);
assert.equal(result.checkpoints.length, 1, 'Daily checkpoint not exercised');
assert.equal(result.checkpoints[0].hour, 24);
const initialEightHour = runner.runScenario(quick, { returnWorld: true });
const completion = scenarios.schedule(initialEightHour.world, quick).find(event => event.kind === 'publicEvent');
assert.ok(completion.participants.every(row => initialEightHour.world.agents.get(row.agentId).huntHead === 0));
assert.equal(initialEightHour.observation.current.owners.activeOwners, 4);
assert.ok(initialEightHour.observation.history.samples.length >= 2);

const requestMix = { complete: true, bySourceTier: {} };
runner.collectRequests(requestMix, { items: new Map(), eventsDropped: 0, events: [
  { kind: 'fulfillment', source: 'reward', tier: 5, requested: 1, fulfilled: 0 },
  { kind: 'fulfillment', source: 'supply', tier: 5, requested: 100, fulfilled: 100 },
  { kind: 'fulfillment', source: 'quest', tier: 5, requested: 6, fulfilled: 5, stockRequested: 2, stockFulfilled: 1 }
] });
assert.equal(requestMix.bySourceTier['reward:T5'].fulfilled, 0);
assert.equal(requestMix.bySourceTier['supply:T5'].fulfilled, 100);
assert.equal(requestMix.bySourceTier['quest:T5'].stockRequested, 2);
assert.equal(requestMix.bySourceTier['quest:T5'].stockFulfilled, 1);
assert.equal(requestMix.complete, true);

assert.equal(scenarios.definitions('long')[0].hours, 720);
assert.equal(scenarios.definitions('scale').at(-1).population, 10000);
assert.throws(() => scenarios.definitions('unknown'));
console.log('World scenario runner OK: native young endowment, reserved activity hours, offline retention, real supplemental rewards, daily JSON checkpoint and guarded observation history.');
