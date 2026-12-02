#!/usr/bin/env node
'use strict';

// This file is intentionally absent from the scenario runner's require graph.
// Native core mutations are fixtures; only the two new adapter files are edited.
const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const adapter = require('./reward-world-budget');
const reward = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const cityAuctions = require('../src/server/city-auctions');
const control = require('../src/server/reward-budget-control');
const telemetry = require('../src/server/reward-budget-telemetry');
const income = require('../src/server/reward-income-attribution');
const groups = require('../src/server/activity-reward-groups');
const production = require('../src/server/reward-budget-production');
const serverView = require('../src/server/reward-budget-server-view');
const clone = value => structuredClone(value), MICRO = 1000000, MINUTE = 60000;
const actor = world => world.agents.get('hunter');
let sequence = 0, assertions = 0;
const count = () => { assertions++; };
// Canonical model owner IDs are strings; dictionary-like names must still
// own their wallet/head rather than borrowing an Object prototype member.
for (const id of ['__proto__', 'constructor', 'toString']) {
  const world = core.createWorld({ sourceMode: 'legacy-v3', seedProfile: 'none', agents: [
    { id, tier: 1, role: 'hunter', wallet: 100, inventory: [] }] });
  adapter.initialize(world, { scopeManifest: { operations: adapter.REQUIRED_OPERATIONS } });
  assert.equal(Object.hasOwn(world.budget.cashHeads, id), true);
  assert.equal(world.budget.cashHeads[id], 0);
  assert.equal(adapter.audit(world).audit.actualTotal, 100);
  const operation = adapter.beginOperation(world, id, { operationId: `owner-cash:${id}` });
  const paid = core.burn(world, id, 1, 'owner-name-service-fixture');
  adapter.commitOperation(world, operation, paid, { cashPurpose: 'other' });
  assert.equal(world.budget.cashHeads[id], 1);
  assert.equal(adapter.audit(world).audit.gap, 0);
  const restored = core.restore(JSON.parse(JSON.stringify(core.snapshot(world))));
  adapter.restore(restored, JSON.parse(JSON.stringify(adapter.snapshot(world))));
  assert.equal(restored.budget.cashHeads[id], 1);
  assert.equal(adapter.audit(restored).audit.actualTotal, 99); count();
}
function fixture({ premium = false, operations = adapter.REQUIRED_OPERATIONS, prepare } = {}) {
  const world = core.createWorld({ population: 1, seedProfile: 'none', profile: 'established',
    sourceMode: 'legacy-v3', strategyMode: 'baseline', producerShare: 0, premiumShare: premium ? 1 : 0,
    agents: [{ id: 'hunter', role: 'hunter', tier: 1, wallet: 10000, premium, inventory: [{ id: 'pistol', qty: 1 }] }] });
  reward.bootstrap(world.book, world.config, [{ id: 'ammo9', qty: 250 }, { id: 'medkit', qty: 30 }], 'supply', world.now);
  if (prepare) prepare(world);
  adapter.initialize(world, { scopeManifest: { operations, assumptions: ['Test actions are explicitly accepted native mutations; no combat frequency is inferred.'] } });
  return world;
}

