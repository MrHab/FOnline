#!/usr/bin/env node
'use strict';

// Execute the production startup helper/block and current construction price
// callback with real catalog/plot modules. Persistence is an in-memory save
// boundary: this check never opens runtime accounts or saves.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const tiers = require('../src/server/kromka-tiers');
const plots = require('../src/server/crafting-plots');
const { loadWorldEconomy } = require('../src/server/world-economy');
const dataDir = path.join(__dirname, '../data');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const copy = value => JSON.parse(JSON.stringify(value));
const economy = loadWorldEconomy(path.join(dataDir, 'kromka/economy.json'));
const currentCatalog = tiers.readTieredCatalogs(dataDir);
const currentPrices = Object.fromEntries(currentCatalog.itemCatalog.items.map(item => [item.id, item.basePrice]));
const legacyPrices = require('../data/kromka/material-retirement-prices.json').legacyPricing;
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name); return source.slice(start, end + 2);
}
const startup = source.match(/\r?\n\{\r?\n  const previousPlots = savesDb\.craftingPlots;[\s\S]*?\r?\n\}/)[0];
const cost = plots.stationBuildCost(economy.plots, 'weapon_bench');
const value = prices => Math.floor(Object.entries(cost).reduce((sum, [id, qty]) => sum + qty * prices[id], 0)
  * economy.plots.stationRefundPct);
assert.notEqual(value(currentPrices), value(legacyPrices), 'Fixture must exercise genuinely repriced construction materials');

function fixture() {
  const state = plots.normalizeCraftingPlotState(null, economy.plots);
  const old = plots.ensurePlot(state, economy.plots,
    { locationId: 'scrapTown', objectId: 'unvalued', station: 'weapon_bench' });
  Object.assign(old, { stationOwner: { characterId: 'builder', name: 'Builder' }, stationCost: copy(cost),
    lessee: { characterId: 'tenant', name: 'Tenant' }, leaseStartsAt: 1, leaseEndsAt: 90000000,
    bid: { characterId: 'bidder', name: 'Bidder', amount: 222, at: 10 }, auctionEndsAt: 89999999, earned: 17 });
  const saved = plots.ensurePlot(state, economy.plots,
    { locationId: 'scrapTown', objectId: 'valued', station: 'weapon_bench' });
  Object.assign(saved, { stationOwner: { characterId: 'earlier', name: 'Earlier' }, stationCost: copy(cost) });
  plots.freezeStationRefund(saved, economy.plots, id => legacyPrices[id], 'build:already-saved');
  const invalid = plots.ensurePlot(state, economy.plots,
    { locationId: 'scrapTown', objectId: 'invalid', station: 'weapon_bench' });
  Object.assign(invalid, { stationOwner: { characterId: 'damaged' }, stationCost: copy(cost), stationRefund: null });
  plots.ensurePlot(state, economy.plots, { locationId: 'scrapTown', objectId: 'empty' });
  state.payouts = { previous: 123 }; state.metrics = { issued: 7, burned: 3, transferred: 2 };
  return { accounts: { player: { marks: 77 } }, craftingPlots: state,
    markets: { books: { city: { orders: { held: { side: 'buy', price: 11, qty: 4, escrow: 44 } },
      shelves: { seller: { silver: 19, items: [] } } } } },
    blackMarket: { receipts: { accepted: { budget: 23, awards: [{ marks: 19 }] } } } };
}
function runtime(initial, reject = false) {
  const savesDb = copy(initial); let disk = copy(initial), writes = 0, priceLoads = 0;
  const c = vm.createContext({ Object, Map, Number, String, path, WORLD_ECONOMY: economy, savesDb,
    normalizeCraftingPlotState: plots.normalizeCraftingPlotState, BUNDLED_DATA_DIR: dataDir,
    KROMKA_ITEMS_FILE: path.join(dataDir, 'kromka/items.json'),
    KROMKA_FIELD_RECIPES_FILE: path.join(dataDir, 'kromka/field-recipes.json'),
    KROMKA_TIERS_FILE: path.join(dataDir, 'kromka/tiers.json'),
    KROMKA_ITEM_INDEXES: { basePrices: { ...currentPrices } }, serverBaseItemId: id => String(id || ''),
    readJson: file => { priceLoads++; return JSON.parse(fs.readFileSync(file, 'utf8')); },
    persistSaves() { if (reject) throw new Error('Injected startup save failure'); disk = copy(savesDb); writes++; } });
  for (const name of ['serverNormalizeStartupCraftingPlots', 'serverPlotAuthoredMaterialPrice', 'serverPlotMaterialPrice'])
    vm.runInContext(production(name), c);
  return { c, savesDb, run: () => vm.runInContext(startup, c), disk: () => copy(disk),
    builds: () => priceLoads, writes: () => writes };
}

