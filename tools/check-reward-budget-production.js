#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const p = require('../src/server/reward-budget-production');
const telemetry = require('../src/server/reward-budget-telemetry');
const control = require('../src/server/reward-budget-control');
const reward = require('../src/server/reward-market');
const tiers = require('../src/server/kromka-tiers');
const { loadWorldEconomy } = require('../src/server/world-economy');
const NOW = 1800000000000, clone = value => structuredClone(value);
const config = loadWorldEconomy('data/kromka/economy.json').blackMarket;
const catalogs = tiers.readTieredCatalogs('data');
const profile = p.buildCombatProfile({ items: catalogs.itemCatalog.items });
assert.equal(profile.profileKey, 'combat-v1'); assert.equal(profile.profile.resources.length, 38);
assert.ok(profile.profile.resources.includes('ammo9') && profile.profile.resources.includes('meal_rykhlyakT5'));
assert.deepEqual(profile.profile.minimumQtyMicros, {}); assert.equal(profile.profile.allowNoUse, false);
const telemetryConfig = telemetry.normalizeConfig({ profiles: { [profile.profileKey]: profile.profile } });
assert.equal(telemetryConfig.profiles['combat-v1'].resources.length, 38);
assert.throws(() => p.buildCombatProfile({ items: Array.from({ length: 65 }, (_, i) => ({ id: `aid_${i}`, category: 'aid' })) }), /bound/);
assert.throws(() => telemetry.normalizeConfig({ profiles: { tooMany: { resources: Array.from({ length: 65 }, (_, i) => `r${i}`) } } }), /bound/);

const routeOptions = { family: 'mutant', species: 'dustling', tier: 1, mode: 'pve',
  knownFamilies: new Set(['mutant', 'quest', 'worldTask']), knownSpecies: new Set(['dustling']), knownQuestIds: new Set(['known_quest']) };
const route = p.routeContext(routeOptions);
assert.equal(route.ok, true); assert.equal(route.profileKey, 'combat-v1');
assert.notEqual(p.routeContext({ ...routeOptions, mode: 'pvpBlack' }).routeKey, route.routeKey);
assert.equal(p.routeContext({ ...routeOptions, species: 'unknown' }).reason, 'activity-species-unregistered');
assert.equal(p.routeContext({ ...routeOptions, family: 'unknown' }).ok, false);
assert.equal(p.routeContext({ ...routeOptions, family: 'quest', questId: 'known_quest' }).ok, true);
assert.equal(p.routeContext({ ...routeOptions, family: 'quest', questId: 'unknown' }).ok, false);
assert.equal(p.routeContext({ ...routeOptions, tier: 6 }).ok, false);
// Canonical route IDs fit the bounded telemetry IDs even for long quest IDs.
const long = 'q'.repeat(150);
const longRoute = p.routeContext({ ...routeOptions, family: 'quest', species: undefined, questId: long, knownQuestIds: new Set([long]) });
assert.ok(longRoute.ok && longRoute.routeKey.length <= 160);

