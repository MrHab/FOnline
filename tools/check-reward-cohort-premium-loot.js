#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const reward = require('../src/server/reward-market');
const premium = require('../src/server/premium-rewards');
const culinary = require('../src/server/culinary');
const model = require('./simulate-reward-economy');
const clone = value => structuredClone(value);
const common = { name: 'premium-loot-contract', online: [100], premiumShare: 1,
  producerShare: .35, rareProducers: true, seed: 17 };
const priceOf = id => model.items.get(id)?.basePrice || 0;
const book = config => reward.attachCatalog(reward.normalizeState({}, config, model.START),
  model.catalogs.itemCatalog.items);
const initialConfig = JSON.stringify(model.config);
function gearSeed(eventId, ownerId, tier) {
  return { eventId, ownerId, namespace: 'ready-gear-chance', itemId: `gear_t${tier}` };
}
function eventInStratum(index, bin, owner, tier) {
  for (let attempt = 0; attempt < 100000; attempt++) {
    const eventId = `stratum_t${tier}_${index}_${attempt}`;
    if (Math.floor(premium.roll(gearSeed(eventId, owner, tier)) * 100) === bin) return eventId;
  }
  throw new Error('Unable to construct bounded stratified native hash sample');
}

// Exact mean/carry equivalence to native threshold decisions in a stratified
// hash sample. The sample deliberately covers phases, not real fight variance.
for (const tier of [1, 2, 3, 4, 5]) {
  const s = model.createModel(common), route = s.routes[tier - 1], config = s.rewardConfig;
  s.book = book(config);
  const budget = Math.max(config.minBudget, route.baseXp * config.budgetPerXp)
    * config.gearTierMoney[tier - 1] * config.dangerMoney[route.mode];
  const item = model.catalogs.itemCatalog.items.find(row => row.tier === tier
    && ['weapons', 'armor'].includes(row.category) && priceOf(row.id) <= budget && premium.eligibleItem(row));
  assert.ok(item);
  const actual = book(config), ordinary = book(config);
  for (const target of [s.book, actual, ordinary]) reward.bootstrap(target, config,
    [{ id: item.id, qty: 100 }], 'contract', model.START);
  const chance = reward.dropChanceForTier(config, tier), bonusChance = premium.bonusChance(chance,
    { lootMultiplier: 1.5, participation: 1, share: 1 });
  assert.equal(bonusChance, chance * .5);
  if (tier === 5) assert.equal(chance + bonusChance, .03, 'All-premium T5 mean must be2%+1%, not4.5%');
  const numerator = Math.round(chance * 100), bonusNumerator = Math.round(bonusChance * 100);
  let events = 0, base = 0, bonus = 0;
  for (const count of [37, 41, 22]) {
    for (let i = 0; i < count; i++) {
      const index = events++, owner = `phase_actor_t${tier}`;
      const phase = (99.5 - index * numerator % 100) / 100;
      const bonusPhase = (99.5 - index * bonusNumerator % 100) / 100;
      const eventId = eventInStratum(index, Math.floor(bonusPhase * 100), owner, tier);
      const input = { eventId, tier, mode: route.mode, baseMarks: route.baseMarks,
        baseXp: route.baseXp, now: model.START, random: () => phase, priceOf,
        participants: [{ id: owner, contribution: 1, marksMultiplier: 1.5, xpMultiplier: 1.5, lootMultiplier: 1.5 }] };
      const result = reward.awardActivity(actual, config, input);
      const legacy = reward.awardActivity(ordinary, config, { ...input,
        participants: input.participants.map(row => ({ ...row, lootMultiplier: 1 })) });
      if (result.loot) base++;
      bonus += result.awards[0].bonusLoot.loot.reduce((n, row) => n + row.qty, 0);
      assert.deepEqual(result.loot, legacy.loot, 'Independent bonus hash changed the shared base draw');
      for (const field of ['marks', 'xp', 'baseMarks', 'baseXp']) assert.equal(result.awards[0][field], legacy.awards[0][field]);
      assert.equal(result.funding, legacy.funding, 'Bonus added procurement funding');
    }
    model.drawRewardGear(s, route, count, count);
    assert.equal(s.premiumLoot.gear.base.wanted[tier - 1], base);
    assert.equal(s.premiumLoot.gear.bonus.wanted[tier - 1], bonus);
    assert.equal(s.gearReceived[tier - 1], base + bonus);
    assert.equal(reward.stockCount(s.book, item.id), reward.stockCount(actual, item.id));
  }
  assert.equal(base, numerator); assert.equal(bonus, bonusNumerator);
  assert.equal(actual.metrics.funded, ordinary.metrics.funded);
  assert.equal(actual.metrics.issued, ordinary.metrics.issued);
}

