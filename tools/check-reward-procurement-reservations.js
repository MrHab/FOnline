'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const market = require('../src/server/reward-market');
const reservations = require('../src/server/procurement-reservations');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const catalogs = require('../src/server/kromka-tiers').readTieredCatalogs('data');
const NOW = 1000000;
const config = market.normalizeConfig({ startingTreasury: 0, priceShare: 1, minBuyPrice: 2,
  rareReserve: 0, treasuryShareByTier: [.2, .2, .2, .3, .4],
  procurementShares: { supply: .5, common: .35, rare: .05, t5: .1 },
  procurementReservations: { enabled: true, ttlMinutes: 120, maxUnitsPerSku: 2 } });
const items = [
  { id: 'supply', category: 'ammo', tier: 1, basePrice: 2, conditionMode: 'none' },
  { id: 'common', category: 'weapons', tier: 1, basePrice: 10 },
  { id: 'rare', category: 'armor', tier: 4, basePrice: 50 },
  { id: 't5gun', category: 'weapons', tier: 5, basePrice: 1000 },
  { id: 't5armor', category: 'armor', tier: 5, basePrice: 1100 },
  { id: 't5tool', category: 'tools', tier: 5, basePrice: 13 }
];
const prices = new Map(items.map(row => [row.id, row.basePrice]));
const priceOf = id => prices.get(id) || 0;
const create = (raw = {}, rows = items, cfg = config) =>
  market.attachCatalog(market.normalizeState(raw, cfg, NOW), rows);
const snapshot = state => JSON.stringify(state);
const demand = (state, ids = items.map(row => row.id), qty = 10000, cfg = config) => {
  for (const id of ids) market.noteDemand(state, cfg, id, qty, NOW);
};

// The default splitter stays identical, including saved fractional carry and
// callers that intentionally omit the new optional tier argument.
const legacy = market.normalizeConfig({ treasuryShare: .2 });
assert.deepEqual(legacy.treasuryShareByTier, [.2, .2, .2, .2, .2]);
const old = create({}, items, legacy), compatible = create({}, items, legacy);
for (let i = 0; i < 100; i++) {
  assert.equal(market.fund(old, legacy, i % 13), market.fund(compatible, legacy, i % 13, i % 5 + 1));
}
assert.equal(old.treasury, compatible.treasury);
assert.equal(old.fundingRemainder, compatible.fundingRemainder);
assert.equal(market.treasuryShareForTier(config), .2);
assert.deepEqual([1, 2, 3, 4, 5].map(tier => market.treasuryShareForTier(config, tier)), [.2, .2, .2, .3, .4]);
const funded = create();
for (let i = 0; i < 50; i++) {
  const input = { eventId: `fund_${i}`, tier: i % 5 + 1, baseMarks: i % 11 + 1, baseXp: 1,
    participants: [{ id: 'normal', contribution: 1 },
      { id: 'premium', contribution: 1, marksMultiplier: 1.5 }], allowGear: false, now: NOW };
  const before = snapshot(funded), preview = market.previewActivityMoney(funded, config, input);
  assert.equal(snapshot(funded), before);
  const result = market.awardActivity(funded, config, input);
  assert.equal(result.funding, preview.funding);
  assert.equal(funded.fundingRemainder, preview.nextFundingRemainder);
  assert.deepEqual(result.awards.map(({ id, baseMarks, marks }) => ({ id, baseMarks, marks })), preview.awards);
  assert.equal(result.budget, result.funding + result.awards.reduce((sum, row) => sum + row.baseMarks, 0));
  assert.equal(result.awards.find(row => row.id === 'premium').marks,
    Math.floor(result.awards.find(row => row.id === 'premium').baseMarks * 1.5));
  assert.ok(market.awardActivity(funded, legacy, { ...input, baseMarks: 99999 }).replay);
}

