'use strict';
const assert = require('node:assert/strict');
const market = require('../src/server/reward-market');
const config = market.normalizeConfig({ startingTreasury: 0, priceShare: .8, rareReserve: 0,
  caravanSell: { peaceful: 1.2 }, reinvestSupplies: true });
const catalog = [
  { id: 'medkit', basePrice: 100, category: 'aid', tier: 1, conditionMode: 'none' },
  { id: 'ammo9', basePrice: 10, category: 'ammo', tier: 1, conditionMode: 'none' },
  { id: 'pistol', basePrice: 100, category: 'weapons', tier: 1, conditionMode: 'runtime' }
];
const create = raw => market.attachCatalog(market.normalizeState(raw || {}, config, 1000), catalog);
const state = create();
market.bootstrap(state, config, [{ id: 'medkit', qty: 1 }], 'finite', 1000);
const buy = market.buySupplies(state, config, [{ id: 'medkit', qty: 1 }], 'peaceful', () => [], 1000);
assert.equal(buy.total, 120);
const beforeBuy = JSON.stringify(state);
assert.equal(market.applySupplyPurchase(state, config, { ...buy, total: 1 }, 1000).ok, false);
assert.equal(JSON.stringify(state), beforeBuy, 'forged quote removed stock or reserved money');
const bought = market.applySupplyPurchase(state, config, buy, 1000);
assert.equal(bought.ok, true);
assert.equal(bought.reserved, 80); assert.equal(bought.burned, 40);
assert.equal(state.supplyReserve.medkit, 80);
assert.equal(state.treasury, 0);
assert.equal(state.metrics.supplyReceived, 120);
assert.equal(state.metrics.funded, 0, 'sale proceeds were recorded as a PvE budget');
assert.equal(state.metrics.issued + state.metrics.procurementIssued, 0);
assert.equal(market.applySupplyPurchase(state, config, buy, 1000).ok, false);
assert.equal(state.supplyReserve.medkit, 80);

market.noteDemand(state, config, 'pistol', 1, 1000);
market.noteDemand(state, config, 'ammo9', 1, 1000);
assert.equal(market.availableOrder(state, config, 'pistol').qty, 0, 'weapon used reserved medkit receipts');
assert.equal(market.availableOrder(state, config, 'ammo9').qty, 0, 'another supply used reserved medkit receipts');
assert.equal(market.availableOrder(state, config, 'medkit').qty, 1);
const quote = market.quoteSale(state, config, [{ id: 'medkit', qty: 1 }]);
assert.equal(quote.ok, true); assert.equal(quote.total, 80); assert.equal(quote.treasuryBacking, 0);
// Cached line totals cannot change the source used by a validated payout.
quote.lines[0].total = 0;
const paid = market.applySale(state, config, quote, () => 0, 1001);
assert.equal(paid.ok, true);
assert.equal(state.metrics.paid, 80);
assert.equal(state.metrics.procurementTransferred, 80);
assert.equal(state.metrics.procurementIssued, 0);
assert.equal(state.supplyReserve.medkit, 0);
assert.equal(state.treasury, 0);
assert.equal(market.stockCount(state, 'medkit'), 1);
assert.equal(market.applySale(state, config, quote).ok, false);
assert.equal(state.metrics.paid, 80);
// All 120 buyer marks are accounted for: producer 80, burned 40, held 0.
assert.equal(state.metrics.procurementTransferred + state.metrics.burned + state.supplyReserve.medkit, 120);

const mixed = create({ treasury: 20, supplyReserve: { medkit: 60 } });
market.noteDemand(mixed, config, 'medkit', 1, 1000);
const mixedQuote = market.quoteSale(mixed, config, [{ id: 'medkit', qty: 1 }]);
assert.equal(mixedQuote.ok, true); assert.equal(mixedQuote.treasuryBacking, 20);
market.applySale(mixed, config, mixedQuote);
assert.equal(mixed.metrics.procurementTransferred, 60);
assert.equal(mixed.metrics.procurementIssued, 20);
assert.equal(mixed.treasury, 0); assert.equal(mixed.supplyReserve.medkit, 0);

const idle = create({ treasury: 999999, supplyReserve: { medkit: 80 }, metrics: { paid: 123 } });
market.tick(idle, config, () => 0, 8 * 24 * 3600000);
assert.equal(idle.supplyReserve.medkit, 80, 'idle decay destroyed existing player money');
assert.equal(idle.metrics.burned, 0, 'unused future procurement was reported as burned currency');
assert.ok(idle.metrics.retiredFunding > 0);
assert.equal(idle.metrics.procurementIssued, 123, 'legacy system payouts lost their source classification');
const migrated = create(JSON.parse(JSON.stringify(idle)));
assert.equal(migrated.supplyReserve.medkit, 80);
assert.equal(migrated.metrics.procurementIssued, 123);
const large = create({ supplyReserve: { medkit: 1000000000001 }, metrics: { paid: 1000000000002 } });
assert.equal(large.supplyReserve.medkit, 1000000000001, 'large held balances were clipped at one trillion');
assert.equal(large.metrics.procurementIssued, 1000000000002);
const partialMetrics = create({ metrics: { paid: 100, procurementTransferred: 60 } });
assert.equal(partialMetrics.metrics.procurementIssued, 40, 'metric migration counted reused money as new emission');

const staged = market.stageTransaction(migrated, ['medkit']);
market.bootstrap(staged, config, [{ id: 'medkit', qty: 1 }], 'staged', 1000);
const held = migrated.supplyReserve.medkit;
market.applySupplyPurchase(staged, config, market.buySupplies(staged, config,
  [{ id: 'medkit', qty: 1 }], 'peaceful', () => [], 1000), 1000);
assert.equal(migrated.supplyReserve.medkit, held, 'uncommitted exchange changed live held money');

const expensive = create({ treasury: 1000 });
market.noteDemand(expensive, config, 'medkit', 1, 1000);
expensive.orders.medkit.multiplier = 2;
assert.equal(market.availableOrder(expensive, config, 'medkit', 0, .8).price, 80,
  'caravan discount was not applied to the lower of auction reference and system bid');
const offers = market.backedOrders(create({ treasury: 20, supplyReserve: { medkit: 80 } }), config);
assert.equal(offers.size, 0, 'reserve itself fabricated consumption demand');
const fractional = create();
market.bootstrap(fractional, config, [{ id: 'medkit', qty: 1 }], 'fractional', 1000);
const fractionalQuote = market.buySupplies(fractional, config, [{ id: 'medkit', qty: 1 }], 'peaceful', () => [], 1000);
fractionalQuote.rows[0].qty = 1.9;
assert.equal(market.applySupplyPurchase(fractional, config, fractionalQuote, 1000).ok, true);
assert.equal(fractional.supplyReserve.medkit, 80, 'fractional cached quantity reserved more than the actual replacement');
assert.equal(fractional.metrics.burned, 40);
console.log('Supply funding OK: finite stock, buyer 120 / replacement 80 / burn 40, restricted backing, issued versus transferred payouts, idle/restart/large-balance conservation, replay and staged isolation.');
