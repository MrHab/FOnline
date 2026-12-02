#!/usr/bin/env node
'use strict';

// Price inputs are completed auction receipts, not listings or NPC wallets.
// Exercise real history normalization, reference quotes, supply purchases and
// restart, including the reproduced low-volume wash-trade count attack.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const rewards = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const history = require('../src/server/market-history');
const { loadWorldEconomy } = require('../src/server/world-economy');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const ROOT = path.resolve(__dirname, '..');
const HOUR = 3600000, NOW = Date.UTC(2026, 9, 13, 12);
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const config = economy.blackMarket;
const items = readTieredCatalogs(path.join(ROOT, 'data')).itemCatalog.items;
const ITEM = 'medkit', base = items.find(row => row.id === ITEM).basePrice;
const clone = value => JSON.parse(JSON.stringify(value));
const create = (raw = {}, rules = config, now = NOW) => rewards.attachCatalog(rewards.normalizeState(raw, rules, now), items);
const close = (actual, expected, message) => assert(Math.abs(actual - expected) <= Math.max(1, expected) * 1e-10,
  `${message}: ${actual} != ${expected}`);
const trade = (buyer, seller, qty, price = base, at = NOW) => ({ buyer, seller, qty, price, at, system: false });
const honest = Array.from({ length: 12 }, (_, index) => trade(`honest${index % 4}`, `maker${index % 4}`, 100));
const washes = Array.from({ length: 13 }, (_, index) => trade(`ring${index % 4}`, `ring${(index + 1) % 4}`, 1, base * 4));
const fromActualHistory = trades => {
  const book = auction.normalizeMarketStore();
  for (const row of trades) history.recordTrade(book, ITEM, row.qty, row.price, row.buyer, row.seller, 1, row.at);
  return auction.normalizeMarketStore(clone(book));
};
const pristine = fromActualHistory(honest.concat(washes));
const oldHistory = clone(pristine);
const actualTrades = pristine.referenceTrades[ITEM];
assert.equal(actualTrades.length, 25);
assert.equal(pristine.history[ITEM][0].qty, 1213);
const attacked = create();
assert.equal(rewards.referencePrice(attacked, config, ITEM, honest, NOW), base);
assert.equal(rewards.referencePrice(attacked, config, ITEM, actualTrades, NOW + HOUR), base,
  '13 one-unit trades overpowered 1200 units of honest completed trade volume');
assert.equal(rewards.referencePrice(attacked, config, ITEM, actualTrades, NOW + 2 * HOUR), base,
  'The same low-volume attack drifted the reference in the next hour');
assert.deepEqual(clone(pristine), oldHistory, 'Reference valuation rewrote legacy auction history');
assert.equal(JSON.stringify(attacked).includes('_referenceTargets'), false, 'Runtime quote cache leaked into saves');

// A single pair cannot gain estimator weight by splitting, reversing direction
// or adding huge quantities. Keep sample-count eligibility satisfied in every
// comparison: the retained minTrades gate still counts completed receipts.
for (const reversed of [false, true]) {
  const pairAttack = Array.from({ length: 13 }, (_, index) => trade(
    reversed && index % 2 ? 'pair-b' : 'pair-a', reversed && index % 2 ? 'pair-a' : 'pair-b', 1000000, base * 4));
  assert.equal(rewards.referencePrice(create(), config, ITEM, honest.concat(pairAttack), NOW), base,
    'A concentrated pair overwhelmed the other participants');
}
const oneActor = Array.from({ length: 24 }, (_, index) => trade('one-controller', `counterparty${index % 8}`, 1000000, base * 4));
assert.equal(rewards.referencePrice(create(), config, ITEM, honest.concat(oneActor), NOW), base,
  'One participant with many counterparties gained more than half the effective trade weight');
const relaxedCount = rewards.normalizeConfig({ ...config, reference: { ...config.reference,
  minTrades: 1, maxChangePerHour: .25 } });
const diversified = [.75, .9, 1.1, 1.3].map((factor, index) => trade(`buy${index}`, `sell${index}`, 300, base * factor));
const merged = diversified.concat([trade('dominant-a', 'dominant-b', 10000, base * 4)]);
const split = diversified.flatMap(row => Array.from({ length: 3 }, () => ({ ...row, qty: 100 })))
  .concat(Array.from({ length: 100 }, (_, index) => trade(index % 2 ? 'dominant-b' : 'dominant-a',
    index % 2 ? 'dominant-a' : 'dominant-b', 100, base * 4)));
