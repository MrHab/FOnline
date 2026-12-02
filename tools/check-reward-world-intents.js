#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const path = require('node:path');
const intent = require('./reward-world-intents');
const reward = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const tiers = require('../src/server/kromka-tiers');
const { loadWorldEconomy } = require('../src/server/world-economy');
const ROOT = path.resolve(__dirname, '..'), NOW = 1780000000000, HOUR = 3600000;
const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const items = new Map(catalogs.itemCatalog.items.map(row => [row.id, row]));
const config = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json')).blackMarket;
const priceOf = id => items.get(id)?.basePrice || 0;
const access = { stationAllowed: true, professionAllowed: true };
const clone = value => structuredClone(value);
const snapshot = value => JSON.stringify(value);
const restart = state => intent.createState(state.ownerId, JSON.parse(JSON.stringify(state)));
function nativeBook(itemId, qty, options = {}) {
  const cfg = { ...config, ...options };
  const book = reward.attachCatalog(reward.normalizeState({}, cfg, NOW), catalogs.itemCatalog.items);
  reward.noteDemand(book, cfg, itemId, qty, NOW); reward.maintenanceProcurement(book, cfg, priceOf, NOW);
  return { cfg, book };
}
function procurement(book, cfg, itemId) {
  const row = reward.availableOrder(book, cfg, itemId, priceOf(itemId));
  return row.qty ? { kind: 'procurement', id: row.reservationId || `procurement:${itemId}`, itemId,
    coveredQty: row.qty, unitPrice: row.price, expiresAt: row.expiresAt || null } : null;
}
function buyBid(order) {
  return order ? { kind: 'auction-buy', id: order.id, itemId: order.itemId,
    coveredQty: Math.min(order.qty, Math.floor(order.escrow / order.price)), unitPrice: order.price, expiresAt: order.expiresAt } : null;
}
function selection(bid, overrides = {}) {
  return { id: 'production_owner_1', sequence: 1, itemId: bid.itemId, qty: Math.min(2, bid.coveredQty), backedBid: bid,
    ownWallet: 100, maxOwnCash: 30, now: NOW, deadline: NOW + HOUR, missingBidGraceMs: 10,
    access, ...overrides };
}
function observation(state, sequence, input) {
  return { id: `native_result_${sequence}`, sequence, intentId: state.active.id, applied: true, now: NOW + sequence, ...input };
}

// Caller-selected actual backed procurement is a persistent target, not a new
// warehouse reservation. Work progress/craft attempts cannot complete a sale.
{
  const { book, cfg } = nativeBook('pistol', 10), bid = procurement(book, cfg, 'pistol'); assert(bid && bid.coveredQty >= 2);
  const untouchedBook = snapshot(book), empty = intent.createState('owner'), emptyWire = snapshot(empty);
  const input = selection(bid), started = intent.begin(empty, input); assert(started.ok);
  let state = started.state;
  assert.equal(snapshot(empty), emptyWire); assert.equal(snapshot(book), untouchedBook);
  assert.equal(state.active.qty, 2); assert.equal(state.active.bid.unitPrice, bid.unitPrice);
  assert.equal(intent.begin(state, input).replay, true);
  assert.equal(intent.begin(state, { ...input, id: 'child_craft', sequence: 2 }).reason, 'active-intent');
  assert.equal(intent.observe(state, observation(state, 1, { kind: 'craft', qty: 2 })).reason, 'not-a-cost-or-delivery');
  assert.equal(state.metrics.completed, 0);
  state = restart(state); const stableQuote = snapshot(state.active.bid);
  for (let n = 1; n <= 2; n++) {
    const quote = reward.quoteSale(book, cfg, [{ id: 'pistol', qty: 1, condition: 100 }], priceOf, () => true, { now: NOW + n });
    assert(quote.ok); const paid = reward.applySale(book, cfg, quote, priceOf, NOW + n); assert(paid.ok);
    const event = observation(state, n, { kind: 'delivery', itemId: 'pistol', bidId: bid.id, qty: 1, proceeds: paid.paid });
    const before = snapshot(state), result = intent.observe(state, event); assert(result.ok);
    assert.equal(snapshot(state), before, 'Observing actual delivery mutated previous state');
    state = result.state;
    assert.equal(intent.observe(state, event).replay, true, 'Exact native result replay was counted twice');
    assert.equal(intent.observe(state, { ...event, proceeds: event.proceeds + 1 }).reason, 'observation-replay-conflict');
    if (n === 1) {
      assert(state.active); assert.equal(state.active.deliveredQty, 1); assert.equal(state.metrics.completed, 0);
      state = intent.reconcile(state, { now: NOW + 2, ownWallet: 100, backedBid: procurement(book, cfg, 'pistol'), access }).state;
      assert.equal(state.active.id, input.id); assert.equal(snapshot(state.active.bid), stableQuote);
      state = restart(state);
    }
  }
  assert.equal(state.active, null); assert.equal(state.lastClosed.status, 'completed');
  assert.equal(state.lastClosed.reason, 'actual-delivery'); assert.equal(state.metrics.completed, 1);
  assert.equal(state.metrics.deliveredQty, 2); assert.equal(state.metrics.proceeds, state.lastClosed.proceeds);
  assert.equal(reward.stockCount(book, 'pistol'), 2);
  assert.equal(intent.begin(restart(state), input).replay, true, 'Completed decision restarted a new production goal');
}