const state = create({ treasury: 10000 });
demand(state, ['supply', 'common', 'rare', 't5gun', 't5armor']);
assert.equal(market.availableOrder(state, config, 't5gun').qty, 0);
assert.equal(market.procurementDiagnostics(state, config).byItem.t5gun.reason, 'awaiting-maintenance');
const untouched = snapshot(state);
market.backedOrders(state, config, priceOf);
market.quoteSale(state, config, [{ id: 't5gun', qty: 1, condition: 100 }], priceOf);
market.publicState(state, config, priceOf);
assert.equal(snapshot(state), untouched, 'read-only offers created holds or changed demand');
const moneyBefore = { treasury: state.treasury, metrics: snapshot(state.metrics), stock: snapshot(state.stock) };
market.maintenanceProcurement(state, config, priceOf, NOW);
assert.equal(state.treasury, moneyBefore.treasury);
assert.equal(snapshot(state.metrics), moneyBefore.metrics);
assert.equal(snapshot(state.stock), moneyBefore.stock, 'reservation manufactured warehouse goods');
assert.equal(reservations.total(state.procurementReservations), 1000);
assert.equal(state.procurementReservations.byItem.t5gun.remaining, 1);
assert.equal(state.procurementReservations.byItem.t5gun.expiresAt, NOW + 120 * 60000);
assert.equal(market.availableOrder(state, config, 'supply').qty * 2, 5000);
assert.equal(market.availableOrder(state, config, 'common').qty * 10, 3500);
assert.equal(market.availableOrder(state, config, 'rare').qty * 50, 500);
const firstTerms = snapshot(state.procurementReservations.byItem.t5gun);
for (let i = 1; i < 20; i++) market.maintenanceProcurement(state, config, priceOf, NOW + i);
assert.equal(reservations.total(state.procurementReservations), 1000, 'repeated maintenance drained T1 pools');
assert.equal(snapshot(state.procurementReservations.byItem.t5gun), firstTerms);
state.reference.t5gun = { value: 8000, at: NOW + 20 };
state.orders.t5gun.multiplier = 2;
market.maintenanceProcurement(state, config, () => 999999, NOW + 20);
assert.equal(snapshot(state.procurementReservations.byItem.t5gun), firstTerms, 'live prices rewrote reserved terms');
const hub = market.availableOrder(state, config, 't5gun', 0, 1);
for (const coefficient of Object.values(config.caravanBuy)) {
  const remote = market.availableOrder(state, config, 't5gun', 0, coefficient);
  assert.equal(remote.qty, hub.qty);
  assert.equal(remote.fullPrice, hub.fullPrice);
  assert.equal(remote.price, Math.floor(1000 * coefficient));
}
const restored = create(JSON.parse(snapshot(state)));
assert.equal(snapshot(restored.procurementReservations), snapshot(state.procurementReservations));
assert.equal(market.availableOrder(restored, config, 't5gun').price, 1000);
assert.throws(() => create({ ...JSON.parse(snapshot(state)), treasury: 999 }), /exceed/);
assert.equal(market.backedOrders(restored, config, id => {
  if (id === 't5gun') throw new Error('locked SKU must not request a new price');
  return priceOf(id);
}).get('t5gun').fullPrice, 1000);

// Rollback, fill, replay and restart preserve ownership and existing receipts.
const quote = market.quoteSale(state, config, [{ id: 't5gun', qty: 1, condition: 100,
  records: [{ id: 'gun_instance', baseId: 't5gun', condition: 100, loaded: 3 }] }], priceOf);
assert.ok(quote.ok);
const origin = snapshot(state), staged = market.stageTransaction(state, ['t5gun'], { deferReceipts: true });
assert.ok(market.applySale(staged, config, quote, priceOf, NOW + 21).ok);
assert.equal(snapshot(state), origin, 'abandoned sale changed origin backing, stock or orders');
assert.equal(reservations.total(staged.procurementReservations), 0);
assert.equal(market.stockCount(staged, 't5gun'), 1);
assert.equal(staged.stock.t5gun[0].record.loaded, 3);
assert.equal(staged.treasury, 9000);
assert.equal(staged.metrics.procurementIssued, 1000);
assert.equal(staged.orders.t5gun.sold, 1);
assert.equal(market.applySale(staged, config, quote, priceOf, NOW + 21).reason, 'stale-quote');
const committed = market.commitTransaction(staged, state);
const restart = create(JSON.parse(snapshot(committed)));
assert.equal(reservations.total(restart.procurementReservations), 0);
assert.equal(restart.treasury, 9000);
assert.equal(restart.orders.t5gun.sold, 1);
market.recordItemFlow(restart, config, { crafted: [{ id: 't5gun', qty: 3 }],
  consumed: [{ id: 't5gun', qty: 1 }] }, NOW + 22);