function offer(id, qty, price, sourceId = `${id}_offer`, extra = {}) {
  return { id, qty, unitAsk: price, sourceId, kind: 'auction', sourceRevision: 1, quoteAt: NOW,
    quoteExpiresAt: NOW + 60000, executable: true, condition: 100, ...extra };
}
function maker(id, inputs = { ore: 1 }, outputQty = 1, fee = 1) {
  return { id, recipe: { id: `${id}_recipe`, inputs, output: { id, qty: outputQty } }, outputQty,
    stationQuote: { sourceId: 'actual_station', sourceRevision: 1, quoteAt: NOW,
      quoteExpiresAt: NOW + 60000, accessible: true, fee },
    saleFeesOf: ({ gross }) => ({ setupFee: 0, tax: Math.floor(gross * .1) }) };
}
function quote(extra = {}) {
  return p.quoteSupplies({ demand: [{ id: 'ammo9', qty: 3 }],
    offers: [offer('ammo9', 3, 10)], inputOffers: [offer('ore', 20, 2)],
    makers: [maker('ammo9')], now: NOW, ...extra });
}
{
  const input = { demand: [{ id: 'ammo9', qty: 5 }], owned: [{ id: 'ammo9', qty: 2, condition: 100 }],
    offers: [offer('ammo9', 1, 9, 'cheap'), offer('ammo9', 2, 12, 'expensive'),
      offer('ammo9', 100, 1, 'expired', { quoteExpiresAt: NOW })],
    inputOffers: [offer('ore', 5, 2)], makers: [maker('ammo9')], now: NOW };
  // Function inputs contain a pure fee callback; compare all data around it.
  const before = JSON.stringify(input), result = p.quoteSupplies(input);
  assert.equal(JSON.stringify(input), before);
  assert.equal(result.unresolvedItems.length, 0); assert.equal(result.supplies[0].unitAsk, 12);
  assert.equal(result.supplies[0].offerQty, 3); assert.equal(result.supplies[0].ownedQty, 2);
  assert.equal(result.supplies[0].makerUnitCostMicros, 3000000);
  assert.equal(result.supplies[0].makerNetPriceMicros, 10800000);
  assert.equal(result.allocations[0].inputs[0].qty, 5);
  assert.ok(result.supplies[0].quoteExpiresAt > NOW);
  const changedFee = { ...input, makers: input.makers.map(row => ({ ...row,
    stationQuote: { ...row.stationQuote, fee: row.stationQuote.fee + 1 } })) };
  assert.notEqual(p.quoteSupplies(changedFee).supplies[0].sourceId, result.supplies[0].sourceId,
    'Same station revision aliased a changed actual fee/cost proof');
  assert.equal(quote({ offers: [offer('ammo9', 2, 10)] }).unresolvedItems[0].reason, 'supply-unavailable');
  assert.equal(quote({ owned: [{ id: 'ammo9', qty: 1, condition: 50 }], offers: [offer('ammo9', 2, 10)] }).unresolvedItems[0].reason, 'supply-unavailable');
  assert.equal(quote({ offers: [offer('ammo9', 3, 10, 'private', { executable: false })] }).unresolvedItems[0].reason, 'supply-unavailable');
  assert.equal(quote({ inputOffers: [offer('ore', 20, 100)] }).unresolvedItems[0].reason, 'maker-unprofitable');
  assert.equal(quote({ inputOffers: [] }).unresolvedItems[0].reason, 'maker-input-unavailable');
  assert.equal(quote({ unresolvedItems: ['ore'] }).unresolvedItems[0].reason, 'maker-input-source-unconfirmed');
  const noStation = maker('ammo9'); noStation.stationQuote.accessible = false;
  assert.equal(quote({ makers: [noStation] }).unresolvedItems[0].reason, 'maker-station-unconfirmed');
  const unknownFee = maker('ammo9'); delete unknownFee.saleFeesOf;
  assert.equal(quote({ makers: [unknownFee] }).unresolvedItems[0].reason, 'maker-sale-fees-unconfirmed');
  assert.equal(quote({ offers: [], owned: [{ id: 'ammo9', qty: 1000, condition: 100 }] }).unresolvedItems[0].reason, 'supply-quote-unconfirmed');
}

// The same raw input order cannot finance two recipes or be counted twice by
// repeated market views. Failed recipes release their local candidate proof.
{
  const shared = offer('ore', 2, 2, 'same_order');
  const result = p.quoteSupplies({ demand: [{ id: 'ammo9', qty: 2 }, { id: 'medkit', qty: 2 }],
    offers: [offer('ammo9', 2, 10), offer('medkit', 2, 10)], inputOffers: [shared, { ...shared }],
    makers: [maker('ammo9'), maker('medkit')], now: NOW });
  assert.deepEqual(result.supplies.map(row => row.id), ['ammo9']);
  assert.deepEqual(result.unresolvedItems, [{ id: 'medkit', reason: 'maker-input-unavailable' }]);
  assert.equal(result.allocations[0].inputs.reduce((n, row) => n + row.qty, 0), 2);
  const conflict = quote({ inputOffers: [shared, { ...shared, qty: 100 }] });
  assert.equal(conflict.unresolvedItems[0].reason, 'maker-input-source-unconfirmed');
  // One market order is a single stock even when used as both a finished
  // demand and another recipe's input. The proof cannot double-book it.
  const ore = offer('ore', 3, 2, 'cross_use');
  const cross = p.quoteSupplies({ demand: [{ id: 'ammo9', qty: 2 }, { id: 'ore', qty: 2 }],
    offers: [offer('ammo9', 2, 10), ore], inputOffers: [ore, offer('wood', 10, 1)],
    makers: [maker('ammo9'), maker('ore', { wood: 1 }, 1, 0)], now: NOW });
  assert.equal(cross.supplies.length, 1);
  assert.deepEqual(cross.unresolvedItems, [{ id: 'ore', reason: 'supply-unavailable' }]);
}

// Very large real quantities stay O(number of quotes/ingredients), with safe
// integer costs. No per-unit loop or intermediate micro-unit overflow.
{
  const result = p.makerCostFor({ maker: maker('ammo9', { ore: 1 }, 8, 0), qty: 800000000000,
    unitPrice: 2, inputOffers: [offer('ore', 100000000000, 1)], now: NOW });
  assert.equal(result.ok, true); assert.equal(result.unitCostMicros, 125000);
  assert.equal(result.batches, 100000000000); assert.equal(result.produced, 800000000000);
  assert.throws(() => p.makerCostFor({ maker: maker('ammo9'), qty: Number.MAX_SAFE_INTEGER,
    unitPrice: Number.MAX_SAFE_INTEGER, inputOffers: [offer('ore', Number.MAX_SAFE_INTEGER, 1)], now: NOW }), /safe integer/);
}