// Scoped native custody includes real escrow/reserved money, and treats an
// unpaid completion award and treasury funding strictly as future liabilities.
{
  const world = fixture({ prepare(world) {
    const rules = cityAuctions.rulesForSeller(world.economy.auctions);
    const placed = auction.placeBuyOrder(world.auction, { ownerCharacterId: 'hunter', ownerName: 'hunter',
      itemId: 'ore', qty: 3, price: 10, category: 'materials' }, rules, world.now);
    assert(placed.ok);
    const escrow = Object.values(world.auction.orders).find(row => row.side === 'buy').escrow;
    core.debit(world, actor(world), escrow + auction.setupFeeFor(3, 10, rules), { kind: 'transfer', id: 'buy-escrow', from: 'auction' });
    assert(core.buySupply(world, actor(world), 'ammo9', 3).ok);
    world.activities = { groups: {}, monetary: { issued: 0, burned: 0, transferred: 0, custody: 0 } };
    groups.stageGroup(world.activities.groups, world.book, world.config, { eventId: 'unpaid-native-group', now: world.now,
      kind: 'pveContainer', tier: 1, mode: 'peaceful', baseMarks: 100, baseXp: 0,
      participants: [{ id: 'hunter', contribution: 1 }] });
    core.conservation(world);
  } });
  const result = adapter.audit(world), audit = result.audit;
  assert.equal(audit.gap, 0); assert.equal(audit.pending, world.book.metrics.pendingIssued);
  assert(audit.pending > 0 && world.book.treasury > 0);
  assert.equal(audit.byCustody.marketEscrow.total, 30);
  assert.equal(audit.byCustody.supplyReserve.total, Object.values(world.book.supplyReserve).reduce((n, x) => n + x, 0));
  assert.equal(audit.actualTotal, core.conservation(world).cash.custody);
  assert.equal(control.humanCustody({ byCustody: audit.byCustody }).owned,
    actor(world).wallet + audit.byCustody.marketEscrow.total);
  const pending = world.activities.groups['unpaid-native-group'], cash = token(world, 'claim-group');
  const marks = pending.awards.hunter.marks;
  assert(groups.commitAward(pending, world.book, 'hunter', world.now));
  core.credit(world, actor(world), marks, { kind: 'issue', id: 'group', from: 'reward-market' });
  adapter.commitOperation(world, cash, { ok: true });
  assert.equal(groups.commitAward(pending, world.book, 'hunter', world.now), false);
  const after = adapter.audit(world).audit;
  assert.equal(after.pending, 0); assert.equal(after.gap, 0);
  assert.equal(world.budget.ledger.totals.issued, marks);
  assert.equal(after.actualTotal - audit.actualTotal, marks);
  core.conservation(world); count();
}
function token(world, key) { return adapter.beginOperation(world, actor(world), { operationId: `${key}:${++sequence}` }); }
function buy(world, id = 'ammo9', n = 100) {
  const before = actor(world).inventory.get(id) || 0, marks = actor(world).wallet, started = token(world, 'purchase');
  const result = core.buySupply(world, actor(world), id, n), qty = (actor(world).inventory.get(id) || 0) - before;
  assert(result.ok && qty > 0, result.reason);
  const debit = marks - actor(world).wallet;
  const accepted = adapter.commitOperation(world, started, result, { cashPurpose: 'supplyPurchase',
    basisAction: { kind: 'purchase', cashCostMicros: debit * MICRO,
      outputs: [{ id, qty, slot: 'bag', totalCostMicros: debit * MICRO }] } });
  assert(accepted.trusted); core.conservation(world); return { debit, qty };
}
function use(world, n = 1, options = {}) {
  const started = token(world, 'use');
  const result = core.consumeItems(world, actor(world), [{ id: 'ammo9', qty: n }]); assert(result.ok);
  const evidence = { basisAction: { kind: 'use', items: [{ id: 'ammo9', qty: n, slot: 'bag' }] },
    uses: { items: [{ id: 'ammo9', qty: n, slot: 'bag' }] } };
  if (options.unknown) evidence.basisAction = { kind: 'unknown' };
  const accepted = adapter.commitOperation(world, started, result, evidence);
  return { accepted, started };
}
function award(world, eventId = `award:${++sequence}`, overrides = {}) {
  const input = { eventId, now: world.now, kind: 'enemy', creatureTypeId: 'dustling', tier: 1, mode: 'peaceful',
    baseMarks: 100, baseXp: 37, allowGear: false,
    participants: [{ id: 'hunter', contribution: 1, marksMultiplier: actor(world).premium ? 1.5 : 1 }], ...overrides };
  const staged = reward.stageTransaction(world.book, [], { deferReceipts: true });
  const result = reward.awardActivity(staged, world.config, input);
  world.book = reward.commitTransaction(staged, world.book);
  if (!result.replay) {
    const started = token(world, 'reward-credit');
    const paid = core.credit(world, actor(world), result.awards[0].marks, { kind: 'issue', id: 'pve-personal', from: 'reward-market' });
    adapter.commitOperation(world, started, paid);
  }
  core.conservation(world); return result;
}
function warmed(world) {
  buy(world); const results = [];
  for (let index = 0; index <= 10; index++) {
    world.now = core.START + index * 6 * MINUTE;
    use(world); results.push(award(world));
  }
  return results;
}
function wire(world) { return clone({ world: core.snapshot(world), budget: adapter.snapshot(world) }); }
function restart(saved) {
  const world = core.restore(JSON.parse(JSON.stringify(saved.world)));
  adapter.restore(world, JSON.parse(JSON.stringify(saved.budget))); core.conservation(world); return world;
}
function nativeSale(world, id, n) {
  reward.noteDemand(world.book, world.config, id, n, world.now);
  reward.maintenanceProcurement(world.book, world.config, sku => core.items.get(sku).basePrice, world.now);
  const quote = reward.quoteSale(world.book, world.config, [{ id, qty: n, condition: 100 }],
    sku => core.items.get(sku).basePrice, () => true, { now: world.now });
  assert(quote.ok, quote.reason || quote.error);
  const reserve = world.book.supplyReserve[id] || 0, marks = actor(world).wallet, before = actor(world).inventory.get(id);
  const started = token(world, 'sale'), applied = reward.applySale(world.book, world.config, quote,
    sku => core.items.get(sku).basePrice, world.now);
  assert(applied.ok); // Physical sale is a transfer, not consumption.
  actor(world).inventory.set(id, before - n); if (!actor(world).inventory.get(id)) actor(world).inventory.delete(id);
  const paid = applied.paid;
  core.credit(world, actor(world), paid, { kind: 'transfer', id: 'procurement', from: 'reward-market' });
  const transferred = Math.min(reserve, paid), rows = [{ id, qty: n, slot: 'bag', paid,
    issued: paid - transferred, transferred, conditionMode: 'none' }];
  adapter.commitOperation(world, started, applied, { basisAction: { kind: 'unknown' }, incomeAction: { kind: 'sale', rows } });
  assert.equal(actor(world).wallet, marks + paid); core.conservation(world); return paid;
}