const mergedPrice = rewards.referencePrice(create({}, relaxedCount), relaxedCount, ITEM, merged, NOW);
const splitPrice = rewards.referencePrice(create({}, relaxedCount), relaxedCount, ITEM, split, NOW);
close(mergedPrice, base * 1.1, 'The capped economic-volume median chose the wrong price');
close(splitPrice, mergedPrice, 'Splitting or merging the same pair volumes changed their reference influence');
close(rewards.referencePrice(create({}, relaxedCount), relaxedCount, ITEM, split.slice().reverse(), NOW),
  mergedPrice, 'Trade receipt iteration order changed valuation');

// Sparse or malformed receipts cannot establish a new reference. A remembered
// reliable price falls back toward authored value using the same hourly limit.
const balancedRing = Array.from({ length: 12 }, (_, index) => trade(`thin${index % 4}`, `thin${(index + 1) % 4}`, 1, base * 4));
assert.equal(rewards.referencePrice(create(), config, ITEM, balancedRing, NOW), base, 'Sparse executed volume changed price');
assert.equal(rewards.referencePrice(create(), config, ITEM, honest.slice(0, 9).map(row => ({ ...row, price: base * 2 })), NOW),
  base, 'Too few completed receipts changed price');
const twoParties = Array.from({ length: 20 }, () => trade('only-a', 'only-b', 100, base * 2));
assert.equal(rewards.referencePrice(create(), config, ITEM, twoParties, NOW), base, 'A concentrated small market established a reference');
const invalid = [0, -1, 1.5, Number.MAX_SAFE_INTEGER + 1, Infinity, NaN, undefined, '100', null]
  .flatMap(qty => Array.from({ length: 13 }, (_, index) => trade(`bad${index % 4}`, `bad${(index + 1) % 4}`, qty, base * 4)));
invalid.push(...Array.from({ length: 13 }, (_, index) => trade(`stale${index}`, `staleOther${index}`, 100,
  base * 4, NOW - config.reference.hours * HOUR - 1)),
  ...Array.from({ length: 13 }, (_, index) => trade(`future${index}`, `futureOther${index}`, 100, base * 4, NOW + 1)),
  ...Array.from({ length: 13 }, (_, index) => trade(`self${index}`, `self${index}`, 100, base * 4)),
  ...Array.from({ length: 13 }, (_, index) => ({ ...trade(`systemBuyer${index}`, `system_${index}`, 100, base * 4), system: false })),
  ...Array.from({ length: 13 }, (_, index) => ({ ...trade(`buyer${index}`, `seller${index}`, 100, base * 4), system: true })),
  ...Array.from({ length: 13 }, (_, index) => trade(`outside${index}`, `outsideOther${index}`, 100, base * 4 + .01)));
assert.equal(rewards.referencePrice(create(), config, ITEM, honest.concat(invalid), NOW), base,
  'Malformed, self, system, stale, future or out-of-band receipts influenced valuation');
const fallback = create({ reference: { [ITEM]: { value: base * 2, at: NOW - HOUR } } });
close(rewards.referencePrice(fallback, config, ITEM, [], NOW), base * 2 * (1 - config.reference.maxChangePerHour),
  'Sparse fallback jumped across the hourly price limit');
const malformed = create({ reference: { [ITEM]: { value: Infinity, at: NOW },
  pistol: { value: -2, at: NOW }, pickaxe: { value: 20, at: 'broken' } } });
assert.deepEqual(malformed.reference, {});
assert.equal(rewards.referencePrice(malformed, config, ITEM, [], NOW), base);
assert.equal(rewards.referencePrice(malformed, config, 'missing_sku', honest, NOW), 0);