const diagnostics = market.procurementDiagnostics(restart, config, priceOf);
assert.equal(diagnostics.byItem.t5gun.accepted, 1);
assert.equal(diagnostics.byItem.t5gun.crafted, 3);
assert.equal(diagnostics.byItem.t5gun.consumed, 1);
assert.equal(diagnostics.byItem.t5gun.warehouse, 1);
const refusalStage = market.stageTransaction(restart, ['t5gun']);
assert.ok(market.recordProcurementRefusal(refusalStage, config,
  { itemId: 't5gun', reason: 'condition-required', qty: 2 }, NOW + 22));
assert.equal(restart.procurementRefusals, undefined);
const refusalRestart = create(JSON.parse(snapshot(refusalStage)));
assert.equal(market.procurementDiagnostics(refusalRestart, config).byItem.t5gun.refusals.counts['condition-required'], 2);
assert.equal(market.procurementDiagnostics(refusalRestart, config).byTier[5].refusalReasons['condition-required'], 2);
assert.equal(market.recordProcurementRefusal(refusalRestart, config, { itemId: 'unknown', reason: 'no-treasury' }), false);

// Expiry does not issue or retire money. Even an unmaintained old quote cannot
// spend its expired permission; refreshed terms invalidate its identity.
const expiring = create({ treasury: 2000 });
demand(expiring, ['t5gun'], 2);
market.maintenanceProcurement(expiring, config, priceOf, NOW);
const expiredQuote = market.quoteSale(expiring, config, [{ id: 't5gun', qty: 1 }], priceOf);
const expiry = expiring.procurementReservations.byItem.t5gun.expiresAt;
const expiringBefore = snapshot(expiring);
assert.equal(market.applySale(expiring, config, expiredQuote, priceOf, expiry).reason, 'reservation-expired');
assert.equal(snapshot(expiring), expiringBefore);
assert.equal(market.quoteSale(expiring, config, [{ id: 't5gun', qty: 1 }], priceOf, () => true,
  { now: expiry }).reason, 'reservation-expired');
const frozenConfig = market.normalizeConfig({ ...config, procurementReservations: null });
const expiryStage = market.stageTransaction(expiring, []);
market.maintenanceProcurement(expiryStage, frozenConfig, priceOf, expiry);
assert.equal(reservations.total(expiryStage.procurementReservations), 0);
assert.equal(snapshot(expiring), expiringBefore);
assert.equal(expiryStage.treasury, expiring.treasury);
market.maintenanceProcurement(expiring, config, priceOf, expiry);
assert.notEqual(expiring.procurementReservations.byItem.t5gun.id, expiredQuote.lines[0].reservationId);
assert.equal(market.applySale(expiring, config, expiredQuote, priceOf, expiry).reason, 'stale-quote');
assert.throws(() => market.maintenanceProcurement(expiring, config, priceOf, NOW), /backwards/);

// Whole-unit and unused-pool fallbacks: inactive/saturated groups release their
// shares, whereas a T5 offer too large for its share leaves T1 spending free.
const solo = create({ treasury: 2000 });
demand(solo, ['t5gun'], 10);
market.maintenanceProcurement(solo, config, priceOf, NOW);
assert.equal(solo.procurementReservations.byItem.t5gun.remaining, 2);
const remoteQuote = market.quoteSale(solo, config, [{ id: 't5gun', qty: 1 }], priceOf,
  () => true, { coefficient: .55 });
const twoUnitTerms = { ...solo.procurementReservations.byItem.t5gun };
assert.ok(market.applySale(solo, config, remoteQuote, priceOf, NOW + 1).ok);
assert.equal(solo.treasury, 1450);
assert.equal(reservations.total(solo.procurementReservations), 1000);
assert.deepEqual(solo.procurementReservations.byItem.t5gun, { ...twoUnitTerms, remaining: 1 });
assert.equal(solo.metrics.procurementIssued, 550);
const legacyCustody = create({ treasury: 2000, supplyReserve: { supply: 777 },
  stock: { common: [{ c: 82, qty: 3, t: NOW, source: 'player' }] },
  receipts: { old: { awards: [{ id: 'old', marks: 12 }], funding: 3 } }, receiptOrder: ['old'] });