// Native deterministic quantities are identical to the exercised model event
// adapter; world flow includes base and bonus once, without unsold valuation.
{
  const s = model.createModel(common), route = s.routes[2], config = s.rewardConfig;
  const rows = culinary.trophyLoot(model.catalogs.culinaryConfig, route.species, route.tier, 1);
  const actual = book(config); let bonus = 0;
  for (let i = 0; i < 100; i++) {
    const eventId = `cohort_h0_t3_k${i}`, ownerId = 'premium_t3';
    const result = reward.awardActivity(actual, config, { eventId, tier: 3, mode: route.mode,
      baseMarks: route.baseMarks, baseXp: route.baseXp, now: model.START, allowGear: false,
      naturalLoot: rows, premiumNaturalLoot: rows,
      participants: [{ id: ownerId, contribution: 1, lootMultiplier: 1.5 }] });
    const expected = premium.bonusLootRows(rows, { eventId, ownerId, namespace: 'activity-natural',
      lootMultiplier: 1.5, share: 1, participation: 1 }, id => model.items.get(id));
    assert.deepEqual(result.awards[0].bonusLoot.loot, expected);
    bonus += expected.reduce((n, row) => n + row.qty, 0);
  }
  model.receiveTrophies(s, route, 100, 100);
  assert.ok(bonus > 0 && bonus < 100);
  for (const row of rows) {
    assert.equal(s.premiumLoot.natural[row.id].base, 100);
    assert.equal(s.premiumLoot.natural[row.id].bonus, bonus);
    assert.equal(s.book.itemFlows.byItem[row.id].world, actual.itemFlows.byItem[row.id].world);
    assert.equal(s.hunter.get(row.id), 100 + bonus);
  }
}

// Whole manufactured bonus keeps the exact stocked runtime ID/condition/mods;
// replay/restart and empty stock cannot mint a second manufactured item.
{
  const config = model.config, route = model.routeProfiles[4], actual = book(config), ownerId = 'instance_actor';
  const budget = route.baseXp * config.budgetPerXp * config.gearTierMoney[4] * config.dangerMoney[route.mode];
  const item = model.catalogs.itemCatalog.items.find(row => row.tier === 5 && row.category === 'weapons'
    && priceOf(row.id) <= budget && premium.eligibleItem(row));
  const record = { id: 'ui_premium_contract', itemRuntimeId: 'ui_premium_contract', baseId: item.id,
    condition: 100, weaponMods: { barrel: 'fixture' } };
  reward.bootstrap(actual, config, [{ id: item.id, qty: 1, records: [record] }], 'instance', model.START);
  const eventId = eventInStratum(0, 0, ownerId, 5);
  const input = { eventId, tier: 5, mode: route.mode, baseMarks: route.baseMarks, baseXp: route.baseXp,
    now: model.START, random: () => 1, priceOf, participants: [{ id: ownerId, contribution: 1, lootMultiplier: 1.5 }] };
  const result = reward.awardActivity(actual, config, input), extra = result.awards[0].bonusLoot;
  assert.equal(result.loot, null); assert.deepEqual(extra.loot, [{ id: item.id, qty: 1 }]);
  assert.deepEqual(extra.itemRuntimeRecords[item.id], [record]); assert.deepEqual(extra.itemConditions[item.id], [100]);
  assert.equal(reward.stockCount(actual, item.id), 0);
  const missingBefore = actual.metrics.missing;
  const restarted = reward.attachCatalog(reward.normalizeState(clone(actual), config, model.START), model.catalogs.itemCatalog.items);
  assert.deepEqual(reward.awardActivity(restarted, config, input), { ...result, replay: true });
  const next = { ...input, eventId: eventInStratum(1, 0, ownerId, 5) };
  const empty = reward.awardActivity(restarted, config, next);
  assert.deepEqual(empty.awards[0].bonusLoot.loot, []); assert.equal(restarted.metrics.missing, missingBefore + 1);
  assert.equal(restarted.itemFlows.byItem[item.id].world, 0, 'Bonus manufactured item was minted as world loot');
}