// The native auction buy order has actual escrow and net after-tax proceeds.
// The metadata helper neither creates the order nor treats unmet need as one.
{
  const market = auction.normalizeMarketStore(), rules = auction.normalizeMarketRules({ taxPct: .08 });
  const placed = auction.placeBuyOrder(market, { ownerCharacterId: 'buyer', itemId: 'wood', category: 'materials',
    qty: 3, price: 4, durationMs: rules.listingLifetimeMs }, rules, NOW);
  assert(placed.ok && placed.order); assert.equal(placed.escrow, 12);
  const bid = buyBid(placed.order), before = snapshot(market);
  let state = intent.begin(intent.createState('owner'), selection(bid, { qty: 3 })).state;
  assert.equal(snapshot(market), before);
  const self = auction.takeBuyOrder(market, placed.order.id, 'buyer', 1, [], rules, NOW + 1); assert.equal(self.ok, false);
  assert.equal(intent.observe(state, observation(state, 1, { kind: 'delivery', applied: self.ok,
    itemId: 'wood', bidId: bid.id, qty: 1, proceeds: 0 })).reason, 'native-operation-not-applied');
  assert.equal(state.metrics.deliveredQty, 0);
  const fill = auction.takeBuyOrder(market, placed.order.id, 'owner', 2, [], rules, NOW + 2); assert(fill.ok);
  assert.equal(fill.proceeds, fill.value - fill.tax);
  state = intent.observe(state, observation(state, 2, { kind: 'delivery', itemId: 'wood', bidId: bid.id,
    qty: fill.qty, proceeds: fill.proceeds })).state;
  assert.equal(state.active.deliveredQty, 2); assert.equal(state.active.proceeds, fill.proceeds);
  assert.equal(state.active.qty, 3); assert.equal(state.active.bid.coveredQty, 3, 'Original snapshot repriced/reduced itself');
  const removed = auction.cancelOrder(market, placed.order.id, 'buyer', NOW + 3); assert(removed.ok);
  const ownedInputs = { metalBar: 2, wood: 6, pistolRuntimeId: 'owned-exact-instance' }, retained = snapshot(ownedInputs);
  state = intent.reconcile(state, { now: NOW + 3, ownWallet: 90, backedBid: null, access }).state;
  assert.equal(state.active.status, 'blocked'); assert.equal(state.active.reason, 'bid-unavailable');
  state = intent.reconcile(restart(state), { now: NOW + 13, ownWallet: 90, backedBid: null, access }).state;
  assert.equal(state.lastClosed.status, 'cancelled'); assert.equal(state.metrics.completed, 0);
  assert.equal(state.lastClosed.deliveredQty, 2); assert.equal(snapshot(ownedInputs), retained);
  assert.equal(auction.shelfFor(market, 'buyer').items[0].qty, 2);
}

// Native reservation expiry does not silently renew this producer's promise.
// Current next reservation may have a different ID; the old target is cancelled.
{
  const { book, cfg } = nativeBook('pistolT5', 2, { startingTreasury: 100000 });
  const bid = procurement(book, cfg, 'pistolT5'); assert(bid && bid.expiresAt);
  let state = intent.begin(intent.createState('owner'), selection(bid,
    { deadline: bid.expiresAt + HOUR, missingBidGraceMs: 0 })).state;
  const treasury = book.treasury, issued = book.metrics.procurementIssued;
  reward.maintenanceProcurement(book, cfg, priceOf, bid.expiresAt + 1);
  state = intent.reconcile(state, { now: bid.expiresAt + 1, ownWallet: 100,
    backedBid: procurement(book, cfg, 'pistolT5'), access }).state;
  assert.equal(state.lastClosed.status, 'cancelled'); assert.equal(state.lastClosed.reason, 'deadline-or-bid-expired');
  assert.equal(book.treasury, treasury); assert.equal(book.metrics.procurementIssued, issued);
  assert.equal(reward.stockCount(book, 'pistolT5'), 0); assert.equal(state.metrics.deliveredQty, 0);
}