// Real monetary heads, typed owners, scopes and native rounding; the controller
// itself cannot create cash, stock, XP or an extra supply-reserve permission.
for (const premium of [false, true]) {
  const world = fixture({ premium }), config = clone(world.config), results = warmed(world);
  assert.equal(results[0].budgetPolicy.status, 'authored-fallback');
  const latest = results.at(-1);
  assert(latest.budget < latest.authoredBudget, JSON.stringify(latest.budgetPolicy));
  assert(latest.budgetPolicy.cashCostBasis.knownQty > 0);
  assert.equal(latest.budgetPolicy.cashCostBasis.unknownQty, 0);
  assert.equal(latest.budgetPolicy.cashCostBasis.externalQuoteQty, 0);
  assert.equal(latest.budgetPolicy.incomeAttributionUsed, false);
  assert.equal(latest.awards[0].xp, 37);
  assert.equal(latest.awards[0].marks, Math.floor(latest.awards[0].baseMarks * (premium ? 1.5 : 1)));
  assert.deepEqual(world.config, config);
  const before = wire(world), record = clone(world.book.receipts[latest.eventId]);
  const repeated = award(world, latest.eventId);
  assert(repeated.replay); assert.deepEqual(world.book.receipts[latest.eventId], record);
  assert.deepEqual(wire(world), before, 'Native receipt replay called policy or consumed evidence');
  const audited = adapter.audit(world);
  assert.equal(audited.audit.gap, 0); assert.equal(audited.audit.coverageComplete, false);
  assert.equal(adapter.coverage(world).scope, 'exercised-cohorts');
  assert.equal(adapter.coverage(world).fullServerCoverage, false);
  const restored = restart(wire(world));
  assert.equal(award(restored, latest.eventId).replay, true);
  assert.equal(restored.book.budgetControl.revision, world.book.budgetControl.revision);
  assert.equal(restored.book.metrics.issued, world.book.metrics.issued);
  world.now += 6 * MINUTE; restored.now = world.now;
  use(world); use(restored);
  const nextId = `restart-equivalence:${premium}`;
  assert.deepEqual(award(restored, nextId), award(world, nextId));
  count();
}

