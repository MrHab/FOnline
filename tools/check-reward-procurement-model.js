'use strict';
const assert = require('node:assert/strict');
const model = require('./simulate-reward-economy');
const reward = require('../src/server/reward-market');
const trace = require('./reward-t5-procurement-trace');
const options = { name: 'procurement-model-contract', online: [100], seed: 17,
  premiumShare: .5, producerShare: .35, rareProducers: true };
const clone = value => structuredClone(value);
const newBook = config => reward.attachCatalog(reward.normalizeState({ treasury: 0 }, config, model.START),
  model.catalogs.itemCatalog.items);
const beforeConfig = JSON.stringify(model.config);
const legacy = { treasuryShareByTier: [.2, .2, .2, .2, .2], procurementReservations: null,
  procurementShares: { supply: .5, common: .35, rare: .15 } };
const legacyModel = model.createModel({ ...options, rewardConfigOverrides: legacy });
assert.deepEqual(legacyModel.rewardConfig.treasuryShareByTier, legacy.treasuryShareByTier);
assert.equal(legacyModel.rewardConfig.procurementReservations, undefined);
assert.deepEqual(legacyModel.rewardConfig.procurementShares, legacy.procurementShares);
assert.deepEqual(model.config.treasuryShareByTier, [.2, .2, .2, .3, .4]);
for (const invalid of [[.2], [.2, .2, .2, .3, 2], [.2, .2, .2, .3, NaN]])
  assert.throws(() => model.createModel({ ...options, rewardConfigOverrides: { treasuryShareByTier: invalid } }), /five finite shares/);
assert.throws(() => model.createModel({ ...options, rewardConfigOverrides: {
  procurementReservations: { enabled: true, ttlMinutes: Infinity } } }), /bounded explicit terms/);

// Aggregate settlement must match individual real awards, including decimal
// carry states which are not bit-for-bit periodic in JavaScript arithmetic.
for (const config of [model.config, legacyModel.rewardConfig]) for (const tier of [1, 2, 3, 4, 5])
  for (const initialCarry of [0, .17, .999999999999]) for (const premium of [false, true]) {
    const route = model.routeProfiles[tier - 1], actual = newBook(config), aggregate = newBook(config);
    actual.fundingRemainder = aggregate.fundingRemainder = initialCarry;
    for (const [segment, money] of [1, 7, 23, 37].map((budget, index) => [index, Math.min(budget,
      reward.activityMoneyBudget(config, { baseMarks: route.baseMarks, tier, mode: route.mode }))])) {
      const count = 43 + segment;
      reward.attachMoneyBudgetPolicy(actual, () => ({ moneyBudget: money }));
      for (let index = 0; index < count; index++) reward.awardActivity(actual, config, {
        eventId: `ind_${segment}_${index}`, tier, mode: route.mode, baseMarks: route.baseMarks, allowGear: false,
        participants: [{ id: 'actor', contribution: 1, marksMultiplier: premium ? 1.5 : 1 }], now: model.START });
      model.awardCohort(aggregate, route, count, premium, model.START, config, money);
    }
    for (const field of ['issued', 'premium', 'funded', 'activities']) assert.equal(aggregate.metrics[field], actual.metrics[field]);
    assert.equal(aggregate.treasury, actual.treasury); assert.equal(aggregate.fundingRemainder, actual.fundingRemainder);
  }
const a = newBook(model.config), b = newBook(model.config);
let seq = 0;
for (const tier of [1, 5, 4, 2, 5, 3]) {
  const route = model.routeProfiles[tier - 1], count = 19 + tier, premium = tier % 2 === 0;
  model.awardCohort(a, route, count, premium, model.START, model.config, 17);
  for (let index = 0; index < count; index++) {
    const original = reward.activityMoneyBudget(model.config, { tier, mode: route.mode, baseMarks: route.baseMarks });
    reward.attachMoneyBudgetPolicy(b, () => ({ moneyBudget: 17 }));
    assert.ok(original >= 17);
    reward.awardActivity(b, model.config, { eventId: `mixed_${seq++}`, tier, mode: route.mode,
      baseMarks: route.baseMarks, allowGear: false, participants: [{ id: 'actor', contribution: 1,
        marksMultiplier: premium ? 1.5 : 1 }], now: model.START });
  }
}
assert.equal(a.fundingRemainder, b.fundingRemainder); assert.equal(a.metrics.funded, b.metrics.funded);
assert.equal(a.metrics.issued, b.metrics.issued);

// Counters only observe actual operations. Enabling them cannot alter RNG,
// crafts, holdings, cash, offer terms, fills or physical conservation.
const untraced = model.createModel(options), traced = model.createModel({ ...options, t5Diagnostics: true });
for (let hour = 0; hour < 4; hour++) { model.step(untraced, 100); model.step(traced, 100); }
assert.deepEqual(clone(traced.book), clone(untraced.book));
assert.deepEqual(traced.crafted, untraced.crafted); assert.deepEqual(traced.equipment, untraced.equipment);
assert.deepEqual(model.conservation(traced), model.conservation(untraced));
const report = trace.report(traced);
assert.equal(report.totals.firstDestinationDifference, 0);
assert.equal(report.totals.manufactured, Object.entries(traced.crafted).filter(([id]) =>
  model.items.get(id)?.tier === 5 && ['weapons', 'armor'].includes(model.items.get(id)?.category))
  .reduce((sum, [, qty]) => sum + qty, 0));