// Supply bonus is additional personal stock withdrawal, never a multiplier on
// commerce, never fractional physical stock, and never funding permission.
{
  const config = model.config, actual = book(config), ownerId = 'supply_actor';
  reward.bootstrap(actual, config, [{ id: 'ammo9', qty: 4 }], 'supply', model.START);
  let eventId;
  for (let i = 0; i < 100; i++) {
    const candidate = `supply_${i}`;
    if (premium.bonusQuantity(3, { eventId: candidate, ownerId, namespace: 'activity-supply', itemId: 'ammo9',
      lootMultiplier: 1.5 }) === 2) { eventId = candidate; break; }
  }
  assert.ok(eventId);
  const result = reward.awardActivity(actual, config, { eventId, tier: 1, baseMarks: 0, baseXp: 0,
    now: model.START, allowGear: false, supplies: [{ id: 'ammo9', qty: 3 }],
    participants: [{ id: ownerId, contribution: 1, lootMultiplier: 1.5 }] });
  assert.deepEqual(result.supplies, [{ id: 'ammo9', qty: 3 }]);
  assert.deepEqual(result.awards[0].bonusLoot.loot, [{ id: 'ammo9', qty: 1 }]);
  assert.equal(reward.stockCount(actual, 'ammo9'), 0); assert.equal(actual.metrics.missing, 1);
  assert.equal(result.funding, 0); assert.equal(actual.itemFlows.byItem.ammo9.world, 0);
}

assert.equal(premium.bonusChance(.02, { lootMultiplier: 1.5, share: .25, participation: .8 }), .002);
assert.equal(premium.bonusChance(.02, { lootMultiplier: 1, share: 1 }), 0);
for (const value of [0, .5, 1.5001, NaN, Infinity, '1.5'])
  assert.throws(() => model.createModel({ ...common, premiumLootMultiplier: value }), /Invalid premium/);
assert.equal(JSON.stringify(model.config), initialConfig, 'Model option mutated authored reward config');

// Small paired sanity verifies exercised actual flows/control and existing
// gather bonus stay coherent. No24h calibration is run by this check.
const paired = [1, 1.5].map(premiumLootMultiplier => model.simulate({ ...common, premiumShare: .5,
  name: `premium-sanity:${premiumLootMultiplier}`, online: [100, 100, 100], premiumLootMultiplier,
  rewardBudgetControl: { mode: 'simulation', live: true } }));
for (const result of paired) {
  assert.equal(result.money.difference, 0); assert.equal(result.items.difference, 0);
  assert.equal(result.restartedWithoutReseed, false, 'Three-hour sanity does not reach the24h restart checkpoint');
  assert.equal(result.budgetControl.ownerSidecars.capacityLosses, 0);
  assert.equal(result.parameters.premiumLootMultiplier, result === paired[0] ? 1 : 1.5);
  assert.equal(result.series[0].production.gatherBudget, 35 * 90 * 1.25);
}
assert.ok(paired[0].premiumLoot.gear.bonus.wanted.every(value => value === 0));
assert.ok(Object.values(paired[0].premiumLoot.natural).every(row => row.bonus === 0));
assert.ok(Object.values(paired[1].premiumLoot.natural).some(row => row.bonus > 0));
console.log(JSON.stringify({ status: 'PASS', nativeTier5Mean: { base: .02, bonusAllPremium: .01, total: .03 },
  stratifiedThresholdsAndPartialCarry: true, nativeWholeQuantity: true, nativeStockedInstanceReplay: true,
  gatherPremiumAppliedOnce: true, sanity: paired.map(row => ({ multiplier: row.parameters.premiumLootMultiplier,
    completion: row.completedActivityFraction, netMoney: row.money.netMoneyAdded, cashGap: row.money.difference,
    itemGap: row.items.difference, restart: row.restartedWithoutReseed })) }));
