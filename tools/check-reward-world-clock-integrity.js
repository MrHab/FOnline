#!/usr/bin/env node
'use strict';
// Clock integrity uses actual working model/native modules, with explicit 24h
// authored auction terms. It does not load or patch source text.
const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const budget = require('./reward-world-budget');
const operations = require('./reward-world-budget-operations');
const auction = require('../src/server/faction-market');
const clone = value => structuredClone(value), MINUTE = 60000;
const wire = (core, world) => JSON.parse(JSON.stringify(core.snapshot(world)));
function fixture(core, { clock = 'native', reference = 'native', agents } = {}) {
  const world = core.createWorld({ budgetMode: 'native', sourceMode: 'legacy-v3', strategyMode: 'maintained',
    seedProfile: 'none', nodesPerFamilyTier: 0, agents: agents || [{ id: 'idle', tier: 1, wallet: 100, inventory: [] }] });
  world.options.sourceMode = 'authored'; world.options.clockMode = clock; world.options.referenceMode = reference;
  core.clockAdapter.initialize(world); return world;
}
const report = { cases: [], limitations: ['Dynamic marketChanged and auctionExpiredOrders cannot be reconstructed from aggregate heads; their safe range and disabled-mode zero are validated, while native runDue only increments accepted results.'] };
function restoreCases(core, label) {
  const world = fixture(core);
  core.step(world, { activeIds: [], maxEvents: 3 });
  assert.equal(world.clock.marketTicks, 3);
  const accepted = wire(core, world), restored = core.restore(accepted);
  assert.deepEqual(wire(core, restored), accepted, 'Valid partial-queue restore must be exact');
  let rejected = 0;
  function reject(name, mutate, input = accepted) {
    const malformed = clone(input); mutate(malformed);
    const before = clone(malformed);
    assert.throws(() => core.restore(malformed), undefined, name);
    assert.deepEqual(malformed, before, 'Rejected saved input must remain untouched: ' + name);
    const bare = { options: clone(malformed.options), now: malformed.now, clock: clone(malformed.clock) };
    const bareBefore = clone(bare);
    assert.throws(() => core.clockAdapter.restore(bare), undefined, name + ' pure validator');
    assert.deepEqual(bare, bareBefore, 'Validator must not partially repair corruption: ' + name);
    rejected++;
  }
  for (const key of ['nextMarketAt', 'nextPersistenceAt', 'nextReferenceAt']) {
    reject(key + ' skips one minute', state => { state.clock[key] += MINUTE; });
    reject(key + ' repeats accepted minute', state => { state.clock[key] -= MINUTE; });
  }
  reject('All future heads skip together', state => {
    for (const key of ['nextMarketAt', 'nextPersistenceAt', 'nextReferenceAt']) state.clock[key] += MINUTE;
  });
  const periodic = ['marketTicks', 'referenceTicks', 'monetarySamples', ...(world.clock.auctionTicks !== undefined ? ['auctionTicks'] : [])];
  for (const key of periodic) {
    reject(key + ' overcounts accepted cadence', state => { state.clock[key]++; });
    reject(key + ' resets accepted cadence', state => { state.clock[key] = 0; });
  }
  const counters = [...periodic, 'marketChanged', ...(world.clock.auctionExpiredOrders !== undefined ? ['auctionExpiredOrders'] : [])];
  for (const key of counters) for (const invalid of [-1, 0.5, Number.MAX_SAFE_INTEGER + 1])
    reject(key + ' invalid quantity ' + invalid, state => { state.clock[key] = invalid; });
  reject('Changed ticks exceed market ticks', state => { state.clock.marketChanged = state.clock.marketTicks + 1; });
  reject('Accepted head outside one-minute lattice', state => { state.clock.lastJobAt--; });
  reject('Opening lattice altered', state => { state.clock.initializedAt++; });
  reject('Elapsed time missing from snapshot', state => { delete state.now; });
  const disabled = fixture(core, { clock: 'event-only', reference: 'native' });
  core.step(disabled, { activeIds: [], maxEvents: 2 }); const savedDisabled = wire(core, disabled);
  for (const key of ['marketTicks', 'monetarySamples', ...(disabled.clock.auctionTicks !== undefined ? ['auctionTicks', 'auctionExpiredOrders'] : [])])
    reject('Disabled counter ' + key, state => { state.clock[key] = 1; }, savedDisabled);
  core.step(world); core.step(restored);
  assert.deepEqual(wire(core, restored), wire(core, world), 'Resumed valid queue must execute the same native ticks');
  assert.equal(world.clock.marketTicks, 60);
  assert.equal(world.budget.ledger.lastAudit.gap, 0);
  report.cases.push({ name: label + '-strict-restore', rejectedCorruptions: rejected,
    validMidqueueRestartExact: true, resumedNativeTicks: world.clock.marketTicks });
}
restoreCases(core, 'working-auction-clock');