{
  const original = fixture(), before = copy(original), r = runtime(original);
  r.run(); assert.equal(r.builds(), 1); assert.equal(r.writes(), 1);
  assert.deepEqual(original, before, 'Startup migration mutated its source snapshot');
  const migrated = r.savesDb.craftingPlots, old = migrated.plots.scrapTown__unvalued;
  assert.equal(old.stationRefund.amount, value(legacyPrices));
  assert.equal(old.stationRefund.source, 'legacyAuthored');
  assert.equal(old.stationRefund.generation, 'legacy:scrapTown__unvalued');
  assert.deepEqual(old.stationRefund.prices, Object.fromEntries(Object.keys(cost).map(id => [id, legacyPrices[id]])));
  assert.deepEqual(migrated.plots.scrapTown__valued.stationRefund, before.craftingPlots.plots.scrapTown__valued.stationRefund);
  assert.equal(migrated.plots.scrapTown__invalid.stationRefund.invalid, true,
    'An invalid saved valuation became an unvalued legacy entitlement');
  const oldWithoutRefund = copy(old); delete oldWithoutRefund.stationRefund;
  assert.deepEqual(oldWithoutRefund, before.craftingPlots.plots.scrapTown__unvalued);
  assert.deepEqual(migrated.payouts, before.craftingPlots.payouts); assert.deepEqual(migrated.metrics, before.craftingPlots.metrics);
  for (const field of ['accounts', 'markets', 'blackMarket']) assert.deepEqual(r.savesDb[field], before[field]);
  assert.deepEqual(r.disk(), r.savesDb, 'Legacy valuation was not saved before handover');
  const frozen = copy(migrated); r.run();
  assert.equal(r.builds(), 1, 'An already valued startup rebuilt the large legacy catalog');
  assert.equal(r.writes(), 1); assert.deepEqual(r.savesDb.craftingPlots, frozen);

  const reboot = runtime(r.disk()); reboot.run();
  assert.equal(reboot.builds(), 0); assert.equal(reboot.writes(), 0);
  assert.deepEqual(reboot.savesDb.craftingPlots, frozen, 'Restart revalued a legacy compensation');

  const construction = { id: 'scrapTown__new', station: 'weapon_bench',
    stationOwner: { characterId: 'new-builder' }, stationCost: copy(cost) };
  plots.freezeStationRefund(construction, economy.plots, reboot.c.serverPlotAuthoredMaterialPrice, 'build:new-prices');
  assert.equal(construction.stationRefund.amount, value(currentPrices), 'New construction used old migration prices');
  assert.deepEqual(construction.stationRefund.prices, Object.fromEntries(Object.keys(cost).map(id => [id, currentPrices[id]])));
  assert.equal(construction.stationRefund.source, 'builtAuthored');
  assert.equal(reboot.c.serverPlotMaterialPrice('scrapTown', 'ore'), currentPrices.ore);
  assert.equal(reboot.builds(), 0, 'Normal live price lookup loaded legacy catalogs');

  const settled = plots.retireLocationPlots(reboot.savesDb.craftingPlots, economy.plots, ['scrapTown'],
    reboot.c.serverPlotAuthoredMaterialPrice);
  assert.equal(settled.find(row => row.plotId === old.id && row.kind === 'stationRefunded').refund, value(legacyPrices));
  assert.equal(plots.takePayout(reboot.savesDb.craftingPlots, 'builder'), value(legacyPrices));
  assert.equal(plots.takePayout(reboot.savesDb.craftingPlots, 'builder'), 0);
  assert.equal(plots.takePayout(reboot.savesDb.craftingPlots, 'bidder'), 222, 'Existing bid escrow was repriced');
  const paid = runtime(reboot.savesDb); paid.run(); assert.equal(paid.builds(), 0);
  assert.equal(plots.takePayout(paid.savesDb.craftingPlots, 'builder'), 0, 'Paid compensation returned after restart');
}

for (const raw of [undefined, {}, { plots: {} }, (() => {
  const r = fixture(); delete r.craftingPlots.plots.scrapTown__unvalued;
  return r.craftingPlots;
})()]) {
  const r = runtime({ craftingPlots: raw }); r.run();
  assert.equal(r.builds(), 0, 'Startup with no unvalued built plot constructed a second catalog');
  assert.equal(r.writes(), 0);
}

{
  const raw = fixture(), failed = runtime(raw, true);
  assert.throws(() => failed.run(), /startup save failure/);
  assert.deepEqual(failed.disk(), raw, 'Rejected migration replaced the saved source');
  const retry = runtime(failed.disk()); retry.run();
  assert.equal(retry.savesDb.craftingPlots.plots.scrapTown__unvalued.stationRefund.amount, value(legacyPrices));
  assert.equal(retry.builds(), 1); assert.equal(retry.writes(), 1);
}

console.log('Item repricing migration OK: actual startup lazily freezes only missing legacy station refunds with exact old catalog prices; existing valuations/bids/escrow/payouts/metrics/receipts unchanged, durable repeat/restart/once-only payout, rejected save retry, and new construction uses current prices.');