// A conservative lattice permits real cuts but cannot invert any strictly
// comparable tier/danger author row, irrespective of unknown lower profiles.
{
  const grid = [1, 2, 3, 4, 5].flatMap(tier => Object.entries(config.dangerMoney).map(([mode, dangerMultiplier]) => ({
    familyKey: route.familyKey, tier, mode, tierMultiplier: config.tierMoney[tier - 1], dangerMultiplier,
    authoredBudget: reward.activityMoneyBudget(config, { tier, mode, baseMarks: 60 }) })));
  const budgets = new Map();
  for (const row of grid) {
    const before = JSON.stringify(grid), floor = p.monotoneMinimumBudget({ ...row, grid });
    assert.equal(JSON.stringify(grid), before); assert.equal(floor.ok, true);
    assert.ok(floor.moneyBudget <= row.authoredBudget);
    budgets.set(`${row.tier}:${row.mode}`, Math.max(floor.moneyBudget, Math.floor(row.authoredBudget * .4)));
  }
  for (const lower of grid) for (const upper of grid) if (lower.tierMultiplier <= upper.tierMultiplier
    && lower.dangerMultiplier <= upper.dangerMultiplier
    && lower.tierMultiplier * lower.dangerMultiplier < upper.tierMultiplier * upper.dangerMultiplier)
    assert.ok(budgets.get(`${lower.tier}:${lower.mode}`) <= budgets.get(`${upper.tier}:${upper.mode}`));
  const tied = [{ familyKey: 'ties', tier: 1, mode: 'a', tierMultiplier: 1, dangerMultiplier: 1, authoredBudget: 10 },
    { familyKey: 'ties', tier: 2, mode: 'b', tierMultiplier: 1, dangerMultiplier: 1, authoredBudget: 10 }];
  assert.equal(p.monotoneMinimumBudget({ familyKey: 'ties', tier: 2, mode: 'b', grid: tied }).moneyBudget, 0);
  assert.equal(p.monotoneMinimumBudget({ familyKey: 'unknown', tier: 1, mode: 'a', grid: tied }).ok, false);
}

// Mixed-group actual costs and supplied lattice feed the existing controller;
// the premium participant still uses the exact production allocation preview.
{
  const book = reward.normalizeState({}, config, NOW), participants = [{ id: 'one', contribution: 1 },
    { id: 'two', contribution: 1, marksMultiplier: 1.5 }];
  const input = { eventId: 'mixed', baseMarks: 100, tier: 1, mode: 'peaceful', participants };
  const state = { ...control.normalizeState(null, NOW), liveVersion: 1,
    window: { id: Math.floor(NOW / (2 * 3600000)), allowance: 0, reserved: 0, targetAllowance: 0,
      authoredAdmissionUpper: 0, mandatoryPersonalReserved: 0, fundingPermissionReserved: 0, targetShortfall: 0 } };
  const decision = { canApply: true, at: NOW, validUntil: NOW + 60000, policyRevision: 0, factorBps: 4000,
    sourceSetHash: 'a'.repeat(64), manifestHash: 'b'.repeat(64) };
  const supply = quote({ demand: [{ id: 'ammo9', qty: 2 }] });
  const plan = control.planActivity({ controlState: state, decision, telemetryState: null,
    config: control.normalizeConfig({ mode: 'active', windowHours: 2 }),
    event: { ...input, now: NOW, authoredBudget: 100, economyContext: route },
    previewMoney: amount => reward.previewActivityMoney(book, config, input, amount), viabilitySnapshot: {
      proof: { version: 1, eventId: 'mixed', at: NOW, routeKey: route.routeKey, profileKey: route.profileKey,
        profileHash: telemetryConfig.profileHash, complete: true, minimumQtyMicros: {}, current: participants.map(row => ({
          ownerKey: row.id, fromHead: 0, throughHead: 1, resources: { ammo9: 1 }, cashServiceCost: 0,
          wearLiabilityMicros: 0, confirmedNetIncomeConsumed: 0 })) }, profileHash: telemetryConfig.profileHash,
      supplies: supply.supplies, monotoneMinimumBudget: 50 } });
  assert.equal(plan.moneyBudget, 50); assert.equal(plan.meta.status, 'active-viability-limited');
  assert.ok(reward.previewActivityMoney(book, config, input, 50).awards.every(row => row.marks >= 10));
}
console.log('Production reward budget evidence OK: authored38-SKU bounded combat profile, canonical routes, allT1–T5/danger conservative lattice, current finite supply/inputs, exact station/output/fees, no expected returns/base prices, shared-source dedup/no doublebook, mixed premium group, huge quantity safety and pure input state.');