assert.ok(report.examples.length <= 12); assert.equal(Object.keys(report.byItem).length,
  [...model.items.values()].filter(row => row.tier === 5 && ['weapons', 'armor'].includes(row.category)).length);
assert.ok(report.fundingByTier[5].funded > 0);
assert.equal(report.fundingByTier[5].funded + report.fundingByTier[5].personal - report.fundingByTier[5].premium,
  report.fundingByTier[5].activities * reward.activityMoneyBudget(model.config,
    { tier: 5, mode: traced.routes[4].mode, baseMarks: traced.routes[4].baseMarks }));
assert.equal(JSON.stringify(model.config), beforeConfig);
for (const overrides of [legacy, {}]) {
  const live = model.createModel({ ...options, rewardConfigOverrides: overrides, t5Diagnostics: true,
    rewardBudgetControl: { mode: 'simulation', live: true } });
  for (let hour = 0; hour < 2; hour++) model.step(live, 100);
  assert.equal(model.conservation(live).difference, 0);
  assert.equal(trace.report(live).totals.firstDestinationDifference, 0);
  assert.equal(live.budgetControlRuntime.live, true);
}
// Follow manufactured physical gear through both distinct first destinations,
// plus genuinely blocked sales. Repairs, auction fees and funded payment use
// production mutators; inventory/cash are never reset to make the case pass.
{
  const s = model.createModel({ ...options, t5Diagnostics: true, stationOwnership: { own: 1 } });
  model.step(s, 100);
  const id = 'pistolT5', beforeManufactured = s.t5Trace.byItem[id].manufactured;
  s.work = 100000; s.gather = 100000; assert.ok(model.craft(s, id, 3));
  const award = reward.awardActivity(s.book, s.rewardConfig, { eventId: 'fixture_funding', tier: 5,
    baseMarks: 10000, mode: 'pvpBlack', allowGear: false,
    participants: [{ id: 'holder', contribution: 1 }], now: s.now });
  s.wallets.hunter += award.awards[0].marks;
  reward.noteDemand(s.book, s.rewardConfig, id, 10, s.now);
  s.book.orders[id].multiplier = s.rewardConfig.maxMultiplier;
  const cash = s.wallets.producer; s.wallets.hunter += cash; s.wallets.producer = 0;
  assert.equal(model.sellInventoryToBook(s, 'producer', id, 1).qty, 0);
  assert.ok(s.t5Trace.byItem[id].declines['producer:repair-cash-unavailable']);
  s.wallets.hunter -= cash; s.wallets.producer = cash;
  assert.equal(model.sellInventoryToBook(s, 'producer', id, 1).qty, 1);
  if (s.hunter.get(id)) model.sellInventoryToBook(s, 'hunter', id, s.hunter.get(id), false);
  const actor = s.equipment[4][0], savedRandom = s.random;
  s.random = () => 0; model.dropActorInventory(s, actor, s.routes[4]); s.random = savedRandom;
  assert.ok(!actor.gear.length);
  model.runRoute(s, actor, s.routes[4], 0);
  assert.ok(actor.gear.some(row => row.id === id));
  const row = trace.report(s).byItem[id];
  assert.equal(row.manufactured - beforeManufactured, 3);
  assert.equal(row.producerAccepted, 1); assert.equal(row.personalPurchased, 1);
  assert.equal(row.personalEquippedFromProducer, 1); assert.equal(row.producerStock, 1);
  assert.equal(row.firstDestinationDifference, 0); model.conservation(s);
}
{
  const s = model.createModel({ ...options, t5Diagnostics: true, rewardConfigOverrides: legacy });
  model.step(s, 100); s.work = 100000; s.gather = 100000;
  assert.ok(model.craft(s, 'pistolT5', 1));
  reward.noteDemand(s.book, s.rewardConfig, 'pistolT5', 10, s.now);
  s.book.orders.pistolT5.multiplier = s.rewardConfig.minMultiplier;
  const offer = reward.availableOrder(s.book, s.rewardConfig, 'pistolT5', model.items.get('pistolT5').basePrice);
  assert.ok(offer.qty > 0 && offer.price < model.modeledUnitCost(s, 'pistolT5'));
  assert.equal(model.deliver(s, 'pistolT5').qty, 0);
  assert.ok(s.t5Trace.byItem.pistolT5.declines['producer:below-repaired-opportunity-cost']);
  assert.equal(trace.report(s).byItem.pistolT5.firstDestinationDifference, 0); model.conservation(s);
}
console.log(JSON.stringify({ ok: true, exactIndividualFunding: 'all tiers, both policies, premium, mixed carry',
  traceRows: Object.keys(report.byItem).length, examples: report.examples.length,
  traceIsObservational: true, firstDestinationDifference: report.totals.firstDestinationDifference }));