// Whole-hour and frequent fractional calls use the same compounded bound.
const high = honest.map(row => ({ ...row, price: base * 4 }));
const stepping = create({ reference: { [ITEM]: { value: base, at: NOW } } });
for (let minute = 1; minute <= 60; minute++) {
  const at = NOW + minute * HOUR / 60;
  rewards.referencePrice(stepping, config, ITEM, high, at);
  const current = stepping.reference[ITEM].value;
  close(rewards.referencePrice(stepping, config, ITEM, high, at), current, 'Repeated same-time quote added a price step');
}
close(stepping.reference[ITEM].value, base * (1 + config.reference.maxChangePerHour), 'Minute quotes exceeded the hourly growth bound');
const restored = create(clone(stepping), config, NOW + HOUR);
assert.deepEqual(restored.reference, stepping.reference, 'Restart discarded a valid old reference');
close(rewards.referencePrice(restored, config, ITEM, high, NOW + HOUR), stepping.reference[ITEM].value,
  'Restart granted another price step at the same timestamp');
close(rewards.referencePrice(restored, config, ITEM, high, NOW + 2 * HOUR),
  base * Math.pow(1 + config.reference.maxChangePerHour, 2), 'Second hour violated the growth limit');
const declining = create({ reference: { [ITEM]: { value: base * 2, at: NOW } } });
for (let minute = 1; minute <= 60; minute++) rewards.referencePrice(declining, config, ITEM, [], NOW + minute * HOUR / 60);
close(declining.reference[ITEM].value, base * 2 * (1 - config.reference.maxChangePerHour), 'Fractional fallback exceeded the hourly decline bound');

// The reference feeds actual procurement and caravan quotes without creating
// currency/stock. Completed supplies still use a finite shared warehouse.
const supply = create({ treasury: 10000, stock: { [ITEM]: [{ c: 100, qty: 3, t: NOW, source: 'reference_fixture' }] } });
rewards.noteDemand(supply, config, ITEM, 10, NOW);
const metricsBeforeQuote = clone(supply.metrics);
for (const mode of Object.keys(config.caravanSell)) {
  const offers = rewards.supplyOffers(supply, config, mode, () => actualTrades, NOW);
  const offer = offers.find(row => row.id === ITEM);
  assert(offer && offer.qty === 3);
  assert.equal(offer.price, Math.max(Math.ceil(base * config.caravanSell[mode]), rewards.itemPrice(supply, config, ITEM) + 1));
  const hub = rewards.availableOrder(supply, config, ITEM), remote = rewards.availableOrder(supply, config, ITEM, 0, config.caravanBuy[mode]);
  assert(remote.price < hub.price && offer.price > hub.price, `${mode}: reference allowed a profitable supply round trip`);
}
assert.deepEqual(supply.metrics, metricsBeforeQuote, 'Reference quotes minted money or procurement activity');
const purchase = rewards.buySupplies(supply, config, [{ id: ITEM, qty: 2 }], 'pve', () => actualTrades, NOW);
assert(purchase.ok, purchase.error);
assert(rewards.applySupplyPurchase(supply, config, purchase, NOW).ok);
assert.equal(rewards.stockCount(supply, ITEM), 1);
assert.equal(rewards.applySupplyPurchase(supply, config, purchase, NOW).ok, false, 'Purchase replay spent stock again');
const supplyRestored = create(clone(supply), config, NOW);
assert.equal(rewards.stockCount(supplyRestored, ITEM), 1);
assert.deepEqual(supplyRestored.supplyReserve, supply.supplyReserve);
assert.deepEqual(supplyRestored.reference, supply.reference);

// A verification with no new history is read-only. Below authored value, even
// a one-millisecond upward fallback can cross a ceil() boundary and otherwise
// reject a perfectly valid purchase before anything in the market changed.
const boundary = create({ treasury: 1000, stock: { [ITEM]: [{ c: 100, qty: 2, t: NOW }] },
  reference: { [ITEM]: { value: 20, at: NOW } } });
