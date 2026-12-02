'use strict';
const assert = require('node:assert/strict');
const observation = require('./reward-world-observation');
const reward = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const HOUR = 3600000, START = 1800000000000;
const items = [
  { id: 'ore', category: 'materials', materialKind: 'raw', basePrice: 7, tier: 1, conditionMode: 'none' },
  { id: 'ammo9', category: 'ammo', basePrice: 11, tier: 2, conditionMode: 'none' },
  ...[1, 2, 3, 4, 5].map(tier => ({ id: `gun${tier}`, category: 'weapons', basePrice: tier * 100,
    tier, conditionMode: 'runtime' }))
];
const config = reward.normalizeConfig({ startingTreasury: 0, treasuryShare: .2,
  tierMoney: [1, 1, 1, 1, 1], dangerMoney: { pve: 1 }, dropChance: 0 });
function world(wallets = [1000, 1000, 1000, 1000]) {
  const agents = new Map(wallets.map((wallet, index) => [`a${index}`, { id: `a${index}`, wallet,
    active: true, activeMs: 0, workedMs: 0, inventory: new Map(), conditions: new Map() }]));
  return { agents, book: reward.attachCatalog(reward.normalizeState({}, config, START), items),
    config, items: new Map(items.map(row => [row.id, { ...row }])), auction: auction.normalizeMarketStore(null),
    cash: { externalIssued: 0, externalBurned: 0, externalTransferred: 0, bySource: {} },
    activities: { monetary: { issued: 0, burned: 0, transferred: 0, custody: 0 } },
    openingMarks: wallets.reduce((a, b) => a + b, 0), now: START, hour: 0, events: [],
    observation: { basket: [{ itemId: 'ore', weight: .75 }, { itemId: 'ammo9', weight: .25 }],
      minTrades: 3, minVolume: 5, minParticipants: 4, minCoverage: .6 } };
}
function trades(hour, prices = { ore: 10, ammo9: 20 }) {
  return Object.entries(prices).flatMap(([itemId, unitPrice]) => Array.from({ length: 4 }, (_, index) => ({
    kind: 'trade', txnId: `${hour}:${itemId}:${index}`, at: START + hour * HOUR, hour,
    buyerId: `buyer${index}`, sellerId: `seller${index}`, itemId, qty: 2, unitPrice, tax: 1, fee: 0, source: 'auction'
  })));
}
function advance(w, hour, events = []) {
  w.hour = hour; w.now = START + hour * HOUR; w.events = events;
  w.lastPhase = { hour: hour - 1, from: w.now - HOUR, through: w.now, eventsDropped: 0 };
  for (const agent of w.agents.values()) { agent.activeMs = hour * HOUR; agent.workedMs = hour * HOUR / 2; }
}
const fingerprint = w => JSON.stringify(w, (_key, row) => row instanceof Map ? [...row] : row);

assert.equal(observation.distribution([0, 0, 0, 100]).gini, .75);
assert.equal(observation.distribution([10, 10, 10, 10]).gini, 0);
assert.equal(observation.distribution([]).gini, null);
assert.equal(observation.distribution([0, 0]).gini, 0);
assert.deepEqual(observation.distribution([0, 10, 20, 30]),
  { owners: 4, total: 60, gini: 5 / 12, p10: 3.0000000000000004, p50: 15, p90: 27,
    top10Share: .5, zeroCashOwners: 1 });
assert.throws(() => observation.distribution([-1]));
assert.throws(() => observation.distribution([Number.MAX_SAFE_INTEGER, 1]), /safe integer/);

// Quiet markets are unmeasured even when catalogs, quotes, rich wallets and
// treasury permission exist. A rich retained owner cannot fund a poor active one.
const quiet = world([0, 0, 0, 1000000]);
quiet.agents.get('a3').active = false;
quiet.book.treasury = 900000;
quiet.items.get('ore').basePrice = 999999;
advance(quiet, 1);
const silent = observation.observe(quiet);
assert.equal(silent.money.custody, 1000000); assert.equal(silent.money.issued, 0);
assert.equal(silent.money.treasuryPermission, 900000); assert.equal(silent.money.difference, 0);
assert.equal(silent.owners.persistentRetainedOwners, 1); assert.equal(silent.owners.retainedWalletCash, 1000000);
assert.equal(silent.owners.activeWalletLiquidity.total, 0); assert.equal(silent.owners.activeWalletLiquidity.p50, 0);
assert.equal(silent.trade.grossValue, 0); assert.equal(silent.trade.basket.eligible, false);
assert.equal(observation.compare(silent, silent).priceIndex.value, null);
assert.equal(silent.moneyPerActiveHour.emitted, 0);
delete quiet.agents.get('a0').activeMs;
assert.equal(observation.observe(quiet).moneyPerActiveHour.emitted, null, 'missing activity time was guessed');