// Failed use/purchase cannot add accepted cost; duplicate capability cannot
// replay a decrease. Unknown opening/gifted inputs never become zero-cost use.
{
  const world = fixture(), before = wire(world), started = token(world, 'rejected-use');
  const rejected = core.consumeItems(world, actor(world), [{ id: 'ammo9', qty: 1 }]);
  assert.equal(rejected.ok, false); adapter.commitOperation(world, started, rejected);
  assert.deepEqual(wire(world), before);
  warmed(world);
  const actual = use(world);
  const accepted = wire(world);
  assert.equal(adapter.commitOperation(world, actual.started, { ok: true }).reason, 'operation-already-accepted');
  assert.deepEqual(wire(world), accepted);
  const noUse = award(world);
  assert(noUse.budget < noUse.authoredBudget);
  const missing = award(world);
  assert.equal(missing.budgetPolicy.reason, 'accepted-use-missing');
  const unknown = use(world, 1, { unknown: true });
  assert.equal(unknown.accepted.trusted, false);
  const fallback = award(world);
  assert.equal(fallback.budget, fallback.authoredBudget);
  assert.equal(fallback.budgetPolicy.reason, 'actual-use-delta-unconfirmed');
  count();
}

// The scope manifest cannot turn a missing adapter into production coverage.
{
  const world = fixture({ operations: ['use'] }); warmed(world);
  assert.equal(world.budget.lastDecision.canApply, false);
  assert(world.budget.lastDecision.reasons.includes('coverage-incomplete'));
  assert.equal(adapter.coverage(world).complete, false);
  count();
}

// Unknown use needs an actual executable finished offer AND actual maker/station
// proof. A catalog base price or a cheap listing alone cannot certify it.
{
  const world = fixture(); warmed(world);
  const started = token(world, 'gift');
  core.grantItems(world, actor(world), [{ id: 'ammo9', qty: 200 }], { source: 'opening' });
  adapter.commitOperation(world, started, { ok: true });
  use(world);
  const result = award(world);
  assert.equal(result.budgetPolicy.reason, 'supply-quote-unconfirmed');
  assert.equal(result.budgetPolicy.cashCostBasis.unknownQty, 1);
  assert(result.budgetPolicy.unresolvedItems.some(row => row.id === 'ammo9'));
  const sale = auction.placeSellOrder(world.auction, { ownerCharacterId: 'maker', ownerName: 'maker',
    itemId: 'ammo9', qty: 10, price: 3, category: 'ammo' },
    { ...cityAuctions.rulesForSeller(world.economy.auctions), setupFeePct: 0, taxPct: 0 }, world.now);
  assert(sale.ok); // Existing native stock transferred into escrow in this fixture.
  reward.recordItemFlow(world.book, world.config, { opening: [{ id: 'ammo9', qty: 10 }] }, world.now);
  use(world); const noMaker = award(world);
  assert.equal(noMaker.budgetPolicy.reason, 'supply-quote-unconfirmed');
  assert(noMaker.budgetPolicy.unresolvedItems.some(row => row.reason === 'maker-adapter-unconfirmed'));
  count();
}