// Authored JSON exposes hours; production world-economy has parsed them into
// milliseconds. Only the new native-clock experiment takes those native rules.
const defaultDurations = {};
for (const [mode, expectedHours] of [['native', 720], ['event-only', 24]]) {
  const defaults = fixture(core, { clock: mode, reference: 'authored', agents: [
    { id: 'owner', tier: 1, wallet: 1000, inventory: [{ id: 'medkit', qty: 1 }] }
  ] });
  const result = core.list(defaults, 'owner', 'medkit', 1, 10);
  assert(result.ok); assert.equal(result.order.durationMs, expectedHours * core.HOUR);
  assert.equal(result.order.expiresAt - defaults.now, expectedHours * core.HOUR);
  assert.equal(defaults.options.clockMode, mode);
  core.conservation(defaults);
  defaultDurations[mode] = expectedHours;
}
assert.equal(core.economy.auctions.rules.listingLifetimeMs, 720 * core.HOUR);
report.cases.push({ name: 'explicit-native-vs-historical-default-duration',
  hoursByClockMode: defaultDurations, nativeParsedMilliseconds: true });

// Actual native 24h sell + fully funded buy orders. Their escrow/stock remain
// owned while offline and move only to actual native shelves at expiration.
const world = fixture(core, { reference: 'authored', agents: [
  { id: 'seller', tier: 1, wallet: 1000, inventory: [{ id: 'medkit', qty: 2 }] },
  { id: 'buyer', tier: 1, wallet: 1000, inventory: [] }
] });
const seller = world.agents.get('seller'), buyer = world.agents.get('buyer');
const rules = core.economy.auctions.rules;
assert(rules.durationChoicesMs.includes(24 * core.HOUR));
// Explicit authorized native terms avoid conflating expiry with a model's
// default listing-duration policy. These actual caller legs accompany native
// placeSellOrder just as they do core.list: fee debit and bag-to-escrow custody.
const listed = operations.run(world, seller, 'list', () => {
  const current = world.agents.get(seller.id);
  const result = auction.placeSellOrder(world.auction, { ownerCharacterId: current.id,
    ownerName: current.id, itemId: 'medkit', qty: 2, price: 10,
    durationMs: 24 * core.HOUR, category: 'aid', taxPct: rules.taxPct }, rules, world.now);
  assert(result.ok); assert.equal(result.soldQty, 0);
  current.inventory.delete('medkit');
  assert(core.debit(world, current, result.setupFee,
    { kind: 'transfer', id: 'native-clock-sell-order-fixture', from: 'auction' }).ok);
  return result;
}, { auction: true });
assert.equal(listed.order.qty, 2);
// Core has no autonomous buy-order policy yet. Use the real native operation
// inside its existing accepted auction/COW envelope; no fake escrow or cash.
const funded = operations.run(world, buyer, 'cash', () => {
  const result = auction.placeBuyOrder(world.auction, { ownerCharacterId: buyer.id,
    ownerName: buyer.id, itemId: 'ore', qty: 3, price: 2, durationMs: 24 * core.HOUR }, rules, world.now);
  assert(result.ok); assert.equal(result.boughtQty, 0);
  assert(core.debit(world, buyer, result.spent + result.escrow + result.setupFee,
    { kind: 'transfer', id: 'native-clock-buy-order-fixture', from: 'auction' }).ok);
  return result;
}, { auction: true });
assert.equal(funded.escrow, 6);
const expiresAt = funded.order.expiresAt;
assert.equal(expiresAt - world.now, 24 * core.HOUR);
assert.equal(Object.values(world.auction.orders).length, 2);
const offlineWallets = [seller.wallet, buyer.wallet];
core.conservation(world);
for (let hour = 0; hour < 23; hour++) core.step(world, { activeIds: [] });
core.step(world, { activeIds: [], maxEvents: 59 });
assert.equal(world.now, expiresAt - MINUTE);
assert.equal(world.clock.monetarySamples, 1439);
assert.equal(world.clock.auctionExpiredOrders, 0);
const checkpoint = wire(core, world), fault = core.restore(checkpoint);
const refs = { auction: fault.auction, book: fault.book, budget: fault.budget, clock: fault.clock };
const oldAudit = budget.audit;
let sawActualExpiryBeforeAudit = false;
budget.audit = current => {
  const result = oldAudit(current);
  sawActualExpiryBeforeAudit = Object.keys(current.auction.orders).length === 0
    && auction.shelfFor(current.auction, 'buyer').silver === funded.escrow
    && current.budget.ledger.lastAudit.gap === 0;
  throw new Error('injected-after-native-expiry-and-real-audit');
};
try { assert.throws(() => core.step(fault, { maxEvents: 1 }), /injected-after-native-expiry/); }
finally { budget.audit = oldAudit; }
assert(sawActualExpiryBeforeAudit);
for (const key of Object.keys(refs)) assert.equal(fault[key], refs[key], key + ' ref must roll back');
for (const key of ['auction', 'book', 'budget', 'clock'])
  assert.deepEqual(JSON.parse(JSON.stringify(fault[key])), checkpoint[key], key + ' accepted content must roll back');
