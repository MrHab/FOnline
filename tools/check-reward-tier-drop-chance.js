#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const market = require('../src/server/reward-market');
const copy = value => JSON.parse(JSON.stringify(value));
const items = Array.from({ length: 5 }, (_, index) => ({ id: `gear_t${index + 1}`, tier: index + 1,
  category: 'weapons', basePrice: 1, conditionMode: 'runtime' }));
const record = { id: 'ui_gear_t5_one', baseId: 'gear_t5', condition: 100, loaded: 2, weaponMods: {} };
const config = market.normalizeConfig({ dropChance: .4, dropChanceByTier: { 5: .05 }, startingTreasury: 0 });

function create(rules = config, quantity = 2) {
  const state = market.attachCatalog(market.normalizeState({}, rules, 1000), items);
  if (quantity) market.bootstrap(state, rules, items.map(item => ({ id: item.id, qty: quantity,
    ...(item.tier === 5 ? { records: [record] } : {}) })), 'fixture', 1000);
  return state;
}
function input(eventId, tier, roll, extra = {}) {
  return { eventId, tier, now: 2000, baseMarks: 20, baseXp: 10, mode: 'pve',
    priceOf: () => 1, participants: [{ id: 'solo', contribution: 1 }], random: () => roll, ...extra };
}
function trial(rules, tier, roll, expectedDrop, extra = {}) {
  const state = create(rules), flow = copy(state.itemFlows), before = items.map(item => market.stockCount(state, item.id));
  const result = market.awardActivity(state, rules, input('fixture', tier, roll, extra));
  assert.equal(Boolean(result.loot), expectedDrop, `T${tier}, roll ${roll}, participation ${extra.participationShare ?? 1}`);
  assert.deepEqual(copy(state.itemFlows), flow, 'Gear transfer changed creation/destruction counters');
  items.forEach((item, index) => assert.equal(market.stockCount(state, item.id)
    + (result.loot?.itemId === item.id ? 1 : 0), before[index], 'Reward stock was not conserved'));
  assert.equal(state.dropped, expectedDrop ? 1 : 0);
  if (expectedDrop) {
    assert.equal(result.loot.itemId, `gear_t${tier}`, 'A tier override changed the eligible gear tier');
    if (tier === 5) assert.deepEqual(result.loot.record, record, 'The actual warehouse instance was replaced');
  }
  return { state, result };
}

// Only authored overrides are retained. Existing spread-config callers can
// still force the global chance for tiers which have no explicit override.
{
  const legacy = market.normalizeConfig({ dropChance: .7 });
  assert.equal(Object.hasOwn(legacy, 'dropChanceByTier'), false);
  for (let tier = 1; tier <= 5; tier++) {
    assert.equal(market.dropChanceForTier(legacy, tier), .7);
    assert.equal(market.dropChanceForTier({ ...legacy, dropChance: 1 }, tier), 1);
  }
  assert.deepEqual(config.dropChanceByTier, { 5: .05 });
  assert(Object.isFrozen(config)); assert(Object.isFrozen(config.dropChanceByTier));
  assert.throws(() => { config.dropChanceByTier[5] = 1; }, TypeError);
  const authored = { 5: .2 }, normalized = market.normalizeConfig({ dropChanceByTier: authored });
  authored[5] = .9; assert.equal(market.dropChanceForTier(normalized, 5), .2);
  const sanitized = market.normalizeConfig({ dropChance: .6,
    dropChanceByTier: { 0: .1, 1: -1, 2: 2, 3: 'bad', 5: .2, 6: .3, '05': .8 } });
  assert.deepEqual(sanitized.dropChanceByTier, { 1: 0, 2: 1, 5: .2 });
  assert.equal(market.dropChanceForTier(sanitized, 3), .6);
  assert.equal(market.dropChanceForTier({ ...config, dropChance: 1 }, 4), 1);
  assert.equal(market.dropChanceForTier({ ...config, dropChance: 1 }, 5), .05);
}

for (let tier = 1; tier <= 4; tier++) {
  assert.equal(market.dropChanceForTier(config, tier), .4);
  trial(config, tier, .4 - Number.EPSILON, true);
  trial(config, tier, .4, false);
}
assert.equal(market.dropChanceForTier(config, 5), .05);
trial(config, 5, .05 - Number.EPSILON, true);
trial(config, 5, .05, false);
trial(config, 5, .2, false);

// Strict RNG comparison and participation multiplication retain the previous
// probability contract, including exactly zero and exactly one.
trial(market.normalizeConfig({ dropChance: 1, dropChanceByTier: { 5: 0 } }), 5, 0, false);
trial(market.normalizeConfig({ dropChance: 0, dropChanceByTier: { 5: 1 } }), 5, 0, true);
trial(market.normalizeConfig({ dropChanceByTier: { 5: 1 } }), 5, 1 - Number.EPSILON, true);
trial(market.normalizeConfig({ dropChanceByTier: { 5: 1 } }), 5, 1, false);
trial(config, 5, .025 - Number.EPSILON, true, { participationShare: .5 });
trial(config, 5, .025, false, { participationShare: .5 });
trial(config, 5, 0, false, { participationShare: 0 });
trial(config, 1, .2 - Number.EPSILON, true, { participationShare: .5 });
trial(config, 1, .2, false, { participationShare: .5 });

