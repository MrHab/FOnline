#!/usr/bin/env node
'use strict';

// Trusted wallet adapters apply module success results. Counter differences
// must then agree with real custody changes, not listing prices or item counts.
const assert = require('node:assert/strict');
const auction = require('../src/server/faction-market');
const cities = require('../src/server/city-auctions');
const plots = require('../src/server/crafting-plots');
const clone = value => JSON.parse(JSON.stringify(value));
const NOW = Date.UTC(2026, 9, 14, 12), DAY = 86400000, HOUR = 3600000;
const rules = auction.normalizeMarketRules();
const wallet = initial => ({ ...initial });
const pay = (balances, owner, delta) => {
  const next = (balances[owner] || 0) + delta;
  assert(Number.isSafeInteger(next) && next >= 0, `Unsafe actual wallet ${owner}: ${next}`);
  balances[owner] = next;
};
const sum = rows => rows.reduce((total, value) => total + value, 0);
const auctionMoney = (book, balances) => sum(Object.values(balances))
  + sum(Object.values(book.orders).filter(row => row.side === 'buy').map(row => row.escrow))
  + sum(Object.values(book.shelves).map(row => row.silver));
const plotMoney = (state, balances) => sum(Object.values(balances))
  + sum(Object.values(state.payouts)) + sum(Object.values(state.plots).map(row => row.bid?.amount || 0));
const metrics = (actual, expected, message) => assert.deepEqual(actual, {
  issued: 0, burned: 0, transferred: 0, ...expected
}, message);
const conservation = (actual, opening, counters) => assert.equal(actual,
  opening + counters.issued - counters.burned, 'Actual held currency differs from confirmed issues minus burns');
const request = (owner, qty, price, itemId = 'ore') => ({ ownerCharacterId: owner, ownerName: owner,
  itemId, category: 'materials', qty, price, durationMs: DAY });
const seededBook = owner => auction.normalizeMarketStore({ systemBurned: 12345, orders: { seed: {
  id: 'seed', side: 'sell', itemId: 'ore', ownerCharacterId: owner, qty: 2, price: 100,
  createdAt: NOW - 1, expiresAt: NOW + DAY
} } });

// Opening/migration is not retrospective issuance, even for existing seed
// sales. Future counter fields survive normalizers for city and sin books.
for (const normalize of [auction.normalizeMarketStore,
  input => plots.normalizeCraftingPlotState(input)]) {
  metrics(normalize({}).metrics, {});
  assert.deepEqual(normalize({ metrics: { issued: 1000000000001, burned: 700, transferred: 900, futureLegs: 12 } }).metrics,
    { issued: 1000000000001, burned: 700, transferred: 900, futureLegs: 12 });
  metrics(normalize({ metrics: { issued: Infinity, burned: -3, transferred: Number.MAX_SAFE_INTEGER + 1 } }).metrics, {});
}
assert.equal(auction.normalizeMarketStore({ systemBurned: 12345 }).metrics.burned, 0);
const city = cities.normalizeCityMarkets({ books: { settlement: {
  metrics: { issued: 0, burned: 12, transferred: 34, futureLegs: 8 }
} } });
assert.deepEqual(city.books.settlement.metrics, { issued: 0, burned: 12, transferred: 34, futureLegs: 8 });

