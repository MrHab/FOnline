#!/usr/bin/env node
'use strict';

// Reconcile persisted buy promises with REAL escrow. Missing collateral is not
// generated from price*quantity; excess remains with the same owner's custody.
const assert = require('node:assert/strict');
const market = require('../src/server/faction-market');
const NOW = Date.UTC(2026, 9, 14, 12), DAY = 86400000;
const clone = value => JSON.parse(JSON.stringify(value));
const rules = market.normalizeMarketRules();
const buy = (escrow, overrides = {}) => ({ id: 'buy_fixture', side: 'buy', itemId: 'ore', qty: 10, price: 10,
  ownerCharacterId: 'fixture-buyer', createdAt: NOW - 1, expiresAt: NOW + DAY, escrow, ...overrides });
const original = (escrow, overrides = {}, extra = {}) => ({ orders: { buy_fixture: buy(escrow, overrides) }, ...extra });
const custody = store => [...Object.values(store.orders).filter(row => row.side === 'buy').map(row => row.escrow),
  ...Object.values(store.shelves).map(row => row.silver),
  ...(store.monetaryQuarantine || []).map(row => row.heldSilver || 0)]
  .reduce((total, amount) => total + BigInt(amount), 0n);
const settleToSeller = (book, requestQty, incoming = false) => {
  const result = incoming ? market.placeSellOrder(book, { ownerCharacterId: 'fixture-seller', itemId: 'ore',
    qty: requestQty, price: 1, durationMs: DAY }, rules, NOW)
    : market.takeBuyOrder(book, 'buy_fixture', 'fixture-seller', requestQty, [], rules, NOW);
  assert(result.ok, JSON.stringify(result));
  return result;
};
for (const [saved, expectedQty, held, refunded] of [[95, 9, 90, 5], [103, 10, 100, 3], [5, 0, 0, 5], [0, 0, 0, 0]]) {
  const input = original(saved), untouched = clone(input);
  const book = market.normalizeMarketStore(input);
  assert.equal(book.orders.buy_fixture?.qty || 0, expectedQty);
  assert.equal(book.orders.buy_fixture?.escrow || 0, held);
  assert.equal(book.shelves['fixture-buyer']?.silver || 0, refunded);
  assert.equal(custody(book), BigInt(saved), 'Normalization created or destroyed saved collateral');
  assert.equal(book.metrics.issued, 0); assert.equal(book.metrics.burned, 0);
  assert.equal(book.metrics.transferred, refunded);
  assert.deepEqual(input, untouched, 'Normalizer changed its input save before commit');
  const restored = market.normalizeMarketStore(clone(book));
  assert.deepEqual(clone(restored), clone(book), 'Restart repeated an escrow refund or lost its diagnostic');
  const view = market.publicMarket(book, 'fixture-buyer', rules, NOW, { itemId: 'ore' });
  assert(!Object.hasOwn(view, 'monetaryDiagnostics') && !Object.hasOwn(view, 'monetaryQuarantine'),
    'Private migration paths or quarantined raw rows leaked into the public market response');
  if (expectedQty) {
    const opening = custody(book), taken = settleToSeller(book, 999);
    assert.equal(taken.qty, expectedQty);
    assert.equal(custody(book) + BigInt(taken.proceeds) + BigInt(taken.tax), opening,
      'A normalized shortage promised more seller proceeds than real collateral');
    assert.equal(market.takeBuyOrder(book, 'buy_fixture', 'fixture-seller', 1, [], rules, NOW).ok, false);
  }
}