// Premium affects the same cash/XP shares; it cannot increase gear probability
// or physical quantity. Gear win/loss has no influence on funding or cash.
{
  const participants = [{ id: 'solo', contribution: 1, marksMultiplier: 1.5, xpMultiplier: 1.5 }];
  const ordinary = trial(config, 5, .049, true);
  const premium = trial(config, 5, .049, true, { participants });
  const missed = trial(config, 5, .05, false, { participants });
  assert.deepEqual(premium.result.loot, ordinary.result.loot);
  assert.equal(premium.result.awards[0].marks, Math.floor(ordinary.result.awards[0].marks * 1.5));
  assert.equal(premium.result.awards[0].xp, Math.floor(ordinary.result.awards[0].xp * 1.5));
  assert.deepEqual(missed.result.awards, premium.result.awards);
  assert.equal(missed.result.budget, premium.result.budget); assert.equal(missed.result.funding, premium.result.funding);
  assert.equal(missed.state.treasury, premium.state.treasury);
  for (const field of ['issued', 'funded', 'premium', 'pendingIssued', 'pendingPremium'])
    assert.equal(missed.state.metrics[field], premium.state.metrics[field]);
  trial(config, 5, .05, false, { participants });
}

// Retained successful and unsuccessful receipts survive config edits and JSON
// restart. Neither changed probabilities nor new RNG can reroll the event.
for (const won of [false, true]) {
  const rules = market.normalizeConfig({ dropChanceByTier: { 5: won ? 1 : 0 } });
  const changed = market.normalizeConfig({ dropChanceByTier: { 5: won ? 0 : 1 } });
  const { state, result } = trial(rules, 5, 0, won);
  const before = copy(state), neverRoll = () => { throw new Error('Receipt replay rerolled gear'); };
  const replay = market.awardActivity(state, changed, input('fixture', 5, 0, { random: neverRoll }));
  assert.deepEqual(replay, { ...result, replay: true }); assert.deepEqual(copy(state), before);
  const restored = market.attachCatalog(market.normalizeState(copy(state), changed, 2000), items), persisted = copy(restored);
  assert.deepEqual(market.awardActivity(restored, changed, input('fixture', 5, 0, { random: neverRoll })), replay);
  assert.deepEqual(copy(restored), persisted);
}

// Missing stock only records unmet demand. Even a guaranteed roll cannot
// manufacture gear or substitute a different tier.
{
  const certain = market.normalizeConfig({ dropChanceByTier: { 5: 1 } });
  const empty = create(certain, 0), missed = market.awardActivity(empty, certain, input('empty', 5, 0));
  assert.equal(missed.loot, null); assert.equal(empty.metrics.missing, 1); assert.equal(empty.dropped, 0);
  assert.deepEqual(empty.stock, {});
  assert.equal(Object.keys(empty.itemFlows.byItem).length, 0);
  const onlyLower = create(certain, 0); market.bootstrap(onlyLower, certain, [{ id: 'gear_t4', qty: 1 }], 'lower', 1000);
  assert.equal(market.awardActivity(onlyLower, certain, input('no-tier-fallback', 5, 0)).loot, null);
  assert.equal(market.stockCount(onlyLower, 'gear_t4'), 1);
}

// Guaranteed authored rewards and direct warehouse draws do not use activity
// drop chances, including an explicit zero override.
{
  const zero = market.normalizeConfig({ dropChance: 0, dropChanceByTier: { 5: 0 } });
  const state = create(zero), flows = copy(state.itemFlows);
  const direct = market.takeLoot(state, zero, 1, () => 1, { tier: 5, random: () => 0, now: 2000 });
  assert.equal(direct.itemId, 'gear_t5'); assert.deepEqual(direct.record, record);
  const authored = market.drawAuthoredLoot(state, zero, [{ id: 'gear_t5', qty: 1 }], { now: 2000 });
  assert.deepEqual(authored.loot, [{ id: 'gear_t5', qty: 1 }]);
  assert.equal(market.stockCount(state, 'gear_t5'), 0); assert.deepEqual(copy(state.itemFlows), flows);
  const noGear = market.awardActivity(state, zero, input('allowGear-false', 4, 0,
    { allowGear: false, random: () => { throw new Error('Disabled gear rolled RNG'); } }));
  assert.equal(noGear.loot, null); assert.equal(market.stockCount(state, 'gear_t4'), 2);
}

console.log('Reward tier drop chance OK: frozen explicit tier overrides/global fallback, T1–4 unchanged, T5 thresholds 0/1 and participation, finite stock/instance conservation, premium and cash/XP/funding unchanged, retained receipt replay/restart, empty warehouse and unconditional direct/authored draws.');