// Resting buy escrow, matching fill, direct seller proceeds, cancel/refund and
// confirmed shelf withdrawal each have their own gross transfer leg.
{
  const book = auction.normalizeMarketStore(), balances = wallet({ seller: 10000, buyer: 10000, third: 10000 });
  const opening = auctionMoney(book, balances);
  const sell = auction.placeSellOrder(book, request('seller', 20, 10), rules, NOW);
  assert(sell.ok); pay(balances, 'seller', -sell.setupFee);
  metrics(book.metrics, { burned: 3 });
  const buy = auction.placeBuyOrder(book, request('buyer', 30, 12), rules, NOW + 1);
  assert(buy.ok); pay(balances, 'buyer', -buy.spent - buy.escrow - buy.setupFee);
  metrics(book.metrics, { burned: 18, transferred: 310 });
  conservation(auctionMoney(book, balances), opening, book.metrics);
  const direct = auction.takeBuyOrder(book, buy.order.id, 'third', 4, [], rules, NOW + 2);
  assert(direct.ok); pay(balances, 'third', direct.proceeds);
  metrics(book.metrics, { burned: 20, transferred: 356 });
  conservation(auctionMoney(book, balances), opening, book.metrics);
  assert(auction.cancelOrder(book, buy.order.id, 'buyer', NOW + 3).ok);
  metrics(book.metrics, { burned: 20, transferred: 428 });
  pay(balances, 'buyer', 72); auction.commitShelfClaim(book, 'buyer', { silver: 72 });
  metrics(book.metrics, { burned: 20, transferred: 500 });
  pay(balances, 'seller', 190); auction.commitShelfClaim(book, 'seller', { silver: 190 });
  metrics(book.metrics, { burned: 20, transferred: 690 });
  const beforeReplay = clone(book);
  assert.equal(auction.cancelOrder(book, buy.order.id, 'buyer', NOW + 4).ok, false);
  auction.commitShelfClaim(book, 'seller', { silver: 190 });
  assert.deepEqual(clone(book), beforeReplay, 'Duplicate cancel/empty claim moved confirmed currency again');
  conservation(auctionMoney(book, balances), opening, book.metrics);
  assert.deepEqual(auction.normalizeMarketStore(clone(book)).metrics, book.metrics);
}
{
  const book = auction.normalizeMarketStore(), balances = wallet({ buyer: 1000, seller: 1000 });
  const opening = auctionMoney(book, balances);
  const wanted = auction.placeBuyOrder(book, request('buyer', 6, 100), rules, NOW);
  assert(wanted.ok); pay(balances, 'buyer', -wanted.escrow - wanted.setupFee);
  const sold = auction.placeSellOrder(book, request('seller', 4, 99), rules, NOW + 1);
  assert(sold.ok); pay(balances, 'seller', sold.proceeds - sold.setupFee);
  metrics(book.metrics, { burned: 34, transferred: 980 });
  conservation(auctionMoney(book, balances), opening, book.metrics);
  const quotes = clone(book.metrics);
  auction.bestPrice(book, 'ore', 'buy', NOW + 2);
  auction.shelfFor(book, 'seller');
  auction.publicMarket(book, 'seller', rules, NOW + 2, { itemId: 'ore' });
  assert.deepEqual(book.metrics, quotes, 'A quote or item-only view recorded currency');
}

// Tax is fixed on the standing seller. Seed proceeds are a full burn, without
// adding tax to the same full amount a second time.
{
  const book = auction.normalizeMarketStore(), balances = wallet({ seller: 1000, buyer: 1000 });
  const opening = auctionMoney(book, balances);
  const sell = auction.placeSellOrder(book, { ...request('seller', 5, 100), taxPct: .02 }, rules, NOW);
  assert(sell.ok); pay(balances, 'seller', -sell.setupFee);
  const bought = auction.takeSellOrder(book, sell.order.id, 'buyer', 2, rules, NOW + 1);
  assert(bought.ok); pay(balances, 'buyer', -bought.cost);
  metrics(book.metrics, { burned: 11, transferred: 196 });
  conservation(auctionMoney(book, balances), opening, book.metrics);
  pay(balances, 'seller', 196); auction.commitShelfClaim(book, 'seller', { silver: 99999 });
  metrics(book.metrics, { burned: 11, transferred: 392 }, 'Claim counted requested currency instead of the actual shelf withdrawal');
  conservation(auctionMoney(book, balances), opening, book.metrics);
}
for (const matching of [false, true]) {
  const book = seededBook('system_bootstrap'), balances = wallet({ buyer: 1000 });
  const opening = auctionMoney(book, balances);
  const result = matching ? auction.placeBuyOrder(book, request('buyer', 2, 150), rules, NOW)
    : auction.takeSellOrder(book, 'seed', 'buyer', 2, rules, NOW);
  assert(result.ok);
  pay(balances, 'buyer', matching ? -result.spent - result.escrow - result.setupFee : -result.cost);
  metrics(book.metrics, { burned: matching ? 204 : 200 });
  assert.equal(book.systemBurned, 12545);
  assert.equal(book.shelves.system_bootstrap.silver, 0);
  conservation(auctionMoney(book, balances), opening, book.metrics);
  const previous = clone(book.metrics);
  assert.equal(auction.takeSellOrder(book, 'seed', 'buyer', 2, rules, NOW + 1).ok, false);
  assert.deepEqual(book.metrics, previous);
}