assert.equal(rewards.referencePrice(boundary, config, ITEM, [], NOW), 20);
const boundaryBeforeRead = clone(boundary), cachedTargets = boundary._referenceTargets;
assert.equal(rewards.referencePrice(boundary, config, ITEM, null, NOW + HOUR), 20);
assert.deepEqual(clone(boundary), boundaryBeforeRead, 'Read-only verification moved reference value or timestamp');
assert.equal(boundary._referenceTargets, cachedTargets, 'Read-only verification replaced its observation cache');
const boundaryQuote = rewards.buySupplies(boundary, config, [{ id: ITEM, qty: 1 }], 'peaceful', () => null, NOW);
assert(boundaryQuote.ok && boundaryQuote.rows[0].unitPrice === 22);
const referenceBeforeApply = clone(boundary.reference);
assert(rewards.applySupplyPurchase(boundary, config, boundaryQuote, NOW + 1).ok,
  'A one-millisecond ceiling boundary rejected a legitimate authoritative quote');
assert.deepEqual(boundary.reference, referenceBeforeApply, 'Applying a valid supply purchase invented a new price observation');
assert.equal(rewards.stockCount(boundary, ITEM), 1);
const readonlyEmpty = create();
assert.equal(rewards.referencePrice(readonlyEmpty, config, ITEM, null, NOW), base);
assert.deepEqual(readonlyEmpty.reference, {}, 'Read-only fallback wrote a new reference');
assert.equal(readonlyEmpty._referenceTargets, undefined, 'Read-only fallback created an observation cache');

// Read-only verification still recomputes the real current price and checks
// finite inventory/revision. It does not trust totals or stale line prices.
const verify = create({ treasury: 1000, stock: { [ITEM]: [{ c: 100, qty: 2, t: NOW }] },
  reference: { [ITEM]: { value: 20, at: NOW } } });
const verifiedQuote = rewards.buySupplies(verify, config, [{ id: ITEM, qty: 1 }], 'peaceful', () => null, NOW);
const beforeForged = clone(verify);
for (const forged of [{ ...verifiedQuote, total: verifiedQuote.total - 1 },
  { ...verifiedQuote, rows: verifiedQuote.rows.map(row => ({ ...row, unitPrice: row.unitPrice - 1 })) },
  { ...verifiedQuote, rows: verifiedQuote.rows.map(row => ({ ...row, replacementPrice: row.replacementPrice + 1 })) },
  { ...verifiedQuote, revision: verifiedQuote.revision - 1 }]) {
  assert.equal(rewards.applySupplyPurchase(verify, config, forged, NOW + 1).ok, false,
    'A forged price, replacement funding or revision passed verification');
  assert.deepEqual(clone(verify), beforeForged, 'Rejecting a forged quote changed market state');
}
verify.reference[ITEM] = { value: 21, at: NOW + 1 };
const beforeActualPriceChange = clone(verify);
assert.equal(rewards.applySupplyPurchase(verify, config, verifiedQuote, NOW + 1).ok, false,
  'A quote survived a real authoritative price change at unchanged stock revision');
assert.deepEqual(clone(verify), beforeActualPriceChange);
verify.reference[ITEM] = { value: 20, at: NOW };
verify.stock[ITEM][0].qty = 0;
const beforeStockLoss = clone(verify);
assert.equal(rewards.applySupplyPurchase(verify, config, verifiedQuote, NOW + 1).ok, false,
  'A quote survived exhaustion of its real warehouse stock');
assert.deepEqual(clone(verify), beforeStockLoss);

// Residual limit: four colluding accounts with a majority of meaningful
// executed volume can still move the reference within the step bound.
const volumeCollusion = honest.concat(washes.map(row => ({ ...row, qty: 100 })));
const residual = rewards.referencePrice(create(), config, ITEM, volumeCollusion, NOW);
assert(residual > base && residual <= base * (1 + config.reference.maxChangePerHour),
  'The test incorrectly claims to identify all economically funded multi-account collusion');
console.log(JSON.stringify({ ok: true, reproducedAttack: { honestUnits: 1200, washUnits: 13,
  base, reference: attacked.reference[ITEM].value }, concentrationCaps: config.reference,
  meaningfulVolumeCollusion: { honestUnits: 1200, washUnits: 1300, reference: residual,
    fullyProtected: false }, contracts: ['actual retained auction history', 'volume-weighted median',
    'pair and participant caps', 'split/merge invariance after sample gates', 'invalid/sparse fallback',
    'unchanged quote cache', 'fractional hourly bounds', 'restart', 'real procurement/supply conservation',
    'read-only verification at rounding boundary', 'forged/stale price, funding, revision and stock rejection'] }));