demand(legacyCustody, ['t5gun'], 2);
const custodyBefore = { stock: snapshot(legacyCustody.stock), receipts: snapshot(legacyCustody.receipts),
  supplyReserve: snapshot(legacyCustody.supplyReserve), metrics: snapshot(legacyCustody.metrics) };
const createStage = market.stageTransaction(legacyCustody, []);
market.maintenanceProcurement(createStage, config, priceOf, NOW);
assert.equal(legacyCustody.procurementReservations, undefined, 'abandoned maintenance mutated origin');
assert.ok(createStage.procurementReservations.byItem.t5gun);
for (const [field, before] of Object.entries(custodyBefore)) assert.equal(snapshot(createStage[field]), before);
const small = create({ treasury: 999 });
demand(small, ['supply', 'common', 'rare', 't5gun']);
market.maintenanceProcurement(small, config, priceOf, NOW);
assert.equal(reservations.total(small.procurementReservations), 0);
assert.equal(market.procurementDiagnostics(small, config).byItem.t5gun.reason, 'order-unfunded');
assert.equal(market.availableOrder(small, config, 'supply').qty, 277);
const t5tool = create({ treasury: 2000 });
demand(t5tool, ['t5tool'], 10);
market.maintenanceProcurement(t5tool, config, priceOf, NOW);
assert.equal(reservations.total(t5tool.procurementReservations), 0, 'non-gear T5 entered equipment pool');
assert.equal(market.availableOrder(t5tool, config, 't5tool').qty, 10);
const retired = create({ treasury: 2000 });
demand(retired, ['t5gun'], 2);
market.maintenanceProcurement(retired, config, priceOf, NOW);
retired.orders.t5gun.requested = 0;
market.tick(retired, config, priceOf, NOW + 60000);
assert.equal(retired.treasury, 2000, 'idle retirement confiscated live reserved backing');

// Actual catalog: every published group can be filled together. Neither
// common market nor caravan can promise treasury backing twice.
const actualItems = catalogs.itemCatalog.items;
const actualPrices = new Map(actualItems.map(row => [row.id, row.basePrice]));
const actualPriceOf = id => actualPrices.get(id) || 0;
const actual = create({ treasury: 1000000 }, actualItems);
for (const row of actualItems.filter(row => row.basePrice && row.id !== 'fists' && row.category !== 'currency'))
  market.noteDemand(actual, config, row.id, 2, NOW);
market.maintenanceProcurement(actual, config, actualPriceOf, NOW);
assert.ok(Object.keys(actual.procurementReservations.byItem).length > 0);
for (const id of Object.keys(actual.procurementReservations.byItem)) {
  const item = actualItems.find(row => row.id === id);
  assert.ok(item.tier === 5 && ['weapons', 'armor'].includes(item.category));
  assert.ok(actual.procurementReservations.byItem[id].remaining <= 2);
}
const allOffers = market.publicState(actual, config, actualPriceOf).orders;
const promised = allOffers.reduce((sum, row) => sum + reservations.cost(row.qty, row.fullPrice), 0);
assert.ok(Number.isSafeInteger(promised) && promised <= actual.treasury);
for (const coefficient of Object.values(config.caravanBuy)) {
  const common = market.backedOrders(actual, config, actualPriceOf);
  for (const offer of allOffers) {
    const remote = market.availableOrder(actual, config, offer.itemId, actualPriceOf(offer.itemId), coefficient, common);
    assert.ok(remote.qty <= offer.qty);
    if (offer.reservationId) assert.equal(remote.qty, offer.qty);
  }
}
const allQuote = market.quoteSale(actual, config, allOffers.filter(row => row.qty)
  .map(row => ({ id: row.itemId, qty: row.qty, condition: 100 })), actualPriceOf);