// Pending native work retains its parent; a missing bid cannot indefinitely
// extend a goal by replacing the pending child or its original finish time.
{
  const bid = { kind: 'auction-buy', id: 'bounded_bid', itemId: 'wood', coveredQty: 2, unitPrice: 2, expiresAt: NOW + HOUR };
  let state = intent.begin(intent.createState('owner'), selection(bid)).state;
  const child = { id: 'native_gather_1', finishAt: NOW + 50 };
  state = intent.reconcile(state, { now: NOW + 1, ownWallet: 20, backedBid: null, access, pending: child }).state;
  assert.equal(state.active.status, 'blocked'); assert.equal(state.active.id, 'production_owner_1');
  state = intent.reconcile(restart(state), { now: NOW + 11, ownWallet: 20, backedBid: null, access, pending: child }).state;
  assert.equal(state.active.status, 'cancelling'); assert.equal(state.active.pending.finishAt, NOW + 50);
  const before = snapshot(state);
  assert.equal(intent.reconcile(state, { now: NOW + 12, ownWallet: 20, backedBid: null, access,
    pending: { id: 'new_child', finishAt: NOW + 1000 } }).reason, 'pending-replacement-during-cancel');
  assert.equal(snapshot(state), before);
  assert.equal(intent.reconcile(state, { now: NOW + 12, ownWallet: 20, backedBid: null, access,
    pending: { id: child.id, finishAt: NOW + 1000 } }).reason, 'pending-clock-changed');
  assert.equal(snapshot(state), before);
  state = intent.reconcile(state, { now: NOW + 50, ownWallet: 20, backedBid: null, access,
    pending: child }).state;
  assert.equal(state.active, null); assert.equal(state.lastClosed.status, 'cancelled');
  assert.equal(state.metrics.deliveredQty, 0);
  assert.equal(intent.begin(state, selection(bid, { id: 'production_owner_2', sequence: 2, pending: child,
    now: NOW + 51 })).reason, 'pending-action-active');
  assert.throws(() => intent.reconcile(state, { now: NOW + 51, ownWallet: 20, backedBid: bid, access,
    pending: { id: 'never-ending', finishAt: NOW + 2 * HOUR } }), /finite hourly/);
}

// Skill/station locks and temporary personal liquidity are delays, not silent
// cancellations. Every final spending action still needs actual wallet AND
// remaining intent allowance; neither cash belongs to another rich owner.
{
  const bid = { kind: 'procurement', id: 'pistol-demand', itemId: 'pistol', coveredQty: 2, unitPrice: 30, expiresAt: null };
  assert.equal(intent.begin(intent.createState('poor'), selection(bid, { ownWallet: 2, maxOwnCash: 100 })).reason, 'own-cash-cap-unfunded');
  assert.equal(intent.begin(intent.createState('owner'), selection(bid, { access: { ...access, stationAllowed: false } })).reason, 'station-tier-locked');
  let state = intent.begin(intent.createState('owner'), selection(bid, { maxOwnCash: 7, ownWallet: 9 })).state;
  for (const [key, reason] of [['stationAllowed', 'station-tier-locked'], ['professionAllowed', 'profession-tier-locked']]) {
    state = intent.reconcile(state, { now: NOW + 1, ownWallet: 9, backedBid: bid, access: { ...access, [key]: false } }).state;
    assert.equal(state.active.status, 'blocked'); assert.equal(state.active.reason, reason);
    assert.equal(state.metrics.cancelled, 0); assert.equal(state.active.maxOwnCash, 7);
  }
  state = intent.reconcile(state, { now: NOW + 2, ownWallet: 9, backedBid: bid, access }).state;
  assert.equal(state.active.status, 'working');
  const market = auction.normalizeMarketStore(), rules = auction.normalizeMarketRules();
  const placed = auction.placeSellOrder(market, { ownerCharacterId: 'owner', itemId: 'wood', category: 'materials',
    qty: 1, price: 100, durationMs: rules.listingLifetimeMs }, rules, NOW + 3); assert(placed.ok);
  const costEvent = observation(state, 1, { kind: 'cost', marks: placed.setupFee });
  state = intent.observe(state, costEvent).state;
  assert.equal(intent.observe(restart(state), costEvent).replay, true);
  assert.equal(state.active.spent, placed.setupFee);
  const allowance = Math.max(0, 7 - placed.setupFee);
  assert.equal(intent.preview(state, 1000000).spendAllowance, allowance, 'Rich wallet expanded fixed owned cap');
  assert.equal(intent.preview(state, 1).spendAllowance, Math.min(1, allowance));
  state = intent.reconcile(state, { now: NOW + 4, ownWallet: 100, backedBid: bid, access, requiredSpend: allowance + 1 }).state;
  assert.equal(state.active.reason, 'own-budget-exhausted');
  state = intent.reconcile(state, { now: NOW + 5, ownWallet: 0, backedBid: bid, access, requiredSpend: 1 }).state;
  assert.equal(state.active.reason, 'own-cash-unavailable');
  const event = observation(state, 2, { kind: 'cost', marks: 10 });
  state = intent.observe(state, event).state;
  assert.equal(intent.preview(state, 100).budgetExceeded, true, 'Actual caller overspend must remain visible, not erased');
  assert.equal(intent.preview(state, 100).spendAllowance, 0); assert.equal(state.active.maxOwnCash, 7);
  const badTime = intent.reconcile(state, { now: NOW, ownWallet: 10, backedBid: bid, access }); assert.equal(badTime.reason, 'clock-rewind');
}

