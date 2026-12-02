#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const core = require('./reward-world-model'), budget = require('./reward-world-budget');
const reward = require('../src/server/reward-market');
const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
function difference(before, after, at = '') {
  if (Object.is(before, after)) return [];
  if (!before || !after || typeof before !== 'object' || typeof after !== 'object') return [{ path: at, before, after }];
  return [...new Set([...Object.keys(before), ...Object.keys(after)])].flatMap(key => difference(before[key], after[key], `${at}/${key}`));
}
function fixture() {
  const world = core.createWorld({ budgetMode: 'native', sourceMode: 'legacy-v3', strategyMode: 'maintained',
    seedProfile: 'none', maxActionsPerHour: 2, killsPerHour: 30, nodesPerFamilyTier: 0,
    agents: [{ id: 'hunter', tier: 1, role: 'hunter', species: 'dustling', mode: 'peaceful', premium: false,
      wallet: 100000, inventory: [{ id: 'pistol', qty: 1 }] }] });
  // Exercise the actual chronological scheduler without building unrelated
  // terrain. Explicit fixture opportunities/frequency are not a source census.
  world.options.sourceMode = 'authored';
  reward.bootstrap(world.book, world.config, [{ id: 'ammo9', qty: 250 }, { id: 'medkit', qty: 30 },
    { id: 'repairKit', qty: 30 }], 'supply', world.now);
  const actor = world.agents.get('hunter'); actor.timeRemainingMs = core.HOUR;
  for (const [id, n] of [['ammo9', 150], ['medkit', 20], ['repairKit', 20]]) assert(core.buySupply(world, actor, id, n).ok);
  for (let hour = 0; hour < 8; hour++) core.step(world, { activeIds: ['hunter'] });
  assert(actor.huntHead >= 10); assert(world.events.some(row => row.kind === 'hunt'));
  for (let hour = 8; hour < 24; hour++) core.step(world, { activeIds: [] });
  assert.equal(world.hour, 24); assert.equal(world.now, core.START + 24 * core.HOUR);
  assert(world.budget.ledger.lastAudit.at < world.now - 16 * core.HOUR);
  return world;
}
const world = fixture(), before = wire(world), custody = core.conservation(world);
const restored = core.restore(before), after = wire(restored), changes = difference(before, after);
if (process.argv.includes('--witness')) {
  console.log(JSON.stringify({ status: changes.length ? 'REPRODUCED' : 'NO-DIFFERENCE', hour: world.hour,
    completedHunts: world.agents.get('hunter').huntHead, lastAcceptedAuditAt: world.budget.ledger.lastAudit.at,
    clock: world.now, cashGap: custody.cash.difference, itemGap: custody.items.difference, changes }, null, 2));
} else {
  assert.deepEqual(after, before, JSON.stringify(changes));
  assert.deepEqual(core.conservation(restored), custody);
  assert.equal(typeof restored.book._moneyBudgetPolicy, 'function');
  const domain = { cash: structuredClone(restored.cash), marks: restored.agents.get('hunter').wallet,
    metrics: structuredClone(restored.book.metrics), randomState: restored.randomState };
  const oldAuditAt = restored.budget.ledger.lastAudit.at;
  const explicit = budget.audit(restored); assert.equal(explicit.audit.at, restored.now); assert(oldAuditAt < explicit.audit.at);
  assert.equal(explicit.audit.gap, 0);
  assert.deepEqual({ cash: restored.cash, marks: restored.agents.get('hunter').wallet,
    metrics: restored.book.metrics, randomState: restored.randomState }, domain, 'Explicit audit mutated economic domain');
  // Direct adapter restoration is equally pure; auditing is always explicit.
  const manual = core.restore(before); budget.restore(manual, manual.budget);
  assert.deepEqual(wire(manual), before);
  // Canonical callbacks after silent restoration admit the next actual action
  // identically to an uninterrupted world; no receipt/cost proof is replayed.
  core.step(world, { activeIds: ['hunter'] });
  const continuing = core.restore(before); core.step(continuing, { activeIds: ['hunter'] });
  assert.deepEqual(wire(continuing), wire(world));
  const checkpoint = wire(continuing); assert.deepEqual(wire(core.restore(checkpoint)), checkpoint);
  console.log(`PASS native budget restore: exact24h JSON boundary after${world.agents.get('hunter').huntHead - 2}hunts+16h offline; explicit audit and next-action equivalence`);
}