// Editing uses only the NEW escrow delta rather than recounting its entire
// reservation. Cancellation/expiry are transfers and never mint refunds.
{
  const book = auction.normalizeMarketStore(), balances = wallet({ buyer: 1000 });
  const opening = auctionMoney(book, balances);
  const initial = auction.placeBuyOrder(book, request('buyer', 10, 10), rules, NOW);
  pay(balances, 'buyer', -initial.escrow - initial.setupFee);
  for (const [index, count] of [10, 5, 15].entries()) {
    const changed = auction.updateOrder(book, initial.order.id, 'buyer', { qty: count, price: 10,
      durationMs: DAY, availableSilver: balances.buyer }, rules, NOW + index + 1);
    assert(changed.ok); pay(balances, 'buyer', changed.balanceDelta);
    metrics(book.metrics, { burned: [2, 2, 4][index], transferred: [100, 150, 250][index] });
    conservation(auctionMoney(book, balances), opening, book.metrics);
  }
  const beforeFailed = clone(book);
  assert.equal(auction.updateOrder(book, initial.order.id, 'buyer', { qty: 500, price: 100,
    availableSilver: 0 }, rules, NOW + 10).ok, false);
  assert.deepEqual(clone(book), beforeFailed, 'Rejected update changed counters or escrow');
  assert.equal(auction.expireOrders(book, rules, NOW + 2 * DAY).length, 1);
  metrics(book.metrics, { burned: 4, transferred: 400 });
  const expiryAgain = clone(book.metrics);
  assert.equal(auction.expireOrders(book, rules, NOW + 2 * DAY).length, 0);
  assert.deepEqual(book.metrics, expiryAgain);
  conservation(auctionMoney(book, balances), opening, book.metrics);
}
{
  const book = auction.normalizeMarketStore(), balances = wallet({ owner: 2000000000002 });
  const opening = auctionMoney(book, balances);
  pay(balances, 'owner', -1000000000001); auction.creditShelfSilver(book, 'owner', 1000000000001);
  auction.creditShelfSilver(book, 'owner', -10);
  metrics(book.metrics, { transferred: 1000000000001 });
  conservation(auctionMoney(book, balances), opening, book.metrics);
}
for (const field of ['burned', 'transferred']) {
  const book = auction.normalizeMarketStore({ metrics: { [field]: Number.MAX_SAFE_INTEGER } });
  const before = clone(book);
  assert.throws(() => field === 'burned'
    ? auction.placeSellOrder(book, request('seller', 1, 100), rules, NOW)
    : auction.placeBuyOrder(book, request('buyer', 1, 1), rules, NOW), RangeError);
  assert.deepEqual(clone(book), before, 'Unsafe cumulative counter failed after mutating the book');
}
const unsafeOrder = auction.normalizeMarketStore();
assert.equal(auction.placeBuyOrder(unsafeOrder, request('buyer', 500, Number.MAX_SAFE_INTEGER), {
  ...rules, maxPrice: Number.MAX_SAFE_INTEGER
}, NOW).ok, false);
metrics(unsafeOrder.metrics, {});