// Quotes, zero-volume attempts, alternate characters of one owner and replayed
// event rows do not become executed turnover or support a measured price index.
const self = world(); advance(self, 1, [
  { kind: 'quote', hour: 0, itemId: 'ore', qty: 1000, unitPrice: 10000 },
  { kind: 'trade', txnId: 'zero', hour: 0, qty: 0 },
  { kind: 'trade', txnId: 'notfilled', hour: 0, executed: false, qty: 10 },
  { kind: 'trade', txnId: 'same', hour: 0, buyerId: 'a0', sellerId: 'a0' },
  { kind: 'trade', txnId: 'alts', hour: 0, buyerId: 'charA', sellerId: 'charB', buyerAccountId: 'owner', sellerAccountId: 'owner' }
]);
const excluded = observation.observe(self);
assert.equal(excluded.trade.units, 0); assert.equal(excluded.trade.grossValue, 0);
assert.equal(excluded.trade.excluded.selfTrades, 2); assert.equal(excluded.trade.excluded.unexecuted, 2);
assert.equal(observation.compare(excluded, excluded).priceIndex.value, null);

const a = world(); advance(a, 1, trades(0));
const immutableBefore = fingerprint(a), low = observation.observe(a);
assert.equal(fingerprint(a), immutableBefore, 'read-only observation mutated world or event objects');
assert.equal(low.trade.grossValue, 240); assert.equal(low.trade.units, 16); assert.equal(low.trade.executedTransactions, 8);
assert.equal(low.trade.basket.coverage, 1);
const b = world(); advance(b, 1, trades(0, { ore: 20, ammo9: 10 }));
const high = observation.observe(b), index = observation.compare(low, high).priceIndex;
assert.equal(index.value, 162.5); assert.equal(index.changePct, 62.5); assert.equal(index.coverage, 1);
b.items.get('ore').basePrice *= 100;
assert.equal(observation.compare(high, observation.observe(b)).priceIndex.value, 100, 'catalog repricing became price inflation');
b.events.push({ ...b.events[0] });
const repeated = observation.observe(b);
assert.equal(repeated.trade.grossValue, high.trade.grossValue); assert.equal(repeated.trade.excluded.duplicates, 1);
const insufficient = world(); insufficient.observation.basket = [{ itemId: 'ore', weight: .5 }, { itemId: 'ammo9', weight: .5 }];
advance(insufficient, 1, trades(0, { ore: 10 }));
assert.equal(observation.compare(observation.observe(insufficient), observation.observe(insufficient)).priceIndex.value, null);
const thin = world(); advance(thin, 1, trades(0).slice(0, 1));
assert.equal(observation.compare(observation.observe(thin), observation.observe(thin)).priceIndex.value, null);
b.lastPhase.eventsDropped = 1;
assert.equal(observation.compare(low, observation.observe(b)).priceIndex.value, null, 'truncated stream supported an inflation claim');
assert.equal(observation.observe(b).production[1].fulfillmentRate, null);
b.lastPhase.eventsDropped = 0; b.eventsDropped = 1;
assert.equal(observation.observe(b).trade.complete, false, 'after-hour supplemental event drops were ignored');

// The monetary adapter is exercised against actual native reward issuance and
// native auction settlement. Every fee/tax is taken from its actual payer once.
const native = world();
const initial = observation.observe(native);
const recipient = native.agents.get('a0');
const award = reward.awardActivity(native.book, config, { eventId: 'native', now: START,
  tier: 1, mode: 'pve', baseMarks: 100, allowGear: false, participants: [{ id: recipient.id, contribution: 1 }] });
recipient.wallet += award.awards[0].marks;
const rules = auction.normalizeMarketRules({}), seller = native.agents.get('a1'), buyer = native.agents.get('a2');
const listing = auction.placeSellOrder(native.auction, { ownerCharacterId: seller.id, ownerName: 'seller',
  itemId: 'ore', category: 'materials', qty: 10, price: 10, durationMs: 86400000 }, rules, START);
assert.ok(listing.ok); seller.wallet -= listing.setupFee;
const fill = auction.takeSellOrder(native.auction, listing.order.id, buyer.id, 4, rules, START + 1);
assert.ok(fill.ok); buyer.wallet -= fill.cost;
native.events = [{ kind: 'trade', txnId: 'actual-fill', hour: 0, buyerId: buyer.id, sellerId: seller.id,
  itemId: 'ore', qty: fill.qty, unitPrice: fill.cost / fill.qty, tax: fill.tax, fee: listing.setupFee, source: 'auction' }];