// Snapshot price never becomes a hidden reservation or catalogue-profit rule.
// Demand-only and unknown/unsafe values are refused without changing the owner.
{
  const bid = { kind: 'procurement', id: 'pistol-demand', itemId: 'pistol', coveredQty: 2, unitPrice: 30, expiresAt: null };
  let state = intent.begin(intent.createState('owner'), selection(bid)).state;
  const quoted = snapshot(state.active.bid);
  state = intent.reconcile(state, { now: NOW + 1, ownWallet: 100,
    backedBid: { ...bid, unitPrice: 31 }, access }).state;
  assert.equal(state.active.status, 'blocked'); assert.equal(state.active.reason, 'bid-price-changed');
  assert.equal(snapshot(state.active.bid), quoted); assert.equal(state.active.maxOwnCash, 30);
  const before = snapshot(state);
  assert.throws(() => intent.begin(state, selection({ itemId: 'pistol', requested: 900 })), /bid/);
  assert.throws(() => intent.begin(state, selection({ ...bid, unitPrice: Number.MAX_SAFE_INTEGER })), /Unsafe/);
  assert.equal(snapshot(state), before);
  assert.equal(intent.observe(state, observation(state, 1, { kind: 'delivery', itemId: 'wood', bidId: bid.id,
    qty: 1, proceeds: 30 })).reason, 'delivery-target-mismatch');
  const corrupt = clone(state); corrupt.active.spent = -1;
  assert.throws(() => restart(corrupt), /saved actual spent/);
}

// Synthetic metadata transitions exercise bounded persistence, not market
// volume. There is no append-only inventory, event or receipt copy in this state.
{
  let state = intent.createState('owner');
  const bid = { kind: 'procurement', id: 'metadata_fixture_bid', itemId: 'wood', coveredQty: 1, unitPrice: 2, expiresAt: null };
  for (let i = 1; i <= 200; i++) {
    state = intent.begin(state, selection(bid, { id: `metadata_goal_${i}`, sequence: i, qty: 1 })).state;
    state = intent.observe(state, observation(state, i, { id: `metadata_fill_${i}`, kind: 'delivery', itemId: 'wood',
      bidId: bid.id, qty: 1, proceeds: 2 })).state;
  }
  const bytes = Buffer.byteLength(JSON.stringify(state)); assert(bytes < 3000, 'Intent snapshot grew with historical goals');
  assert.equal(state.metrics.completed, 200); assert.equal(state.sequence, 200); assert.equal(state.active, null);
  assert.equal(state.lastClosed.id, 'metadata_goal_200'); assert.deepEqual(restart(state), state);
  console.log(JSON.stringify({ boundedMetadataGoals: 200, serializedBytes: bytes }));
}
console.log(JSON.stringify({ ok: true, check: 'reward-world-intents', importedByWorldModel: false,
  scope: ['native procurement deliveries', 'native auction-buy escrow/net proceeds/cancel', 'native T5 expiry',
    'parent survives child/pending/restart', 'finite cancellation', 'separate skill/station/cash delays',
    'actual spend observation only', 'fixed snapshot and personal cap', 'replay heads and bounded metadata'],
  limits: ['Native quote validity/final debit/stock/identity remain caller responsibilities',
    'No hidden reservation or catalog profitability policy', 'Not integrated into B or shared model fixture'] }));