// Native replacement depth must retain actual condition and instance rows.
// This local fixture registers gear use explicitly; the authored combat
// profile still covers only its existing supplies in all other scenarios.
{
  const world = fixture({ prepare(world) {
    core.grantItems(world, actor(world), [{ id: 'pistol', qty: 1 }], { source: 'opening', condition: 23 });
    core.grantItems(world, actor(world), [{ id: 'pistol', qty: 1 }], { source: 'opening', condition: 100 });
    world.config = { ...world.config, budgetTelemetry: { ...world.config.budgetTelemetry,
      profiles: { ...world.config.budgetTelemetry.profiles, 'combat-v1': { ...world.config.budgetTelemetry.profiles['combat-v1'],
        resources: [...world.config.budgetTelemetry.profiles['combat-v1'].resources, 'pistol'] } } } };
  } });
  warmed(world);
  const started = token(world, 'actual-gear-use'), used = core.consumeItems(world, actor(world), [{ id: 'pistol', qty: 1 }]);
  adapter.commitOperation(world, started, used, { basisAction: { kind: 'use', items: [{ id: 'pistol', qty: 1, slot: 'bag' }] },
    uses: { items: [{ id: 'pistol', qty: 1, slot: 'bag' }] } });
  assert.equal(actor(world).inventory.get('pistol'), 2);
  assert.deepEqual(actor(world).conditions.get('pistol').map(row => row.c), [23, 100]);
  const nativeQuote = production.quoteSupplies, nativeView = serverView.buildSnapshot;
  let supplied, owned;
  production.quoteSupplies = options => { owned = clone(options.owned); return nativeQuote(options); };
  serverView.buildSnapshot = options => { supplied = clone(options.actorOf('hunter')); return nativeView(options); };
  try { award(world); } finally { production.quoteSupplies = nativeQuote; serverView.buildSnapshot = nativeView; }
  assert.equal(owned.filter(row => row.id === 'pistol').reduce((n, row) => n + row.qty, 0), 1,
    'Native replacement view counted worn pistol as pristine depth');
  const expectedLots = actor(world).conditions.get('pistol');
  assert.deepEqual(supplied.inventory.filter(row => row.id === 'pistol').map(row => ({ qty: row.qty,
    c: row.condition, record: row.records[0] })), expectedLots.map(lot => ({ qty: lot.qty, c: lot.c, record: lot.record })));
  assert(supplied.inventory.some(row => row.id === 'ammo9' && row.condition === 100), 'Unconditioned supplies lost legal condition100');
  assert.deepEqual(supplied.rewardBudgetLoaded, []);

  // Preserved magazine metadata is not additional modeled physical ammo.
  // Flag the real ammo SKU rather than synthesizing usable loaded stock.
  expectedLots[1].record.loaded = 3;
  const gift = token(world, 'unknown-ammo-with-magazine');
  core.grantItems(world, actor(world), [{ id: 'ammo9', qty: 1 }], { source: 'opening' });
  adapter.commitOperation(world, gift, { ok: true });
  use(world); const unresolved = award(world);
  assert.equal(unresolved.budgetPolicy.reason, 'supply-quote-unconfirmed');
  assert(unresolved.budgetPolicy.unresolvedItems.some(row => row.id === 'ammo9' && row.reason === 'loaded-ammo-unmodeled'));
  assert.equal(expectedLots[1].record.loaded, 3);
  core.conservation(world); count();
}

// Accrued native repair liability is not a cash burn. Actual repair pays once,
// settles that asset's pending liability and keeps only the service debit.
for (const profile of [{ repairNorm: 0, scienceNorm: 0, talentRanks: {}, residentBonuses: {} },
  { repairNorm: .8, scienceNorm: .65, talentRanks: { repairman: 2 }, residentBonuses: { repairCostPct: -.15 } }]) {
  const world = fixture(); buy(world);
  actor(world).profile = clone(profile);
  const lot = actor(world).conditions.get('pistol')[0], wearKey = lot.record.itemRuntimeId;
  const started = token(world, 'shot');
  const result = core.consumeItems(world, actor(world), [{ id: 'ammo9', qty: 1 }]);
  const beforeCondition = lot.c; lot.c -= core.runtime.shotWear(actor(world).profile); lot.record.condition = lot.c;
  const burned = core.conservation(world).cash.burned;
  adapter.commitOperation(world, started, result, { basisAction: { kind: 'use', items: [{ id: 'ammo9', qty: 1 }] },
    uses: { items: [{ id: 'ammo9', qty: 1 }] }, wear: [{ itemId: 'pistol', wearKey }] });
  assert.equal(core.conservation(world).cash.burned, burned);
  const expected = Math.max(0, core.runtime.repairPrice('pistol', lot.c, profile) - core.runtime.repairPrice('pistol', beforeCondition, profile));
  const acceptedReference = world.book, acceptedBook = clone(world.book), repairStart = token(world, 'repair');
  const repaired = core.repair(world, actor(world), 'pistol', { runtimeId: wearKey });
  assert(repaired.ok && repaired.cost === expected);
  adapter.commitOperation(world, repairStart, repaired, { service: true, wear: [{ itemId: 'pistol', wearKey }] });
  const cfg = telemetry.normalizeConfig(world.config.budgetTelemetry), captured = telemetry.captureActivity(world.book.budgetTelemetry,
    { ownerKeys: ['hunter'], eventId: 'inspect-repair', routeKey: 'native-test', profileKey: 'combat-v1', now: world.now }, cfg);
  assert.equal(captured.proof.current[0].wearLiabilityMicros, 0);
  assert.equal(captured.proof.current[0].cashServiceCost, repaired.cost);
  assert(!captured.proof.reasons.includes('service-debit-unconfirmed'));
  assert.equal(core.conservation(world).cash.burned - burned, repaired.cost);
  assert.deepEqual(acceptedReference, acceptedBook, 'Publishing new telemetry mutated the prior accepted book');
  assert.notDeepEqual(world.book, acceptedBook);
  count();
}

