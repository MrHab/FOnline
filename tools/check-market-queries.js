#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const market = require('../src/server/faction-market');
const clone = value => structuredClone(value), START = 1780000000000;

function history(api) {
  let book = api.normalizeMarketStore(), at = START;
  const rules = api.normalizeMarketRules(api.DEFAULT_RULES), durationMs = rules.durationChoicesMs[0], transcript = [];
  const sell = (ownerCharacterId, itemId, qty, price, extra = {}) => api.placeSellOrder(book,
    { ownerCharacterId, ownerName: ownerCharacterId, itemId, qty, price, durationMs, ...extra }, rules, at);
  const buy = (ownerCharacterId, itemId, qty, price) => api.placeBuyOrder(book,
    { ownerCharacterId, ownerName: ownerCharacterId, itemId, qty, price, durationMs }, rules, at);
  function queries() {
    const before = JSON.stringify(book), result = {
      all: clone(api.activeOrders(book, at)),
      owners: Object.fromEntries(['seller_a', 'seller_b', 'seller_c', 'buyer_a', 'buyer_b', 'seller_a!!', 'none']
        .map(owner => [owner, clone(api.ordersOf(book, owner, String(at)))])),
      sides: Object.fromEntries(['ammo9', 'ore', 'wood', 'pistol', 'ammo9!!', 'missing'].flatMap(id => ['sell', 'buy']
        .map(side => [`${id}:${side}`, { rows: clone(api.bookSide(book, id, side, String(at))), best: api.bestPrice(book, id, side, at) }])))
    };
    assert.equal(JSON.stringify(book), before, 'Query mutated native book'); return result;
  }
  function record(label, result) {
    transcript.push({ label, at, result: clone(result), queries: queries(), book: clone(book) }); return result;
  }
  const a = record('same-time-sell-a', sell('seller_a', 'ammo9', 3, 10)); assert(a.ok);
  const b = record('same-time-sell-b', sell('seller_b', 'ammo9', 3, 10)); assert(b.ok);
  record('unrelated-sku-same-time', sell('seller_c', 'ore', 2, 1));
  assert.deepEqual(api.bookSide(book, 'ammo9', 'sell', at).map(row => row.id), [a.order.id, b.order.id]);
  const matched = record('equal-createdAt-stable-cross-fill', buy('buyer_a', 'ammo9', 4, 10));
  assert(matched.ok); assert.deepEqual(matched.fills.map(row => [row.orderId, row.qty]), [[a.order.id, 3], [b.order.id, 1]]);
  const taken = record('same-clock-partial-fill', api.takeSellOrder(book, b.order.id, 'buyer_b', 1, rules, at));
  assert(taken.ok && taken.qty === 1 && book.orders[b.order.id].qty === 1);
  const c = record('same-clock-new-cheaper-order', sell('seller_c', 'ammo9', 2, 9)); assert(c.ok);
  assert.deepEqual(api.bookSide(book, 'ammo9', 'sell', at).map(row => row.id), [c.order.id, b.order.id]);
  record('wrong-owner-cancel-rejected', api.cancelOrder(book, b.order.id, 'buyer_a', at));
  assert(book.orders[b.order.id]);
  const cancelled = record('same-clock-cancel-current-row', api.cancelOrder(book, b.order.id, 'seller_b', at));
  assert(cancelled.ok && !book.orders[b.order.id]);
  const wood = record('funded-buy-escrow', buy('buyer_b', 'wood', 4, 2)); assert(wood.ok && wood.escrow === 8);
  const sold = record('same-clock-partial-buy-fill', api.takeBuyOrder(book, wood.order.id, 'seller_a', 1, [], rules, at));
  assert(sold.ok && book.orders[wood.order.id].escrow === 6);
  const pistol = record('runtime-instance-sell', sell('seller_a', 'pistol', 1, 40,
    { records: [{ id: 'ui_private_weapon', baseId: 'pistol', condition: 62, loaded: 7, weaponMods: {} }] })); assert(pistol.ok);
  at += 100;
  const repriced = record('reprice-replaces-map-and-priority', api.updateOrder(book, c.order.id, 'seller_c',
    { qty: 2, price: 8, durationMs, availableSilver: 1000 }, rules, at)); assert(repriced.ok);
  const counterBefore = book.counter, normalized = api.normalizeMarketStore(JSON.parse(JSON.stringify(book)));
  book = normalized; assert.equal(book.counter, counterBefore); record('JSON-normalize-restart', { ok: true });
  record('post-restart-instance-fill', api.takeSellOrder(book, pistol.order.id, 'buyer_a', 1, rules, at));
  const end = START + durationMs;
  at = end - 1; record('one-ms-before-expiry', { ok: true });
  assert(api.bookSide(book, 'wood', 'buy', at).some(row => row.id === wood.order.id));
  at = end; record('exact-expiry-queries-no-native-expire-yet', { ok: true });
  assert(!api.bookSide(book, 'wood', 'buy', at).some(row => row.id === wood.order.id));
  const rejected = record('expired-order-take-rejected', api.takeBuyOrder(book, wood.order.id, 'seller_a', 1, [], rules, at));
  assert.equal(rejected.ok, false);
  record('native-expire-refunds-remaining-only', api.expireOrders(book, rules, at));
  assert.equal(api.shelfFor(book, 'buyer_b').silver, 6);
  const afterExpire = JSON.stringify(book.metrics);
  record('repeat-expire-no-second-refund', api.expireOrders(book, rules, at));
  assert.equal(JSON.stringify(book.metrics), afterExpire);
  // The repriced order has later native priority/expiry and remains available.
  assert(api.bookSide(book, 'ammo9', 'sell', at).some(row => row.id === c.order.id));
  at += 100; record('repriced-order-actual-later-expiry', api.expireOrders(book, rules, at));
  assert(!api.bookSide(book, 'ammo9', 'sell', at).length);
  book = api.normalizeMarketStore(JSON.parse(JSON.stringify(book))); record('final-restart', { ok: true });
  return transcript;
}
const transcript = history(market);
assert.equal(transcript.length, 21);
console.log('Market query ordering OK: 21 native mutation checkpoints; FIFO, partial fills, cancel, escrow/refunds, expiry and JSON restart.');