native.agents.get('a3').wallet -= 7; native.cash.externalBurned = 7; native.cash.bySource.repair = { burned: 7 };
native.cash.bySource['native-auction-list-mirror'] = { transferred: listing.setupFee };
native.cash.bySource['native-auction-purchase-mirror'] = { transferred: fill.cost };
seller.wallet -= 13; native.activities.monetary.custody = 13; native.activities.monetary.transferred = 13;
advance(native, 1, native.events);
const settled = observation.observe(native);
assert.equal(settled.money.issued, award.awards[0].marks);
assert.equal(settled.money.burned, listing.setupFee + fill.tax + 7);
assert.equal(settled.money.difference, 0); assert.equal(settled.money.holdings.shelves, fill.payout);
assert.equal(settled.money.bySource.activities.transferred, 13);
assert.equal(settled.money.walletAdapterHeads.repair.burned, 7);
assert.equal(settled.money.transferred, native.auction.metrics.transferred + 13,
  'native wallet-side debit mirrors duplicated monetary transfer heads');
assert.equal(settled.money.treasuryPermission, award.funding);
assert.equal(settled.trade.grossValue, fill.cost); assert.equal(settled.trade.units, fill.qty);
const nativeSummary = observation.summarize(native, [initial]);
assert.equal(nativeSummary.windows['7d'].money.difference, 0);
assert.equal(nativeSummary.windows['7d'].moneyPerActiveHour.emitted, award.awards[0].marks / 4);
assert.equal(nativeSummary.windows['7d'].trade.priceIndex.value, null);

// All five tiers distinguish manufactured physical units/distinct SKUs from
// repeated procurement circulation. A native demand quote is not fulfillment.
const goods = world();
for (let tier = 1; tier <= 5; tier++) {
  reward.recordItemFlow(goods.book, config, { crafted: [{ id: `gun${tier}`, qty: tier }] }, START);
  goods.book.stock[`gun${tier}`] = [{ qty: tier, c: 100 }];
  goods.book.orders[`gun${tier}`] = { requested: 99999, issued: 99999 };
}
advance(goods, 1, [1, 2, 3, 4, 5].flatMap(tier => [
  { kind: 'fulfillment', hour: 0, itemId: `gun${tier}`, requested: 10, fulfilled: tier, source: 'reward' },
  { kind: 'procurement', hour: 0, itemId: `gun${tier}`, qty: 100 }
]));
const products = observation.observe(goods);
for (let tier = 1; tier <= 5; tier++) {
  assert.equal(products.production[tier].manufacturedGearUnits, tier);
  assert.equal(products.production[tier].manufacturedGearProducts, 1);
  assert.equal(products.production[tier].procuredGearUnits, 100);
  assert.equal(products.production[tier].stockUnits, tier);
  assert.equal(products.production[tier].requested, 10); assert.equal(products.production[tier].fulfilled, tier);
  assert.equal(products.production[tier].fulfillmentRate, tier / 10);
}
assert.equal(products.trade.grossValue, 0, 'procured gear or created wallets became auction volume');
goods.events = [{ kind: 'fulfillment', hour: 0, itemId: null, tier: 5, requested: 2, fulfilled: 0, source: 'reward' }];
const noGear = observation.observe(goods);
assert.equal(noGear.production[5].requested, 2); assert.equal(noGear.production[1].requested, 0,
  'a missing T5 random reward was silently assigned to T1');
goods.events = [
  { kind: 'fulfillment', hour: 0, itemId: 'ore', requested: 10, fulfilled: 10, source: 'quest', stockBacked: false },
  { kind: 'fulfillment', hour: 0, itemId: 'ammo9', requested: 10, fulfilled: 7, source: 'cache', stockRequested: 6, stockFulfilled: 3 }
];
const authored = observation.observe(goods);
assert.equal(authored.production[1].requested, 0); assert.equal(authored.production[1].nonStockFulfilled, 10,
  'natural authored grant was called fulfilled warehouse stock');
assert.equal(authored.production[2].requested, 6); assert.equal(authored.production[2].fulfilled, 3);
assert.equal(authored.production[2].nonStockFulfilled, 4);
goods.events = [{ kind: 'fulfillment', hour: 0, itemId: 'ore', requested: 1, fulfilled: 1, source: 'quest' }];
const unknownSource = observation.observe(goods);
assert.equal(unknownSource.production[1].requested, 0); assert.equal(unknownSource.production[1].fulfillmentRate, null);
assert.equal(unknownSource.production[1].unclassifiedRequested, 1);
delete goods.cash.externalTransferred;
assert.equal(observation.observe(goods).money.transferred, null, 'unknown external transfers were guessed');

