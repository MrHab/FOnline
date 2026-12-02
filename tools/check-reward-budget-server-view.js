#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const view = require('../src/server/reward-budget-server-view');
const production = require('../src/server/reward-budget-production');
const telemetry = require('../src/server/reward-budget-telemetry');
const auction = require('../src/server/faction-market');
const plots = require('../src/server/crafting-plots');
const tiers = require('../src/server/kromka-tiers');
const { loadWorldEconomy } = require('../src/server/world-economy');
const NOW = 1800000000000, clone = value => structuredClone(value);
const catalogs = tiers.readTieredCatalogs('data'), economy = loadWorldEconomy('data/kromka/economy.json');
const profile = production.buildCombatProfile({ items: catalogs.itemCatalog.items });
const config = telemetry.normalizeConfig({ profiles: { [profile.profileKey]: profile.profile } });
const context = production.routeContext({ family: 'mutant', species: 'dustling', tier: 1, mode: 'pve',
  knownFamilies: ['mutant'], knownSpecies: ['dustling'] });
const rules = auction.normalizeMarketRules();
function sell(book, itemId, qty, price, ownerCharacterId = 'producer') {
  const result = auction.placeSellOrder(book, { ownerCharacterId, itemId, qty, price, category: 'ammo' }, rules, NOW - 1000);
  assert.ok(result.ok, result.error); return result.order;
}
function fixture() {
  const book = auction.normalizeMarketStore();
  sell(book, 'ammo9', 20, 10); sell(book, 'medkit', 20, 30); sell(book, 'ore', 20, 2); sell(book, 'wood', 20, 1);
  sell(book, 'medicine', 20, 1); sell(book, 'chemicals', 20, 1); sell(book, 'scrap', 20, 1);
  const actor = { characterId: 'one', inventory: [{ id: 'ammo9', qty: 2 }, { id: 'pistol', qty: 1 }],
    equipmentRuntime: { weapon: 'gun_one' },
    serverCombat: { weapons: { gun_one: { ammoType: 'ammo9', loaded: 3 }, orphan: { ammoType: 'ammo9', loaded: 100 } } },
    weaponInventoryRuntime: [{ id: 'gun_one', baseId: 'pistol', loaded: 3 }],
    professionXp: {}, skillRanks: {}, talentRanks: {} };
  const locations = { capital: { id: 'capital', objects: [{ id: 'ammo_station', station: 'ammo_bench', interactive: { plotId: 'plot_one' } },
    { id: 'chem_station', station: 'chem_station' }] } };
  const plotStore = plots.normalizeCraftingPlotState({}, economy.plots);
  plotStore.plots.capital__plot_one = { id: 'capital__plot_one', locationId: 'capital', objectId: 'plot_one',
    station: 'ammo_bench', lessee: { characterId: 'one' }, leaseStartsAt: NOW - 1000, leaseEndsAt: NOW + 3600000, feePct: .1 };
  const proof = { version: 1, complete: true, reasons: [], eventId: 'accepted', profileHash: config.profileHash,
    routeKey: context.routeKey, profileKey: context.profileKey, at: NOW, minimumQtyMicros: {},
    current: [{ ownerKey: 'one', resources: { ammo9: 8 }, cashServiceCost: 0, wearLiabilityMicros: 0, confirmedNetIncomeConsumed: 0 }] };
  return { input: { context, proof, participants: [{ id: 'one', contribution: 1 }], config, now: NOW,
    book: { reference: { untouched: 100 } }, books: [['capital', book]], cities: ['capital'], locations, plots: plotStore,
    recipes: catalogs.recipeCatalog.recipes, actorOf: id => id === 'one' ? actor : null,
    stationMatches: (station, kind) => station.station === kind,
    stationEffects: plots.stationEffects,
    stationFee: ({ actor, recipe, station, location, plots: store, now }) => {
      const plot = store.plots[`${location.id}__${station.interactive?.plotId || station.id}`];
      return plots.plotCraftFee(plot, economy.plots, actor.characterId, 10, recipe.silverFee, now).fee;
    },
    outputQty: recipeId => catalogs.recipeCatalog.recipes.find(r => r.id === recipeId).output.qty,
    professionAllowed: ({ recipe }) => Number(recipe.tier || 0) <= 1,
    saleFeesOf: ({ qty, unitPrice, gross }) => ({ setupFee: auction.setupFeeFor(qty, unitPrice, rules), tax: Math.floor(gross * rules.taxPct) }) }, actor, book };
}
{
  const f = fixture(), before = JSON.stringify(f.input), actorBefore = clone(f.actor);
  const result = view.buildSnapshot(f.input);
  assert.equal(JSON.stringify(f.input), before); assert.deepEqual(f.actor, actorBefore);
  assert.equal(result.proof, f.input.proof); assert.equal(result.profileHash, config.profileHash);
  assert.equal(result.incomeAttributionComplete, false); assert.equal(result.unresolvedItems.length, 0);
  assert.equal(result.supplies[0].ownedQty, 5, 'Bag+one actual magazine was mirrored or orphaned');
  assert.equal(result.supplies[0].unitAsk, 10); assert.equal(result.supplies[0].offerQty, 20);
  assert.equal(result.allocations[0].finishedOffers[0].qty, 3);
  assert.equal(result.allocations[0].makerBatches, 1);
  assert.equal(result.allocations[0].makerProduced, 8);
  assert.equal(result.allocations[0].makerTotalCost, 3, 'Actual owner fee or exact output qty was replaced by a generic station fee');
}
// Own asks cannot establish a favorable executable price for the group. A
// real system seed IS stock, but cannot fabricate raw materials or a station.
{
  const f = fixture(); const own = sell(f.book, 'ammo9', 10, 1, 'one');
  const seed = sell(f.book, 'ammo9', 10, 9, 'system_bootstrap');
  const expired = sell(f.book, 'ammo9', 100, 1, 'expired'); expired.expiresAt = NOW;
  const foreign = auction.normalizeMarketStore(); sell(foreign, 'ammo9', 100, 1);
  f.input.books.push(['retired_city', foreign]);
  const result = view.buildSnapshot(f.input);
  assert.equal(result.supplies[0].unitAsk, 9); assert.equal(result.allocations[0].finishedOffers[0].qty, 3);
  assert.ok(result.allocations[0].finishedOffers[0].sourceId.includes(seed.id));
  assert.ok(!result.allocations[0].finishedOffers.some(row => row.sourceId.includes(own.id)));
  f.input.locations = { capital: { id: 'capital', objects: [{ id: 'unbuilt_board', interactive: { kind: 'plotBoard', station: 'ammo_bench' } }] } };
  assert.equal(view.buildSnapshot(f.input).unresolvedItems[0].reason, 'maker-production-unconfirmed');
}
// Unsupported/ambiguous recipe, missing real inputs and insufficient depth remain
// local. They cannot poison a different supplied SKU or create imaginarycost.
{
  const f = fixture(); f.input.proof.current[0].resources.medkit = 1;
  f.input.recipes = f.input.recipes.concat({ ...f.input.recipes.find(r => r.output.id === 'ammo9'), id: 'duplicate_recipe' });
  const result = view.buildSnapshot(f.input);
  assert.deepEqual(result.supplies.map(row => row.id), ['medkit']);
  assert.deepEqual(result.unresolvedItems, [{ id: 'ammo9', reason: 'maker-recipe-ambiguous' }]);
  const missing = fixture();
  for (const [key, row] of Object.entries(missing.book.orders)) if (row.itemId === 'ore') delete missing.book.orders[key];
  assert.equal(view.buildSnapshot(missing.input).unresolvedItems[0].reason, 'maker-production-unconfirmed');
  const crowded = fixture(); crowded.input.proof.current[0].resources.medkit = 1;
  for (let n = 0; n < 32; n++) sell(crowded.book, 'ammo9', 1, 10 + n, `seller_${n}`);
  const bounded = view.buildSnapshot(crowded.input);
  assert.deepEqual(bounded.supplies.map(row => row.id), ['ammo9', 'medkit']);
  assert.deepEqual(bounded.unresolvedItems, []);
  assert.equal(bounded.allocations[0].finishedOffers.reduce((n, row) => n + row.qty, 0), 3);
  crowded.input.proof.current[0].resources.ammo9 = 57;
  const insufficient = view.buildSnapshot(crowded.input);
  assert.deepEqual(insufficient.supplies.map(row => row.id), ['medkit']);
  assert.deepEqual(insufficient.unresolvedItems, [{ id: 'ammo9', reason: 'supply-unavailable' }],
    'The omitted 33rd order must not fund the missing last unit');
}
// A prepared caravan quote is a finite additional offer, without calling or
// updating the mutable market reference-price cache in this pure adapter.
{
  const f = fixture();
  for (const [key, row] of Object.entries(f.book.orders)) if (row.itemId === 'ammo9') delete f.book.orders[key];
  f.input.caravanOffers = [{ id: 'ammo9', qty: 3, unitAsk: 10, kind: 'caravan', sourceId: 'common:ammo9',
    sourceRevision: 9, quoteAt: NOW, quoteExpiresAt: NOW + 10000, condition: 100, executable: true }];
  const result = view.buildSnapshot(f.input);
  assert.equal(result.unresolvedItems.length, 0); assert.equal(result.supplies[0].offerQty, 3);
  f.input.caravanOffers[0].quoteExpiresAt = NOW;
  assert.equal(view.buildSnapshot(f.input).unresolvedItems[0].reason, 'supply-unavailable');
  assert.deepEqual(f.input.book.reference, { untouched: 100 });
}
// Only the canonical magazine view is consumed. An explicitly prepared owner
// view replaces it; a conflicting duplicate becomes local unresolvedevidence.
{
  const f = fixture(); f.actor.rewardBudgetLoaded = [{ runtimeId: 'gun_one', id: 'ammo9', qty: 2 },
    { runtimeId: 'gun_one', id: 'ammo9', qty: 2 }];
  assert.equal(view.buildSnapshot(f.input).supplies[0].ownedQty, 4);
  f.actor.rewardBudgetLoaded.push({ runtimeId: 'gun_one', id: 'ammo9', qty: 10 });
  assert.equal(view.buildSnapshot(f.input).unresolvedItems[0].reason, 'loaded-ammo-ambiguous');
  const invalid = fixture(); invalid.input.context = { ...invalid.input.context, ok: false };
  assert.equal(view.buildSnapshot(invalid.input).proof.complete, false);
}
{
  const f = fixture(), recipe = f.input.recipes.find(row => row.output.id === 'ammo9');
  const tiered = { ...recipe, id: 'actual_upper_recipe', tier: 5 };
  f.input.recipes = f.input.recipes.map(row => row.id === recipe.id ? tiered : row);
  f.input.professionAllowed = () => true;
  f.input.outputQty = () => recipe.output.qty;
  f.input.plots.plots.capital__plot_one.buildingTierVersion = 1;
  f.input.plots.plots.capital__plot_one.buildingTier = 1;
  assert.equal(view.buildSnapshot(f.input).supplies.length, 0, 'T1 station certified T5 production');
  f.input.plots.plots.capital__plot_one.buildingTier = 5;
  const accepted = view.buildSnapshot(f.input);
  assert.equal(accepted.supplies.length, 1);
  assert.equal(accepted.stationProofs[0].craftMaxTier, 5);
  assert.equal(accepted.stationProofs[0].buildingTier, 5);
}
console.log('Raw server reward view OK: actual city sell books, current physical stations and owner output/fees, canonical loaded ammo without mirrors/orphans, self/expired/retired exclusions, finite seed/caravan asks, local missing/ambiguous/truncated evidence and immutable runtime inputs.');