// A granted real warehouse weapon is unknown acquisition, while unrelated
// paid ammunition keeps its cost basis. Construction/other cash is an actual
// sink, but it is never relabeled as this hunt's service cost.
{
  const world = fixture(); warmed(world);
  reward.bootstrap(world.book, world.config, [{ id: 'pistol', qty: 1 }], 'reward', world.now);
  const granted = reward.drawAuthoredLoot(world.book, world.config, [{ id: 'pistol', qty: 1 }], { now: world.now });
  assert.equal(granted.loot[0].id, 'pistol');
  const started = token(world, 'grant-gear');
  core.grantItems(world, actor(world), granted.loot, { source: null, drawn: granted });
  adapter.commitOperation(world, started, { ok: true });
  use(world);
  const cash = token(world, 'other-cash'), beforeBurned = core.conservation(world).cash.burned;
  const paid = core.burn(world, actor(world), 7, 'explicit-test-construction-fee');
  adapter.commitOperation(world, cash, paid, { cashPurpose: 'other' });
  const captured = telemetry.captureActivity(world.book.budgetTelemetry, { ownerKeys: ['hunter'], eventId: 'inspect-other-cost',
    routeKey: 'test', profileKey: 'combat-v1', now: world.now }, telemetry.normalizeConfig(world.config.budgetTelemetry));
  assert.equal(captured.proof.current[0].cashServiceCost, 0);
  const result = award(world);
  assert.equal(result.budgetPolicy.cashCostBasis.knownQty, 1);
  assert.equal(result.budgetPolicy.cashCostBasis.unknownQty, 0);
  assert.equal(core.conservation(world).cash.burned - beforeBurned, 7);
  assert.equal(adapter.audit(world).audit.gap, 0);
  const shard = require('node:crypto').createHash('sha256').update('hunter').digest('hex').slice(0, 2);
  assert.equal(Object.values(world.book.budgetTelemetry.selfProvisionShards[shard].hunter.goods)
    .some(row => row.id === 'pistol'), false, 'Warehouse weapon was assigned a free gather/purchase basis');
  count();
}

// Omitting a real accepted condition change cannot silently promise zero wear.
{
  const world = fixture(); warmed(world);
  const started = token(world, 'unclassified-wear'), result = core.consumeItems(world, actor(world), [{ id: 'ammo9', qty: 1 }]);
  const lot = actor(world).conditions.get('pistol')[0]; lot.c -= core.runtime.shotWear(actor(world).profile); lot.record.condition = lot.c;
  adapter.commitOperation(world, started, result, { basisAction: { kind: 'use', items: [{ id: 'ammo9', qty: 1 }] },
    uses: { items: [{ id: 'ammo9', qty: 1 }] } });
  assert.equal(award(world).budgetPolicy.reason, 'wear-change-unclassified');
  count();
}