// Rent burns held bids once. Compensation creates money only at the actual
// payout credit; frozen entitlement and earned statistics are not cash.
const cfg = plots.normalizeCraftingPlotConfig({ stationCosts: { weapon_bench: { scrap: 10, wood: 4 } } });
{
  const state = plots.normalizeCraftingPlotState({}, cfg), balances = wallet({ a: 1000, b: 1000, c: 1000 });
  const opening = plotMoney(state, balances);
  const plot = plots.ensurePlot(state, cfg, { locationId: 'settlement', objectId: 'bench', station: 'weapon_bench' });
  plot.stationOwner = { characterId: 'a', name: 'a' }; plot.stationCost = { scrap: 10, wood: 4 };
  plots.freezeStationRefund(plot, cfg, id => ({ scrap: 2, wood: 3 })[id], 'build:bench:1');
  assert.equal(plot.stationRefund.amount, 16); metrics(state.metrics, {});
  assert(plots.placePlotBid(state, cfg, plot.id, { characterId: 'a' }, 100, NOW).ok); pay(balances, 'a', -100);
  plots.settleCraftingPlots(state, cfg, plot.auctionEndsAt);
  metrics(state.metrics, { burned: 100, transferred: 100 });
  const nextBidAt = plot.leaseEndsAt - cfg.auctionHours * HOUR;
  assert(plots.placePlotBid(state, cfg, plot.id, { characterId: 'b' }, 100, nextBidAt).ok); pay(balances, 'b', -100);
  assert(plots.placePlotBid(state, cfg, plot.id, { characterId: 'c' }, 105, nextBidAt + 1).ok); pay(balances, 'c', -105);
  metrics(state.metrics, { burned: 100, transferred: 405 });
  conservation(plotMoney(state, balances), opening, state.metrics);
  pay(balances, 'b', plots.takePayout(state, 'b'));
  metrics(state.metrics, { burned: 100, transferred: 505 });
  const settlesAt = plot.auctionEndsAt;
  plots.settleCraftingPlots(state, cfg, settlesAt);
  metrics(state.metrics, { issued: 16, burned: 205, transferred: 505 });
  conservation(plotMoney(state, balances), opening, state.metrics);
  const previous = clone(state.metrics);
  plots.settleCraftingPlots(state, cfg, settlesAt + 1);
  assert.deepEqual(state.metrics, previous, 'Repeated settlement burned rent or compensated the building twice');
  pay(balances, 'a', plots.takePayout(state, 'a', 8));
  pay(balances, 'a', plots.takePayout(state, 'a'));
  metrics(state.metrics, { issued: 16, burned: 205, transferred: 521 });
  assert.equal(plots.takePayout(state, 'a'), 0);
  plot.earned = 999999;
  const fee = plots.plotCraftFee(plot, cfg, 'b', 100, 1, settlesAt + 2);
  assert(fee.payee === 'c' && fee.fee === 5);
  pay(balances, 'b', -fee.fee); plots.creditPayout(state, fee.payee, fee.fee);
  plot.earned += fee.fee;
  metrics(state.metrics, { issued: 16, burned: 205, transferred: 526 });
  pay(balances, 'c', plots.takePayout(state, 'c'));
  metrics(state.metrics, { issued: 16, burned: 205, transferred: 531 });
  const unleased = plots.ensurePlot(state, cfg, { locationId: 'settlement', objectId: 'free_bench', station: 'weapon_bench' });
  const quoted = clone(state.metrics), freeFee = plots.plotCraftFee(unleased, cfg, 'b', 100, 1, settlesAt + 3);
  assert.deepEqual(state.metrics, quoted, 'Craft fee quote burned currency before any debit');
  pay(balances, 'b', -freeFee.fee); plots.recordUnleasedCraftFee(state, freeFee.fee);
  metrics(state.metrics, { issued: 16, burned: 220, transferred: 531 });
  conservation(plotMoney(state, balances), opening, state.metrics);
  assert.deepEqual(plots.normalizeCraftingPlotState(clone(state), cfg).metrics, state.metrics);
}
{
  const state = plots.normalizeCraftingPlotState({}, cfg), balances = wallet({ builder: 1000, bidder: 1000 });
  const opening = plotMoney(state, balances);
  const plot = plots.ensurePlot(state, cfg, { locationId: 'retiredTown', objectId: 'bench', station: 'weapon_bench' });
  plot.stationOwner = { characterId: 'builder' }; plot.stationCost = { scrap: 10, wood: 4 };
  plots.freezeStationRefund(plot, cfg, id => ({ scrap: 2, wood: 3 })[id], 'build:retired:1');
  assert(plots.placePlotBid(state, cfg, plot.id, { characterId: 'bidder' }, 100, NOW).ok); pay(balances, 'bidder', -100);
  plots.retireLocationPlots(state, cfg, ['retiredTown']);
  metrics(state.metrics, { issued: 16, transferred: 200 });
  conservation(plotMoney(state, balances), opening, state.metrics);
  const before = clone(state);
  assert.deepEqual(plots.retireLocationPlots(state, cfg, ['retiredTown']), []);
  assert.deepEqual(state, before, 'Retirement repeated already credited compensation/refunds');
}
for (const field of ['issued', 'transferred', 'burned']) {
  const state = plots.normalizeCraftingPlotState({ metrics: { [field]: Number.MAX_SAFE_INTEGER } }, cfg);
  const before = clone(state);
  assert.throws(() => field === 'burned' ? plots.recordUnleasedCraftFee(state, 1)
    : plots.creditPayout(state, 'a', 1, field === 'issued' ? { kind: 'issued' } : {}), RangeError);
  assert.deepEqual(state, before, 'Unsafe plot counter failed after moving money');
}
const badBidState = plots.normalizeCraftingPlotState({}, cfg);
const badBidPlot = plots.ensurePlot(badBidState, cfg, { locationId: 'settlement', objectId: 'x' });
assert.equal(plots.placePlotBid(badBidState, cfg, badBidPlot.id, { characterId: 'a' }, Infinity, NOW).ok, false);
assert.equal(plots.placePlotBid(badBidState, cfg, badBidPlot.id, { characterId: 'a' }, Number.MAX_SAFE_INTEGER + 1, NOW).ok, false);
metrics(badBidState.metrics, {});
assert.equal(plots.takePayout(badBidState, 'a', NaN), 0);
console.log('Market/plot monetary metrics OK: confirmed currency conservation, taxes/fees/full seed burns, gross escrow/entitlement/claim legs, edit deltas, rent/compensation, quote no-ops, safe cumulative values, city/restart migration and conservative legacy opening.');
