#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const market = require('../src/server/reward-market');
const tiers = require('../src/server/kromka-tiers');
const { productionDefinitions } = require('./analyze-item-money-balance');

const ROOT = path.resolve(__dirname, '..'), NOW = 1000;
const oldCurve = [1, 1.8, 3.2, 5.8, 10.5];
const copy = value => JSON.parse(JSON.stringify(value));
const normalize = extra => market.normalizeConfig({ tierMoney: oldCurve, ...extra });
const fixtureItems = [{ id: 'gear', tier: 3, basePrice: 800, category: 'weapons', conditionMode: 'runtime' },
  { id: 't5gear', tier: 5, basePrice: 1, category: 'armor', conditionMode: 'shared' }];
function book(config, items = fixtureItems) {
  const stock = Object.fromEntries(items.map(item => [item.id, [{ qty: 2, c: 100, t: NOW, source: 'fixture' }]]));
  return market.attachCatalog(market.normalizeState({ treasury: 100, stock }, config, NOW), items);
}
function input(extra = {}) {
  return { eventId: 'gear_budget', baseMarks: 100, baseXp: 100, tier: 3, mode: 'pvp', now: NOW,
    participants: [{ id: 'a', contribution: 1 }, { id: 'b', contribution: 2, marksMultiplier: 1.5, xpMultiplier: 1.5 }],
    priceOf: id => fixtureItems.find(item => item.id === id)?.basePrice || 0, random: () => 0, ...extra };
}
function cash(result) {
  return { budget: result.budget, funding: result.funding, awards: result.awards };
}

for (const gearTierMoney of [undefined, null]) {
  const config = normalize({ gearTierMoney, tierMoney: [.25, 2, 200, NaN, 5] });
  assert.deepEqual(config.gearTierMoney, config.tierMoney, 'unset gear curve uses the normalized cash curve');
  assert.notEqual(config.gearTierMoney, config.tierMoney, 'normalization does not alias mutable arrays');
}
assert.deepEqual(normalize({ gearTierMoney: [2, undefined, -1, 200, NaN] }).gearTierMoney, [2, 1.8, .1, 100, 10.5]);
const authoredGear = [...oldCurve], independent = normalize({ gearTierMoney: authoredGear });
authoredGear[0] = 99;
assert.equal(independent.gearTierMoney[0], 1, 'normalized curve does not retain authored array alias');

// An old config object without the new property behaves exactly like the
// normalized fallback, including the awarded physical item and cash rounding.
{
  const config = normalize({ dropChance: 1 }), oldShape = { ...config };
  delete oldShape.gearTierMoney;
  const a = book(config), b = book(oldShape);
  assert.deepEqual(market.awardActivity(a, config, input()), market.awardActivity(b, oldShape, input()));
  assert.deepEqual(copy(a), copy(b));
}

// A cash-only cut must not remove the already-affordable tier-three item.
// Changing only the gear curve has no effect on XP, funding or personal cash.
{
  const original = normalize({ dropChance: 1, gearTierMoney: oldCurve });
  const cut = normalize({ dropChance: 1, tierMoney: oldCurve.map(n => n * .25), gearTierMoney: oldCurve });
  const tied = normalize({ dropChance: 1, tierMoney: cut.tierMoney });
  const a = book(original), b = book(cut), c = book(tied);
  const oldResult = market.awardActivity(a, original, input());
  const cutResult = market.awardActivity(b, cut, input());
  const tiedResult = market.awardActivity(c, tied, input());
  assert.equal(oldResult.loot.itemId, 'gear'); assert.deepEqual(cutResult.loot, oldResult.loot);
  assert.equal(tiedResult.loot, null, 'fixture detects accidental use of the cash curve for gear');
  assert.ok(cutResult.budget < oldResult.budget);
  assert.deepEqual(cutResult.awards.map(row => row.xp), oldResult.awards.map(row => row.xp));
  assert.deepEqual(cash(tiedResult), cash(cutResult), 'gear eligibility never changes a monetary/XP result');
  for (const field of ['issued', 'premium', 'funded', 'pendingIssued', 'pendingPremium', 'burned'])
    assert.equal(b.metrics[field], c.metrics[field]);
  assert.equal(b.treasury, c.treasury);
  assert.equal(market.stockCount(b, 'gear'), 1);
}

// Existing successful/missed and deferred receipts retain their exact old
// shares/instance after both curves, prices and chance change, including restart.
for (const deferred of [false, true]) for (const won of [false, true]) {
  const original = normalize({ dropChance: won ? 1 : 0, gearTierMoney: oldCurve });
  const changed = normalize({ dropChance: 0, tierMoney: [.1, .1, .1, .1, .1], gearTierMoney: [.1, .1, .1, .1, .1] });
  const state = book(original), result = market.awardActivity(state, original, input({ deferPayment: deferred }));
  const never = () => { throw new Error('Old receipt must not reroll'); };
  for (const target of [state, market.attachCatalog(market.normalizeState(copy(state), changed, NOW + 1),
    fixtureItems.map(item => ({ ...item, basePrice: item.basePrice * 10 })))]) {
    const before = copy(target);
    assert.deepEqual(market.awardActivity(target, changed, input({ random: never })), { ...result, replay: true });
    assert.deepEqual(copy(target), before, 'replay changes neither retained liability nor stock');
  }
  if (deferred) {
    for (const award of result.awards) market.recordDeferredPayment(state, award);
    assert.equal(state.metrics.pendingIssued, 0);
    assert.equal(state.metrics.issued, result.awards.reduce((sum, row) => sum + row.marks, 0));
    const before = copy(state);
    assert.deepEqual(market.awardActivity(state, changed, input({ random: never })), { ...result, replay: true });
    assert.deepEqual(copy(state), before);
  }
}
{
  const config = normalize({ dropChance: 1 }), state = book(config);
  const staged = market.stageTransaction(state, ['gear'], { deferReceipts: true });
  const result = market.awardActivity(staged, config, input({ deferPayment: true }));
  assert.deepEqual(market.awardActivity(staged, normalize({ gearTierMoney: [.1, .1, .1, .1, .1] }),
    input({ random: () => { throw new Error('Pending receipt rerolled'); } })), { ...result, replay: true });
}