assert.equal(fault.now, expiresAt);
assert.equal(fault.phaseState.queue.filter(job => job.economyClock && job.at === expiresAt).length, 1);
const queued = wire(core, fault), restartedFault = core.restore(queued);
assert.deepEqual(wire(core, restartedFault), queued);
core.step(fault); core.step(restartedFault); core.step(world);
assert.deepEqual(wire(core, fault), wire(core, world));
assert.deepEqual(wire(core, restartedFault), wire(core, world));
assert.equal(world.clock.auctionExpiredOrders, 2);
assert.equal(world.clock.auctionTicks, 1440);
assert.equal(world.budget.ledger.lastAudit.gap, 0);
assert.deepEqual(world.budget.ledger.sources['auction:world'].head, world.auction.metrics);
assert.equal(world.budget.ledger.lastAudit.actualTotal, core.conservation(world).cash.custody);
report.cases.push({ name: 'post-expiry-post-real-audit-rollback',
  allFourRefsRestored: true, queueRestartsExactly: true, expiredOrdersAfterRetry: 2, noDuplicateTransfer: true });

core.step(world, { activeIds: [] }); //25h offline
assert.equal(world.clock.auctionExpiredOrders, 2);
assert.equal(world.clock.auctionTicks, 1500);
assert.equal(Object.keys(world.auction.orders).length, 0);
assert.deepEqual([world.agents.get('seller').wallet, world.agents.get('buyer').wallet], offlineWallets);
assert.equal(auction.shelfFor(world.auction, 'buyer').silver, funded.escrow);
assert.equal(auction.shelfFor(world.auction, 'seller').items.reduce((n, row) => n + row.qty, 0), 2);
const beforeClaimIssued = world.budget.ledger.totals.issued;
assert(core.claim(world, 'seller').ok); assert(core.claim(world, 'buyer').ok);
assert.equal(world.agents.get('seller').inventory.get('medkit'), 2);
assert.equal(world.agents.get('buyer').wallet, offlineWallets[1] + funded.escrow);
assert.equal(world.budget.ledger.totals.issued, beforeClaimIssued);
assert.equal(auction.shelfFor(world.auction, 'buyer').silver, 0);
assert.equal(auction.shelfFor(world.auction, 'seller').items.length, 0);
assert.equal(world.clock.auctionExpiredOrders, 2);
const conserved = core.conservation(world);
assert.equal(conserved.cash.difference, 0); assert.equal(conserved.items.difference, 0);
// A claim is an accepted native custody transfer; the next planned sample,
// rather than the observation call itself, ingests that cumulative head.
core.step(world, { activeIds: [], maxEvents: 1 });
assert.equal(world.budget.ledger.lastAudit.gap, 0);
assert.deepEqual(world.budget.ledger.sources['auction:world'].head, world.auction.metrics);
assert.equal(world.coverage.economicClock.nativeAuctionTickMs, MINUTE);
report.cases.push({ name: 'actual-25h-offline-sell-and-funded-buy', expiredOrders: 2,
  escrowRefund: funded.escrow, stockReturned: 2, noAutomaticWalletClaim: true,
  actualClaimOnly: true, issuedDuringClaim: 0, cashGap: conserved.cash.difference, itemGap: conserved.items.difference });

console.log(JSON.stringify({ status: 'PASS', ...report }));
