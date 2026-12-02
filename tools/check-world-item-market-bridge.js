#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const flows = require('../src/server/world-item-flows');
const bridge = require('../src/server/world-item-market-bridge');
const market = require('../src/server/reward-market');
const { loadWorldEconomy } = require('../src/server/world-economy');
const { createRuntime } = require('./check-world-economic-mutation');
const config = loadWorldEconomy('data/kromka/economy.json').blackMarket;
const catalogIds = ['ore', 'water', 'blue'];
{
  const book = market.attachCatalog(market.normalizeState({}, config), [
    { id: 'ore', category: 'materials', materialKind: 'raw', basePrice: 10, tier: 1 }
  ]);
  const large = 1000000000001;
  market.recordItemFlow(book, config, { world: [{ id: 'ore', qty: large }] });
  assert.equal(book.itemFlows.byItem.ore.world, large);
  assert.equal(market.normalizeState(JSON.parse(JSON.stringify(book)), config).itemFlows.byItem.ore.world, large);
  const before = JSON.stringify(book);
  assert.throws(() => market.recordItemFlow(book, config,
    { world: [{ id: 'ore', qty: Number.MAX_SAFE_INTEGER }] }), /safe integer range/);
  assert.equal(JSON.stringify(book), before, 'Overflow partially published item counters');
}
let source = flows.record(null, { source: 'harvest', world: [{ id: 'ore', qty: '0.4' }] }).state;
let planned = bridge.plan({ source, catalogIds });
assert.deepEqual(planned.input, {});
source = flows.record(source, { source: 'harvest', world: [{ id: 'ore', qty: '0.7' }] }).state;
let next = bridge.plan({ source, head: planned.head, catalogIds });
assert.deepEqual(next.input, { world: [{ id: 'ore', qty: 1 }] });
assert.equal(next.head.byItem.ore.world, '1.1');
assert.deepEqual(bridge.plan({ source, head: next.head, catalogIds }).input, {});
source = flows.record(source, { source: 'opening', opening: [{ id: 'blue', qty: 7 }] }).state;
next = bridge.plan({ source, head: next.head, catalogIds });
assert.deepEqual(next.input, { opening: [{ id: 'blue', qty: 7 }] });

// Unknown or unproven SKUs remain pending; declaring an authored catalog or
// later repairing provenance can import their exact gross legs once.
source = flows.record(source, { source: 'new_kind', world: [{ id: 'newOre', qty: 3 }] }).state;
const blocked = bridge.plan({ source, head: next.head, catalogIds });
assert.deepEqual(blocked.blockers, { newOre: 'unknown-world-item' });
assert.equal(blocked.head.byItem.newOre, undefined);
assert.deepEqual(blocked.input, {});
const admitted = bridge.plan({ source, head: blocked.head, catalogIds: [...catalogIds, 'newOre'] });
assert.deepEqual(admitted.input, { world: [{ id: 'newOre', qty: 3 }] });
assert.deepEqual(bridge.plan({ source, head: admitted.head, catalogIds: [...catalogIds, 'newOre'] }).input, {});
source = flows.record(source, { source: 'harvest', world: [{ id: 'ore', qty: 2 }] }).state;
source = flows.diagnostic(source, 'unproven_actor_goods_change', { affectedItems: ['ore'] });
const unresolved = bridge.plan({ source, head: admitted.head, catalogIds: [...catalogIds, 'newOre'] });
assert.equal(unresolved.blockers.ore, 'unproven_actor_goods_change');
assert.equal(unresolved.head.byItem.ore.world, '1.1');
assert.deepEqual(unresolved.input, {});
assert.throws(() => bridge.plan({ source: { ...source, epoch: 'reset' }, head: unresolved.head, catalogIds }), /epoch changed/);
const decreased = structuredClone(source); decreased.byItem.ore.world = '0';
assert.throws(() => bridge.plan({ source: decreased, head: unresolved.head, catalogIds }), /decreased/);

// Provenance blockers survive market normalization and pause the affected
// automatic price adjustment while other natural inputs keep updating.
{
  const book = market.attachCatalog(market.normalizeState({}, config, 1000), [
    { id: 'ore', category: 'materials', materialKind: 'raw', basePrice: 10, tier: 1 },
    { id: 'water', category: 'materials', materialKind: 'raw', basePrice: 10, tier: 1 }
  ]);
  market.recordItemFlow(book, config, { world: [{ id: 'ore', qty: 100 }, { id: 'water', qty: 100 }],
    consumed: [{ id: 'ore', qty: 10 }, { id: 'water', qty: 10 }] }, 1000);
  book.itemFlowBlockers = { world: { ore: 'unproven_actor_goods_change' } };
  const restored = market.attachCatalog(market.normalizeState(JSON.parse(JSON.stringify(book)), config, 1000), [
    { id: 'ore', category: 'materials', materialKind: 'raw', basePrice: 10, tier: 1 },
    { id: 'water', category: 'materials', materialKind: 'raw', basePrice: 10, tier: 1 }
  ]);
  const beforeOre = restored.orders.ore.multiplier, beforeWater = restored.orders.water.multiplier;
  market.tick(restored, config, () => 10, 3601000);
  assert.equal(restored.orders.ore.multiplier, beforeOre);
  assert(restored.orders.water.multiplier < beforeWater);
}

// The actual server adapter publishes exact heads with world and saves. A
// rejected intent cannot advance the head or import the gross legs twice.
for (const fault of ['before-journal', 'before-saves']) {
  const r = createRuntime();
  try {
    const oldHead = r.savesDb.worldItemFlowHead, oldBook = r.savesDb.blackMarket;
    const before = oldBook.itemFlows.byItem.water?.world || 0;
    r.fault(fault, true);
    const mutate = () => r.context.serverRunWorldEconomicMutation([], () => {
      r.world.sites.fixture.stockpile.water += 2;
      r.world.itemFlowMetrics = flows.record(r.world.itemFlowMetrics,
        { source: 'harvest', world: [{ id: 'water', qty: 2 }] }).state;
      r.sim.save(true);
    });
    if (fault === 'before-journal') {
      assert.throws(mutate, /before-journal/);
      assert.equal(r.savesDb.worldItemFlowHead, oldHead);
      assert.equal(r.savesDb.blackMarket, oldBook);
      assert.equal(r.read('world').sites.fixture.stockpile.water, 10);
      r.clearFault(); r.context.persistSaves({ audit: true });
    } else {
      assert.doesNotThrow(mutate); assert.equal(r.store.needsRecovery(), true);
      r.clearFault(); r.context.serverRequireStateRecovery();
    }
    const saved = r.read('saves');
    assert.equal(saved.blackMarket.itemFlows.byItem.water.world, before + 2);
    assert.equal(saved.worldItemFlowHead.byItem.water.world, '2');
    assert.equal(r.read('world').sites.fixture.stockpile.water, 12);
    const head = JSON.stringify(saved.worldItemFlowHead);
    r.context.persistSaves({ audit: true });
    assert.equal(JSON.stringify(r.read('saves').worldItemFlowHead), head);
    assert.equal(r.read('saves').blackMarket.itemFlows.byItem.water.world, before + 2);
  } finally { r.cleanup(); }
}
console.log('World item market bridge OK: exact cumulative fractions, no transfer demand, finite opening, pending unknown/unproven SKUs, affected-price gate, source reset rejection and production joint-journal retry/recovery.');
