#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const reward = require('../src/server/reward-market');
const model = require('./simulate-reward-economy');
const tiers = require('../src/server/kromka-tiers');
const fs = require('node:fs');
const vm = require('node:vm');
const oldGear = [1, 1.8, 3.2, 5.8, 10.5];
const cashCurves = [[1, 1.5, 2.2, 3.5, 5], [1, 1.5, 2, 2.8, 4]];
const before = JSON.stringify(model.config);
const common = { name: 'money-gear-contract', online: [100], seed: 17, premiumShare: .5,
  producerShare: .35, rareProducers: true };

// Evaluate the actual spawn block, independently of the analytical helper.
const source = fs.readFileSync(require('node:path').join(__dirname, '../server.js'), 'utf8');
const spawnBlock = source.match(/  const type = tierScale \? \{[\s\S]*?\n  \} : variantType;/)[0];
for (const route of model.routeProfiles) {
  const context = vm.createContext({ Math, Number, variantType: route.enemy,
    tierScale: tiers.enemyTierScale(model.catalogs.config, route.species, route.tier) });
  vm.runInContext(spawnBlock + '\nglobalThis.spawnXp = type.xp;', context);
  assert.equal(route.baseXp, context.spawnXp, 'Model reward XP differs from actual spawned enemy');
}
assert.equal(model.routeProfiles[4].baseXp, 102);

for (const curve of cashCurves) {
  const fallback = model.createModel({ ...common, rewardConfigOverrides: {
    tierMoney: curve, gearTierMoney: undefined, budgetPerXp: 6.02 } });
  assert.deepEqual(fallback.rewardConfig.gearTierMoney, curve, 'Unset gear curve must use normalized cash curve');
  const explicit = model.createModel({ ...common, rewardConfigOverrides: {
    tierMoney: curve, gearTierMoney: oldGear, budgetPerXp: 6.02 } });
  assert.deepEqual(explicit.rewardConfig.tierMoney, curve);
  assert.deepEqual(explicit.rewardConfig.gearTierMoney, oldGear);
  assert.notEqual(explicit.rewardConfig.tierMoney, curve, 'Offline cash curve aliases caller data');
  assert.notEqual(explicit.rewardConfig.gearTierMoney, oldGear, 'Offline gear curve aliases caller data');
  assert.deepEqual(oldGear, [1, 1.8, 3.2, 5.8, 10.5]);
  const route = explicit.routes[4], cfg = explicit.rewardConfig;
  const cashBudget = Math.max(cfg.minBudget, route.baseXp * cfg.budgetPerXp)
    * curve[4] * cfg.dangerMoney[route.mode];
  const gearBudget = Math.max(cfg.minBudget, route.baseXp * cfg.budgetPerXp)
    * oldGear[4] * cfg.dangerMoney[route.mode];
  const item = model.catalogs.itemCatalog.items.find(row => row.tier === 5
    && ['weapons', 'armor'].includes(row.category) && row.basePrice > cashBudget && row.basePrice <= gearBudget);
  assert.ok(item, 'Need a real priced item between independent cash and gear ceilings');
  for (const useGearCurve of [false, true]) {
    const s = model.createModel({ ...common, rewardConfigOverrides: { tierMoney: curve,
      gearTierMoney: useGearCurve ? oldGear : undefined, budgetPerXp: 6.02,
      dropChance: 1, dropChanceByTier: { 5: 1 } } });
    const config = s.rewardConfig;
    s.book = reward.attachCatalog(reward.normalizeState({}, config, model.START), model.catalogs.itemCatalog.items);
    reward.bootstrap(s.book, config, [{ id: item.id, qty: 1 }], 'boundary-probe', model.START);
    const actual = reward.attachCatalog(reward.normalizeState(structuredClone(s.book), config, model.START),
      model.catalogs.itemCatalog.items);
    const result = reward.awardActivity(actual, config, { eventId: `boundary_${useGearCurve}`, tier: 5,
      mode: route.mode, baseMarks: route.baseMarks, baseXp: route.baseXp, priceOf: id => model.items.get(id)?.basePrice || 0,
      random: () => 0, participants: [{ id: 'actual', contribution: 1 }] });
    model.drawRewardGear(s, s.routes[4], 1);
    assert.equal(s.gearReceived[4], useGearCurve ? 1 : 0);
    assert.equal(result.loot?.itemId || null, useGearCurve ? item.id : null);
    assert.equal(reward.stockCount(s.book, item.id), reward.stockCount(actual, item.id));
    assert.equal(s.hunter.get(item.id) || 0, useGearCurve ? 1 : 0);
    assert.equal(s.gearFractions[4], 0);
    assert.equal(result.budget, reward.activityMoneyBudget(config,
      { tier: 5, mode: route.mode, baseMarks: route.baseMarks }), 'Gear override changed cash calculation');
  }
}
for (const field of ['tierMoney', 'gearTierMoney']) for (const invalid of [[1, 2], [1, 2, 3, 4, NaN],
  [1, 2, 3, 4, 0], [1, 2, 3, 4, 101], 'curve']) {
  assert.throws(() => model.createModel({ ...common, rewardConfigOverrides: { [field]: invalid } }),
    /five finite production-range/);
}
assert.equal(JSON.stringify(model.config), before, 'Offline trial mutated default authored config');
console.log('Cohort money tiers OK: explicit gear curve and omitted-gear fallback match real awardActivity at an actual item-price boundary; cash is independent, stock and mean carry conserve, arrays are bounded and defaults stay unchanged.');
