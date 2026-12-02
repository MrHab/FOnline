'use strict';

const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const intents = require('./reward-world-intents');

const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
function fixture() {
  return core.createWorld({ sourceMode: 'authored', strategyMode: 'maintained', budgetMode: 'native',
    clockMode: 'native', referenceMode: 'authored', progressionMode: 'native', intentMode: 'persistent',
    seedProfile: 'none', resourceLocationIds: ['settlement'], seed: 17, demandMode: 'funded',
    demandBidDurationMs: 24 * core.HOUR, demandPollMs: 60000,
    agents: [
      { id: 'hunter', tier: 1, role: 'hunter', wallet: 1000, species: 'dustling', mode: 'pve',
        inventory: [{ id: 'pistol', qty: 1, condition: 100 }, { id: 'medkit', qty: 1 }, { id: 'repairKit', qty: 1 }] },
      { id: 'maker', tier: 1, role: 'producer', wallet: 1000,
        inventory: [{ id: 'ore', qty: 20 }, { id: 'wood', qty: 20 }, { id: 'medicine', qty: 20 }, { id: 'chemicals', qty: 20 }] }
    ] });
}
function references(world) {
  return { actors: new Map(world.agents), book: world.book, auction: world.auction, phase: world.phaseState };
}
function ownersUnchanged(world, refs) {
  for (const [id, actor] of refs.actors) assert.equal(world.agents.get(id), actor, `Original owner reference ${id}`);
  assert.equal(world.phaseState, refs.phase, 'Original scheduler phase reference');
}
function rollbackUnchanged(world, before, refs) {
  assert.deepEqual(wire(world), before, 'Rollback restores all serialized state, including events, RNG, pending actions and ledger heads');
  ownersUnchanged(world, refs); assert.equal(world.book, refs.book); assert.equal(world.auction, refs.auction);
}
function exact(world) {
  const check = core.conservation(world);
  assert.equal(check.cash.difference, 0); assert.equal(check.items.difference, 0);
  assert.equal(check.runtimeInstances.duplicates, 0);
}
function run() {
  let groups = 0;
  {
    const world = fixture(), before = wire(world), saved = core.snapshot(world);
    saved.resources[0].charges = 0;
    saved.agents[0].conditions[0][1][0].c = 1;
    saved.book.treasury = 0;
    saved.budget.ledger.totals.issued = 99;
    saved.auction.metrics.burned = 12;
    saved.activities.bases.changed = {};
    assert.deepEqual(wire(world), before, 'Public snapshot has no mutable aliases into the live world');
    exact(world); groups++;
  }
  {
    const world = fixture(); core.step(world, { maxEvents: 2 });
    assert(world.pendingActions.maker, 'Real paid craft is pending');
    const refs = references(world), hunterCash = world.agents.get('hunter').wallet, makerCash = world.agents.get('maker').wallet;
    const result = core.transaction(world, draft => core.transferCash(draft, 'hunter', 'maker', 7, 'transaction-check'));
    assert(result.ok, result.reason); ownersUnchanged(world, refs);
    assert.equal(world.agents.get('hunter').wallet, hunterCash - 7);
    assert.equal(world.agents.get('maker').wallet, makerCash + 7);
    exact(world); groups++;
  }
  {
    const world = fixture(); core.step(world, { maxEvents: 2 }); assert(world.pendingActions.maker);
    const saved = wire(world), resumed = core.restore(saved);
    assert.deepEqual(wire(resumed), saved, 'JSON restart is pure while an actual craft is pending');
    core.step(world, { maxEvents: 1 }); core.step(resumed, { maxEvents: 1 });
    assert(!world.pendingActions.maker, 'Actual craft completes after restart boundary');
    assert.deepEqual(wire(resumed), wire(world), 'Pending continuation has identical events, RNG and complete state');
    exact(world); exact(resumed); groups++;
  }
  {
    const world = fixture(), before = wire(world), refs = references(world);
    const result = core.transaction(world, draft => {
      core.step(draft, { maxEvents: 2 }); assert(draft.pendingActions.maker);
      throw new Error('transaction-check-after-pending');
    });
    assert.equal(result.ok, false); assert.equal(result.reason, 'transaction-aborted');
    assert.match(result.error, /transaction-check-after-pending/);
    rollbackUnchanged(world, before, refs); exact(world); groups++;
  }
  {
    const world = fixture(), before = wire(world), refs = references(world);
    const result = core.transaction(world, draft => {
      assert(core.transferCash(draft, 'hunter', 'maker', 9, 'transaction-check-rejected').ok);
      return { ok: false, reason: 'transaction-check-rejected' };
    });
    assert.equal(result.reason, 'transaction-check-rejected');
    rollbackUnchanged(world, before, refs); exact(world); groups++;
  }
  {
    const world = fixture(); core.step(world, { maxEvents: 2 }); core.step(world, { maxEvents: 1 });
    assert(!world.pendingActions.maker);
    const before = wire(world), refs = references(world), observe = intents.observe;
    let deliverySeen = false, result;
    intents.observe = function (state, input) {
      if (input.kind === 'delivery') { deliverySeen = true; throw new Error('transaction-check-late-fill'); }
      return observe(state, input);
    };
    try { result = core.actProducer(world, 'maker'); } finally { intents.observe = observe; }
    assert(deliverySeen, 'Fault is reached through the actual native paid delivery');
    assert.equal(result.ok, false); assert.equal(result.reason, 'transaction-aborted');
    rollbackUnchanged(world, before, refs); exact(world);
    assert(core.actProducer(world, 'maker').ok);
    assert.equal(world.events.filter(event => event.kind === 'trade' && event.intentId).length, 1,
      'Retry commits precisely one native trade');
    assert.equal(world.activities.playerOrders.metrics.fills, 1);
    assert.equal(world.agents.get('maker').productionIntents.metrics.completed, 1);
    exact(world); groups++;
  }
  console.log(`Reward world transactions: PASS (${groups} behavioral groups)`);
  return { status: 'pass', groups };
}

if (require.main === module) run();
module.exports = { run };
