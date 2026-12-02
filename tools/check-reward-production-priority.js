'use strict';
const assert = require('node:assert/strict');
const model = require('./simulate-reward-economy');
const reward = require('../src/server/reward-market');
const clone = value => JSON.parse(JSON.stringify(value));
const options = { name: 'priority-contract', online: [100], premiumShare: .5,
  producerShare: .35, rareProducers: true, seed: 17 };
const state = extra => model.createModel({ ...options, ...extra });

// The default policy remains the exact pre-existing phase/order/return path.
{
  const a = state(), b = state({ productionPriority: 'rotate' });
  assert.equal(a.productionPriority, 'rotate');
  for (let i = 0; i < 4; i++) { model.step(a, 100); model.step(b, 100); }
  assert.deepEqual(a.series, b.series); assert.deepEqual(clone(a.book), clone(b.book));
  assert.deepEqual(model.snapshotInventory(a.producer), model.snapshotInventory(b.producer));
  assert.deepEqual(model.conservation(a), model.conservation(b));
  assert.throws(() => state({ productionPriority: 'guaranteed-free-supplies' }), /unsupported modeled/);
}

// Forecasts do not create stock/currency, mutate the book, or consume budget.
{
  const s = state(), before = clone(s.book), cash = model.conservation(s);
  const allocation = reward.backedOrders(s.book, s.rewardConfig, id => model.items.get(id)?.basePrice || 0);
  const effort = model.productionUnitEffort(s, 'ammo9');
  assert.equal(effort.craftSeconds, model.recipes.get('ammo9').workSeconds / model.recipes.get('ammo9').output.qty);
  assert.equal(effort.gatherUnits, 2 / model.recipes.get('ammo9').output.qty);
  const t5 = model.productionUnitEffort(s, 'pistolT5');
  assert.ok(t5.craftSeconds > model.recipes.get('pistolT5').workSeconds);
  assert.ok(t5.gatherUnits > 1, 'recursive refinement/gather effort omitted');
  assert.equal(model.productionUnitEffort(s, 'fists').gatherUnits, Infinity,
    'a manufactured/unobtainable item was treated as a gathered raw input');
  const offer = model.productionProfitQuote(s, 'ammo9', allocation, true);
  assert.equal(offer.unitCost, model.modeledUnitCost(s, 'ammo9'));
  assert.ok(offer.assumedAuctionQty > 0 && offer.assumedAuctionNet > 0);
  s.wallets.producer += s.wallets.hunter; s.wallets.hunter = 0;
  const unfunded = model.productionProfitQuote(s, 'ammo9', allocation, true);
  assert.equal(unfunded.assumedAuctionNet, null); assert.equal(unfunded.assumedAuctionQty, 0);
  assert.deepEqual(clone(s.book), before); assert.deepEqual(model.conservation(s), cash);
}

// Supply-first is a choice under the same scarce physical resource/time/cash
// budgets. A funded profitable gear order cannot manufacture extra resources.
{
  const results = [];
  for (const policy of ['supply-cover', 'profit-per-work']) {
    const s = state({ productionPriority: policy, stationOwnership: { own: 1 } });
    reward.noteDemand(s.book, s.rewardConfig, 'pistolT5', 20, s.now);
    s.book.orders.pistolT5.multiplier = s.rewardConfig.maxMultiplier;
    // Real award source and matching recipient wallet; no synthetic cash reset.
    const award = reward.awardActivity(s.book, s.rewardConfig, { eventId: `budget_${policy}`,
      baseMarks: 10000, tier: 5, mode: 'pvpBlack', allowGear: false,
      participants: [{ id: 'fixture', contribution: 1 }], now: s.now });
    s.wallets.hunter += award.awards[0].marks;
    s.work = 100; s.gather = 80; s.hour = 1; s.activeProducers = 35;
    model.productionPlan(s, [['ammo9', 64], ['medkit', 0], ['repairKit', 0]]);
    assert.ok(s.work >= 0 && s.gather >= 0);
    assert.equal(model.conservation(s).difference, 0);
    if (policy === 'supply-cover') assert.equal((s.crafted.ammo9 || 0), 64);
    results.push({ policy, crafted: s.crafted, workRemaining: s.work, gatherRemaining: s.gather });
  }
  assert.ok(results.every(row => row.workRemaining <= 100 && row.gatherRemaining <= 80));
}

// Alternative policy cohorts use the same actual wear/fees/death/reward paths.
for (const policy of ['supply-cover', 'profit-per-work']) {
  const s = state({ productionPriority: policy });
  for (let i = 0; i < 4; i++) model.step(s, 100);
  assert.equal(model.conservation(s).difference, 0);
  assert.ok(s.acceptedShots > 0); assert.ok(s.craftCounter > 0);
  assert.equal(s.rewardConfig.treasuryShare, .2);
  assert.deepEqual(s.rewardConfig.tierMoney, model.config.tierMoney);
  assert.deepEqual(s.rewardConfig.dangerMoney, model.config.dangerMoney);
}
console.log('Reward production policy contracts OK: default rotation unchanged, recursive/readonly margin forecasts, wallet-backed auction opportunity, identical actual budgets/craft/fees/wear/repair and conserved alternative cohorts.');