// The two-percent T5 roll remains independent of the monetary curve and
// premium. Eligibility increases do not increase frequency or create stock.
for (const [roll, won] of [[.02 - Number.EPSILON, true], [.02, false]]) {
  const config = normalize({ tierMoney: [.1, .1, .1, .1, .1], gearTierMoney: oldCurve,
    budgetPerXp: 6.02, dropChanceByTier: { 5: .02 } });
  const state = book(config);
  const result = market.awardActivity(state, config, input({ tier: 5, random: () => roll }));
  assert.equal(Boolean(result.loot), won); assert.equal(market.dropChanceForTier(config, 5), .02);
  assert.equal(market.stockCount(state, 't5gear'), won ? 1 : 2);
}

// Reuse the bounded production-definition reader, never its cohort/main run.
// For every real rewarded species/tier route, each formerly affordable item
// must actually be drawable at its new price with the selected common scalar.
const raw = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json'), 'utf8'));
const current = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const legacy = tiers.readTieredCatalogs(path.join(ROOT, 'data'), { legacyPricing: true });
const currentItems = new Map(current.itemCatalog.items.map(item => [item.id, item]));
const definitions = productionDefinitions(fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8'),
  JSON.parse(fs.readFileSync(path.join(ROOT, 'data/mutants.json'), 'utf8')).types);
const baseline = normalize({ ...raw.rewardMarket, tierMoney: oldCurve, gearTierMoney: oldCurve,
  speciesMarks: { ...raw.rewardMarket.speciesMarks, dustling: 18, gari: 18, fold: 60 }, budgetPerXp: 2, minBudget: 15 });
const candidate = normalize({ ...baseline, tierMoney: oldCurve.map(n => n * .25), gearTierMoney: oldCurve, budgetPerXp: 6.02 });
const modes = ['pve', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack'];
let routes = 0, retainedIds = 0, requiredCoefficient = 0;
for (const enemy of definitions.enemies) {
  const species = enemy.creatureTypeId || 'raider';
  if (!market.baseActivityMarks(baseline, { kind: species === 'raider' ? 'enemy' : 'mutant', creatureTypeId: species })) continue;
  for (const tier of current.config.enemies.species[species]?.tiers || [1]) {
    routes++;
    const mode = modes[tier - 1], scale = baseline.gearTierMoney[tier - 1] * baseline.dangerMoney[mode];
    // spawnServerEnemy passes the rounded, scaled actual actor XP to rewards.
    // Both old and new price comparisons must see that same production input.
    const baseXp = Math.max(0, Math.round(Number(enemy.xp || 0)
      * tiers.enemyTierScale(current.config, species, tier).xp));
    const oldBudget = Math.max(baseline.minBudget, baseXp * baseline.budgetPerXp) * scale;
    const eligible = legacy.itemCatalog.items.filter(item => item.tier === tier
      && ['weapons', 'armor'].includes(item.category) && item.basePrice <= oldBudget);
    for (const oldItem of eligible) {
      const item = currentItems.get(oldItem.id);
      assert.ok(item, `new catalog lost ${oldItem.id}`);
      requiredCoefficient = Math.max(requiredCoefficient, item.basePrice / (baseXp * scale));
      const state = book(candidate, [item]);
      const result = market.awardActivity(state, candidate, input({ eventId: `${species}_${tier}_${item.id}`,
        tier, mode, baseXp, priceOf: id => currentItems.get(id)?.basePrice || 0 }));
      assert.equal(result.loot?.itemId, item.id, `${species} T${tier}: formerly eligible ${item.id} is no longer drawable`);
      assert.equal(market.stockCount(state, item.id), 1);
      retainedIds++;
    }
  }
}
assert.equal(routes, 27, 'every current rewarded route participates in the compatibility check');
assert.ok(requiredCoefficient <= 6.02, `selected common scalar is too small: ${requiredCoefficient}`);
assert.equal(market.dropChanceForTier(candidate, 5), .02);
console.log(JSON.stringify({ routes, retainedIds, requiredCoefficient, selectedCoefficient: 6.02,
  oldGearCurve: oldCurve, cashCutFixture: candidate.tierMoney, t5Chance: market.dropChanceForTier(candidate, 5) }));
console.log('Reward gear budget OK: fallback compatibility, separate cash/gear curves, retained real item IDs, receipts/deferred replay, and unchanged T5 frequency.');