assert.ok(allQuote.ok, allQuote.error);
assert.ok(market.applySale(actual, config, allQuote, actualPriceOf, NOW).ok);
assert.equal(reservations.total(actual.procurementReservations), 0);
assert.ok(actual.treasury >= 0);
const unsafe = create({ treasury: Number.MAX_SAFE_INTEGER },
  [{ id: 'unsafe', category: 'weapons', tier: 5, basePrice: Number.MAX_SAFE_INTEGER }]);
market.noteDemand(unsafe, config, 'unsafe', 10000, NOW);
assert.throws(() => market.maintenanceProcurement(unsafe, config, () => Number.MAX_SAFE_INTEGER, NOW), /safe integer/);

// Actual joint-journal files: a rejected write keeps the origin, while durable
// accepted intent recovers the same hold consumption and paired player gain.
for (const fault of ['before-journal', 'after-journal', 'before-saves']) {
  const parent = fs.realpathSync(os.tmpdir()), directory = fs.mkdtempSync(path.join(parent, 'roa-procurement-'));
  const files = Object.fromEntries(['journal', 'users', 'saves', 'world'].map(id => [id, path.join(directory, `${id}.json`)]));
  let activeFault = '';
  const writeJsonAtomic = (file, value) => {
    const component = Object.keys(files).find(id => files[id] === file);
    if (activeFault === `before-${component}`) throw new Error(activeFault);
    fs.writeFileSync(`${file}.tmp`, JSON.stringify(value)); fs.renameSync(`${file}.tmp`, file);
    if (activeFault === `after-${component}`) throw new Error(activeFault);
  };
  const storeOptions = { fs, writeJsonAtomic, journalFile: files.journal, usersFile: files.users,
    savesFile: files.saves, worldFile: files.world, durableIntent: true };
  try {
    const book = create({ treasury: 2000 }); demand(book, ['t5gun'], 2);
    market.maintenanceProcurement(book, config, priceOf, NOW);
    const store = createKromkaStateStore(storeOptions);
    store.commit({ world: { marker: 0 }, saves: { blackMarket: book, player: { marks: 0, t5gun: 1 } } });
    const before = snapshot(book), stage = market.stageTransaction(book, ['t5gun']);
    const sale = market.quoteSale(stage, config, [{ id: 't5gun', qty: 1 }], priceOf);
    assert.ok(market.applySale(stage, config, sale, priceOf, NOW + 1).ok);
    const payload = { world: { marker: 1 }, saves: { blackMarket: stage, player: { marks: 1000, t5gun: 0 } } };
    activeFault = fault;
    if (fault === 'before-journal') assert.throws(() => store.commit(payload), /before-journal/);
    else assert.equal(store.commit(payload), true);
    assert.equal(snapshot(book), before);
    activeFault = '';
    const restartedStore = createKromkaStateStore(storeOptions);
    restartedStore.recover();
    const saved = JSON.parse(fs.readFileSync(files.saves, 'utf8'));
    const restored = create(saved.blackMarket);
    const accepted = fault !== 'before-journal';
    assert.equal(restored.treasury, accepted ? 1000 : 2000);
    assert.equal(reservations.total(restored.procurementReservations), accepted ? 1000 : 2000);
    assert.equal(saved.player.marks, accepted ? 1000 : 0);
    assert.equal(saved.player.t5gun, accepted ? 0 : 1);
    assert.equal(JSON.parse(fs.readFileSync(files.world, 'utf8')).marker, accepted ? 1 : 0);
    assert.equal(market.stockCount(restored, 't5gun'), accepted ? 1 : 0);
    if (accepted) assert.equal(market.applySale(restored, config, sale, priceOf, NOW + 1).reason, 'stale-quote');
  } finally {
    const resolved = fs.realpathSync(directory);
    assert.equal(path.dirname(resolved), parent); assert.ok(path.basename(resolved).startsWith('roa-procurement-'));
    fs.rmSync(resolved, { recursive: true, force: true });
  }
}
console.log(JSON.stringify({ ok: true, catalogItems: actualItems.length, publishedBacking: promised,
  actualAccepted: allQuote.lines.reduce((sum, row) => sum + row.qty, 0), treasuryAfter: actual.treasury,
  funding: 'tier split, mixed carry, preview and premium conserved',
  reservations: 'pure reads, stable terms, rollback, expiry, restart, repeat and all groups covered' }, null, 2));