// Natural origin -> actual funded sale -> actual purchase -> use is the only
// earned-income path here. Same SKU from opening and JSON receipt copies fail.
{
  const world = fixture(), cfg = telemetry.normalizeConfig(world.config.budgetTelemetry);
  const natural = core.runtime.natural('fold', 1, () => 0), sourceKey = 'native-corpse:one';
  assert(natural.length === 1 && natural[0].id === 'trophy');
  adapter.registerNaturalSource(world, { sourceKey, receiptId: 'native-natural:one', rows: natural, physicalRows: natural,
    at: world.now, expiresAt: world.now + 10 * MINUTE });
  const started = token(world, 'pickup');
  const incomeAction = adapter.takeNaturalSource(world, started, { sourceKey, before: natural, after: [], rows: natural });
  core.grantItems(world, actor(world), natural, { source: 'world' });
  adapter.commitOperation(world, started, { ok: true }, { incomeAction });
  assert.equal(incomeAction.kind, 'pveGrant');
  const paid = nativeSale(world, 'trophy', natural[0].qty); assert(paid > 0);
  buy(world, 'ammo9', 1); use(world);
  const capture = telemetry.captureActivity(world.book.budgetTelemetry, { ownerKeys: ['hunter'], eventId: 'income-evidence',
    routeKey: 'test', profileKey: 'combat-v1', now: world.now }, cfg);
  const state = world.book.budgetTelemetry.incomeAttribution;
  const shard = cryptoShard('hunter'), tracked = state.owners[shard].hunter;
  assert(tracked.resourceCredit.ammo9 > 0, 'Actual commodity-sale cash did not fund actual consumed supply');
  const proof = capture.proof;
  const bound = income.capture(state, { proof, now: world.now, bindings: [{ ownerKey: 'hunter', cashOwnerKey: 'hunter',
    inventoryHead: tracked.inventoryHead, inventoryRows: [...actor(world).inventory].map(([id, qty]) => ({ id, qty })),
    cashHead: world.budget.cashHeads.hunter, cashMarks: actor(world).wallet }] }, cfg);
  const known = { ammo9: { knownQty: 1, cashBasisMicros: paid * MICRO } };
  const credit = income.verifiedCredit(bound.scope, proof, 'hunter', known, 0, world.now);
  assert(credit.verified && credit.amount > 0 && credit.amount <= paid);
  assert.equal(income.verifiedCredit(clone(bound.scope), proof, 'hunter', known, 0, world.now).verified, false);
  assert.throws(() => adapter.commitOperation(restart(wire(world)), started, { ok: true }), /Untrusted or restored/);
  count();
}
function cryptoShard(key) { return require('node:crypto').createHash('sha256').update(JSON.stringify(key)).digest('hex').slice(0, 2); }

// Atomic staging boundary: a discarded world never publishes use/capture/issue.
// After JSON recovery, the same accepted event and all native heads occur once.
{
  const original = fixture(); warmed(original); const saved = wire(original), originalBook = original.book;
  for (const stage of ['after-use', 'after-policy-before-delivery']) {
    const draft = restart(saved); draft.now += 6 * MINUTE; use(draft);
    if (stage !== 'after-use') award(draft, 'discarded-event');
    assert.deepEqual(wire(original), saved); assert.strictEqual(original.book, originalBook);
    const retried = restart(saved); retried.now += 6 * MINUTE; use(retried);
    const result = award(retried, 'accepted-event');
    const replayed = restart(wire(retried));
    assert.equal(award(replayed, 'accepted-event').replay, true);
    assert.equal(replayed.book.metrics.issued, retried.book.metrics.issued);
    assert.equal(replayed.book.budgetControl.revision, retried.book.budgetControl.revision);
    assert.equal(replayed.book.receipts['accepted-event'].budget, result.budget);
  }
  // Changing currency without a counter is a real unresolved gap, not new
  // control permission or a synthesized compensating source/sink.
  actor(original).wallet++;
  const audit = adapter.audit(original);
  assert.equal(audit.audit.reconciled, false); assert.equal(audit.audit.gap, 1);
  original.now += 6 * MINUTE; use(original);
  const refused = reward.awardActivity(original.book, original.config, { eventId: 'unreconciled-world', now: original.now,
    kind: 'enemy', creatureTypeId: 'dustling', tier: 1, mode: 'peaceful', baseMarks: 100, baseXp: 37,
    allowGear: false, participants: [{ id: 'hunter', contribution: 1 }] });
  assert.equal(refused.budgetPolicy.reason, 'coverage-incomplete');
  count();
}

console.log(`check-reward-world-budget: PASS (${assertions} focused native scenarios; exercised scope only; no core integration)`);