// Missing/unsafe balances are retained as quarantined evidence, not replaced by
// the notional order price. Both metadata collections survive later restarts.
for (const invalid of [undefined, null, -1, 1.5, Infinity, NaN, Number.MAX_SAFE_INTEGER + 1, 'invalid']) {
  const input = original(invalid);
  if (invalid === undefined) delete input.orders.buy_fixture.escrow;
  const book = market.normalizeMarketStore(input);
  assert.equal(book.orders.buy_fixture, undefined, 'Unbacked invalid order stayed executable');
  assert.equal(custody(book), 0n);
  assert(book.monetaryDiagnostics.some(row => row.code === 'invalid_buy_escrow'));
  assert.equal(book.monetaryQuarantine.length, 1);
  const first = clone(book), second = market.normalizeMarketStore(first), third = market.normalizeMarketStore(clone(second));
  assert.deepEqual(clone(second), first);
  assert.deepEqual(clone(third), first, 'Invalid collateral regenerated a promise or repeated diagnostic evidence');
  assert.equal(market.takeBuyOrder(third, 'buy_fixture', 'fixture-seller', 1, [], rules, NOW).ok, false);
  assert.equal(third.metrics.issued, 0);
}
const invalidShelf = market.normalizeMarketStore({ shelves: { 'fixture-buyer': { silver: Infinity, items: [] } } });
assert(invalidShelf.monetaryDiagnostics.some(row => row.code === 'invalid_shelf_money'));
assert.equal(invalidShelf.monetaryQuarantine.length, 1);
assert.deepEqual(clone(market.normalizeMarketStore(clone(invalidShelf))), clone(invalidShelf));
const orphan = market.normalizeMarketStore(original(100, { ownerCharacterId: '' }));
assert.equal(custody(orphan), 100n, 'Known money with an unresolved owner vanished');
assert.equal(orphan.monetaryQuarantine[0].heldSilver, 100);

// The promised product can exceed safe integer even though real money and
// every component are valid. Coverage is calculated with BigInt exactly.
{
  const book = market.normalizeMarketStore(original(Number.MAX_SAFE_INTEGER,
    { qty: Number.MAX_SAFE_INTEGER, price: 2 }));
  assert.equal(book.orders.buy_fixture.qty, Number(BigInt(Number.MAX_SAFE_INTEGER) / 2n));
  assert.equal(book.orders.buy_fixture.escrow, Number.MAX_SAFE_INTEGER - 1);
  assert.equal(book.shelves['fixture-buyer'].silver, 1);
  assert.equal(custody(book), BigInt(Number.MAX_SAFE_INTEGER));
  const restored = market.normalizeMarketStore(clone(book));
  assert.equal(custody(restored), BigInt(Number.MAX_SAFE_INTEGER));
  assert.equal(restored.metrics.transferred, 1);
  const result = settleToSeller(restored, 1);
  assert.equal(result.value, 2);
  assert.equal(custody(restored) + BigInt(result.proceeds) + BigInt(result.tax), BigInt(Number.MAX_SAFE_INTEGER));
}

// Even a live noncanonical excess must be returned when the final fill deletes
// its order, for both instant and crossing seller paths.
for (const crossing of [false, true]) {
  const book = market.normalizeMarketStore(original(100));
  book.orders.buy_fixture.escrow = 107; // a real extra seven units in fixture custody
  const opening = custody(book), beforeBurned = book.metrics.burned, beforeTransferred = book.metrics.transferred;
  const result = settleToSeller(book, 10, crossing);
  const seller = crossing ? result.proceeds - result.setupFee : result.proceeds;
  assert.equal(book.orders.buy_fixture, undefined);
  assert.equal(book.shelves['fixture-buyer'].silver, 7);
  assert.equal(custody(book) + BigInt(seller) + BigInt(book.metrics.burned - beforeBurned), opening);
  assert.equal(book.metrics.transferred - beforeTransferred, result.proceeds + 7);
  const restored = market.normalizeMarketStore(clone(book));
  assert.equal(restored.shelves['fixture-buyer'].silver, 7);
  assert.deepEqual(restored.metrics, book.metrics);
}

// A valid shelf at capacity keeps excess in a safe currency quarantine lot
// rather than overflowing a number or deleting the newly released money.
{
  const book = market.normalizeMarketStore(original(103, {}, {
    shelves: { 'fixture-buyer': { silver: Number.MAX_SAFE_INTEGER, items: [] } }
  }));
  assert.equal(book.shelves['fixture-buyer'].silver, Number.MAX_SAFE_INTEGER);
  assert.equal(book.orders.buy_fixture.escrow, 100);
  assert.equal(book.monetaryQuarantine[0].heldSilver, 3);
  assert.equal(custody(book), BigInt(Number.MAX_SAFE_INTEGER) + 103n);
  assert.deepEqual(clone(market.normalizeMarketStore(clone(book))), clone(book));
}
console.log('Market escrow custody OK: safe real collateral, shortage quantity reduction, excess/remainder refunds, BigInt coverage, final-fill returns, diagnostic quarantine, private reports, owner/shelf overflow custody and idempotent restart.');