// Persist a bounded 30-day hourly timeline and its starting counter boundary.
// Reobserving one completed hour replaces the sample and cannot double volume.
const long = world(), history = [];
for (let hour = 0; hour <= 800; hour++) {
  advance(long, hour, hour ? trades(hour - 1, { ore: hour < 700 ? 10 : 20, ammo9: 20 }) : []);
  history.push(observation.observe(long));
}
const summary = observation.summarize(long, history);
assert.equal(summary.history.samples.length, 721);
assert.equal(summary.history.samples[0].hour, 80); assert.equal(summary.history.samples.at(-1).hour, 800);
assert.equal(summary.windows['7d'].observedHours, 168); assert.equal(summary.windows['7d'].fullWindow, true);
assert.equal(summary.windows['30d'].observedHours, 720); assert.equal(summary.windows['30d'].fullWindow, true);
assert.equal(summary.windows['30d'].trade.units, 720 * 16);
assert.equal(summary.windows['7d'].activeHours, 168 * 4);
assert.ok(summary.windows['30d'].trade.priceIndex.value > 100);
const persisted = JSON.parse(JSON.stringify(summary.history));
const repeatedSummary = observation.summarize(long, persisted);
assert.deepEqual(repeatedSummary, summary);
assert.equal(observation.compare(summary, repeatedSummary).priceIndex.value, 100);
assert.equal(observation.compare(summary, repeatedSummary).turnover.grossValue, 0);
const gap = observation.summarize(long, persisted.samples.filter(row => row.hour !== 799));
assert.equal(gap.windows['7d'].continuousHourlyCoverage, false);
assert.equal(gap.windows['7d'].trade.priceIndex.value, null);
assert.equal(gap.windows['7d'].production[1].fulfillmentRate, null);
assert.equal(observation.compare(summary, gap).priceIndex.value, null, 'comparison ignored a gap in persisted trade history');
assert.throws(() => observation.summarize(long, [{ ...history[0], hour: 801 }]), /future/);

// Tiny actual individual-world adapter check: genuine native listing/fill and
// a peer transfer, then one reserved hour with only the poor owner online.
// This does not run any economic cohort or old baseline.
const core = require('./reward-world-model');
const actual = core.createWorld({ seedProfile: 'none', profile: 'young', agents: [
  { id: 'rich', wallet: 1000, role: 'producer', inventory: [{ id: 'ore', qty: 20 }] },
  { id: 'poor', wallet: 0, role: 'hunter', inventory: [] }
] });
assert.ok(core.transferCash(actual, 'rich', 'poor', 50, 'peer-payment').ok);
assert.ok(core.list(actual, 'rich', 'ore', 10, 5).ok);
assert.ok(core.buyAuction(actual, 'poor', 'ore', 2).ok);
const direct = observation.observe(actual), actualCash = core.conservation(actual).cash;
assert.equal(direct.money.issued, actualCash.issued); assert.equal(direct.money.burned, actualCash.burned);
assert.equal(direct.money.custody, actualCash.custody); assert.equal(direct.money.difference, 0);
assert.equal(direct.money.bySource.external.transferred, 50);
assert.equal(direct.money.transferred, actual.auction.metrics.transferred + 50);
assert.equal(direct.trade.grossValue, 10); assert.equal(direct.trade.units, 2);
assert.equal(direct.trade.basket.eligible, false, 'a single actual fill passed the sample guard');
assert.deepEqual(observation.observe(core.restart(actual)), direct);
core.step(actual, { activeIds: ['poor'], reservedIds: ['poor'] });
const retained = observation.observe(actual);
assert.equal(retained.owners.persistentRetainedOwners, 1); assert.equal(retained.owners.activeOwners, 1);
assert.equal(retained.owners.activeWalletLiquidity.total, actual.agents.get('poor').wallet);
assert.equal(retained.owners.retainedWealth.total, actual.agents.get('rich').wallet + actual.auction.shelves.rich.silver);
assert.equal(retained.money.difference, 0); assert.equal(retained.owners.onlineActiveHours, 1);
console.log('Reward world observation OK: native monetary conservation, persistent individual wealth, Gini/quantiles, silent/self/quoted markets, guarded executed-trade fixed basket, all-tier fulfillment/manufacturing versus circulation, immutable restart and bounded 7/30-day history.');
