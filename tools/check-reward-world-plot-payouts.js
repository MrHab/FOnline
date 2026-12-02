#!/usr/bin/env node
'use strict';

// Canonical imports; candidate execution is isolated by a separate explicit
// loader. Opening public infrastructure is a declared finite fixture, not a
// claim that this check simulates prior construction or a 24h rent acquisition.
const assert = require('node:assert/strict'), crypto = require('node:crypto');
const core = require('./reward-world-model'), stations = require('./reward-world-station-plots');
const activities = require('./reward-world-activities'), plotBudget = require('./reward-world-plot-budget');
const budget = require('./reward-world-budget'), operations = require('./reward-world-budget-operations');
const stationView = require('./reward-world-station-budget-view'), runner = require('./analyze-reward-world');
const plots = require('../src/server/crafting-plots');
const wire = w => JSON.parse(JSON.stringify(core.snapshot(w))), a = (w, id) => w.agents.get(id);
const inv = (w, id, sku) => a(w, id).inventory.get(sku) || 0;
const roomCap = () => core.items.get('silver').stackLimit;
const ownBasis = (w, id) => w.book.budgetTelemetry.selfProvisionShards[crypto.createHash('sha256').update(id).digest('hex').slice(0, 2)][id];
function known(w, owner, sku) {
  return (ownBasis(w, owner).goods[JSON.stringify(['bag', sku])]?.lots || [])
    .reduce((n, row) => n + (row.cashBasisMicros || 0), 0);
}
function exact(w) {
  const r = core.conservation(w); assert.equal(r.cash.difference, 0); assert.equal(r.items.difference, 0);
  assert.equal(r.runtimeInstances.duplicates, 0);
  for (const owner of w.agents.values()) assert(!owner.inventory.has('silver'));
  return r;
}
function phase(w, activeIds) {
  assert(!w.phaseState); core.step(w, { activeIds, reservedIds: activeIds, maxEvents: 0 });
  assert(w.phaseState); assert.deepEqual(w.phaseState.activeIds, activeIds);
}
function next(w) { return w.phaseState.queue.slice().sort((x, y) => x.at - y.at || x.order - y.order)[0]; }
function admit(w, owner = 'user', batches = 1) {
  assert(w.phaseState && a(w, owner).active);
  const before = wire(w), result = core.craft(w, owner, 'ammo9', { batches });
  assert(result.pending, result.reason || result.error); const child = w.pendingActions[owner];
  assert(child?.kind === 'craft'); assert.equal(a(w, owner).wallet, before.agents.find(x => x.id === owner).wallet);
  assert.deepEqual(w.activities.plots.payouts, before.activities.plots.payouts, 'Admission never delivers a fee');
  w.phaseState.queue.push({ at: child.finishAt, order: ++w.phaseState.order, agentId: owner, round: w.options.maxActionsPerHour, complete: true });
  w.phaseState.queue.sort((x, y) => x.at - y.at || x.order - y.order);
  return child;
}
function complete(w, owner = 'user') {
  for (let n = 0; n < 100 && w.pendingActions[owner]; n++) core.step(w, { maxEvents: 1 });
  assert(!w.pendingActions[owner]); exact(w);
  const event = w.events.findLast(x => x.kind === 'craft' && x.agentId === owner);
  // A deliberately tiny diagnostic cap can omit the event. Domain assertions
  // below use wallet/native counters/items, never this optional diagnostic.
  return event;
}
function craft(w, batches = 1) { admit(w, 'user', batches); return complete(w); }
function finishHour(w) { core.step(w); assert(!w.phaseState); exact(w); }
function claim(w, owner, id = 'target_claim') {
  const result = activities.claimPlotPayout(w, core, owner, { id, locationId: 'settlement' });
  assert(result.ok, result.error || result.reason); exact(w); return result;
}
function action(w, event) {
  const result = activities.performPlotAction(w, core, event); assert(result.ok, result.error || result.reason); exact(w); return result;
}
function refs(w) {
  return { book: w.book, budget: w.budget, activities: w.activities, cash: w.cash, events: w.events, agents: w.agents,
    owners: [...w.agents], pending: w.pendingActions, phase: w.phaseState, queue: w.phaseState?.queue, clock: w.clock,
    child: w.pendingActions.user, completion: w.phaseState ? next(w) : null, policy: w.book._moneyBudgetPolicy };
}
function unchangedRefs(w, r) {
  for (const key of ['book', 'budget', 'activities', 'cash', 'events', 'agents', 'clock']) assert.equal(w[key], r[key], key);
  assert.equal(w.pendingActions, r.pending); assert.equal(w.phaseState, r.phase); assert.equal(w.phaseState?.queue, r.queue);
  for (const [id, actor] of r.owners) assert.equal(a(w, id), actor, id);
  assert.equal(w.pendingActions.user, r.child); if (r.phase) assert.equal(next(w), r.completion);
  assert.equal(w.book._moneyBudgetPolicy, r.policy); assert.equal(typeof r.policy, 'function');
}
function fixture({ receiverWallet = 5000, maxEventsPerHour = 50000 } = {}) {
  let w = core.createWorld({ profile: 'established', seed: 17, premiumShare: 0, seedProfile: 'none',
    resourceLocationIds: [], sourceMode: 'authored', strategyMode: 'maintained', budgetMode: 'native', clockMode: 'native',
    referenceMode: 'authored', progressionMode: 'native', intentMode: 'persistent', stationAccessMode: 'native-plots',
    plotBudgetMode: 'native', budgetMarketHubLocationId: 'settlement', maxEventsPerHour, agents: [
      { id: 'user', role: 'producer', tier: 1, professionTier: 1, premium: false, wallet: 5000, inventory: [] },
      { id: 'landlord', role: 'producer', tier: 1, professionTier: 1, premium: false, wallet: receiverWallet,
        inventory: [{ id: 'medkit', qty: 1 }, { id: 'pistol', qty: 1, condition: 37,
          records: [{ id: 'payout_owner_gun', itemRuntimeId: 'payout_owner_gun', baseId: 'pistol', condition: 37, loaded: 2, weaponMods: {} }] }] },
      { id: 'supplier', role: 'producer', tier: 1, professionTier: 1, premium: false, wallet: 5000,
        inventory: [{ id: 'ore', qty: 200 }, { id: 'wood', qty: 200 }] }
    ] });
  const lots = stations.budgetLocation(w, 'settlement').cityPlan.plots.filter(x => x.open).slice(0, 3); assert.equal(lots.length, 3);
  for (const [i, id] of ['landlord', 'supplier'].entries()) {
    const p = plots.ensurePlot(w.activities.plots, w.economy.plots, { locationId: 'settlement', objectId: lots[i].id, station: 'ammo_bench' });
    Object.assign(p, { lessee: { characterId: id, name: id }, leaseStartsAt: w.now, leaseEndsAt: w.now + w.economy.plots.leaseDays * 24 * core.HOUR });
  }
  activities.snapshot(w);
  const openingRefs = Object.fromEntries(['landlord', 'supplier'].map((id, i) => {
    const object = stations.stationObjects(w, 'settlement').find(o => o.interactive?.plotId === lots[i].id && o.model === 'craftStationAmmo');
    assert(object); return [id, { locationId: 'settlement', objectId: object.id, plotId: plots.plotIdFor('settlement', lots[i].id) }];
  }));
  a(w, 'user').stationRefs = { ammo_bench: openingRefs.landlord };
  for (const sku of ['ore', 'wood']) {
    const price = core.items.get(sku).basePrice;
    assert(core.list(w, 'supplier', sku, 30, price).ok);
    const bought = core.buyAuction(w, 'user', sku, 30); assert(bought.ok, bought.reason); assert.equal(bought.qty, 30);
    assert.equal(known(w, 'user', sku), bought.paid * 1000000);
  }
  exact(w); const saved = wire(w); w = core.restore(saved); assert.deepEqual(wire(w), saved);
  return { world: w, openingRefs, emptyLot: lots[2], openingInfrastructure: 'two explicitly endowed finite T1 public stations/leases, no constructed-this-run claim' };
}
function quote(w) { const result = core.resolveStation(w, 'user', 'ammo9'); assert(result.ok, result.reason); return result; }
function prepareBacklog(batches = 1, options) {
  const f = fixture(options), w = f.world; phase(w, ['user']); const fee = quote(w).quote.fee * batches;
  craft(w, batches); assert.equal(w.activities.plots.payouts.landlord, fee); finishHour(w); return { ...f, fee };
}
function faultPending(kind) {
  const { world: w } = fixture(); phase(w, ['user', 'landlord']); const child = admit(w), saved = wire(w), old = refs(w);
  assert.equal(next(w).at, child.finishAt);
  const clean = core.restore(saved); complete(clean);
  const originalCredit = core.credit, originalFactory = stationView.createAdapter; let seen = false;
  if (kind === 'wallet') core.credit = (...args) => {
    if (args[3]?.id === 'plot-payout') { seen = true; assert(!(args[0].activities.plots.payouts.landlord > 0)); return { ok: false, reason: 'late-payout-wallet-fault' }; }
    return originalCredit(...args);
  };
  else stationView.createAdapter = options => {
    const adapter = originalFactory(options); return { ...adapter, validateOptions(draft) {
      if (draft !== w && inv(draft, 'user', 'ammo9') > inv(w, 'user', 'ammo9') && a(draft, 'landlord').wallet > a(w, 'landlord').wallet) {
        seen = true; throw Error('late-payout-final-bind-fault');
      }
      return adapter.validateOptions(draft);
    } };
  };
  try { assert.throws(() => core.step(w, { maxEvents: 1 }), /Prevalidated pending action failed|late-payout/); }
  finally { core.credit = originalCredit; stationView.createAdapter = originalFactory; }
  assert(seen); const expected = structuredClone(saved); expected.now = child.finishAt;
  assert.deepEqual(wire(w), expected); unchangedRefs(w, old); exact(w);
  const retry = core.restore(wire(w)); assert.deepEqual(wire(retry), wire(w)); complete(retry);
  assert.deepEqual(wire(retry), wire(clean)); exact(retry);
}
function run({ selectedGroups } = {}) {
  const beforeHashes = runner.sourceHashes({ nativePlots: true }), groups = [];
  if (selectedGroups !== undefined) assert(Array.isArray(selectedGroups) && selectedGroups.length > 0
    && selectedGroups.every(n => Number.isInteger(n) && n >= 1 && n <= 7) && new Set(selectedGroups).size === selectedGroups.length);
  const selection = selectedGroups === undefined ? null : new Set(selectedGroups); let currentGroup;
  const group = (number, body) => { if (!selection || selection.has(number)) { currentGroup = number; body(); } };
  const pass = (name, details = {}) => { groups.push({ number: currentGroup, name, ...details }); console.log(`PASS ${currentGroup}: ${name}`); };
  // 1. A real earlier fee is retained while offline, then the next paid craft
  // moves the whole native backlog to its actual online payee in one parent.
  group(1, () => {
    const { world: w, fee } = prepareBacklog(); phase(w, ['user', 'landlord']);
    const before = wire(w), oldBook = w.book, oldTelemetry = structuredClone(w.book.budgetTelemetry), ownerPhysical = structuredClone([...a(w, 'landlord').conditions]);
    const q = quote(w).quote, sequence = w.budget.operationSequence, heads = { ...w.budget.cashHeads }, input = new Map(a(w, 'user').inventory);
    const event = craft(w); assert(event); assert.equal(event.fee, q.fee);
    assert.equal(a(w, 'landlord').wallet, before.agents.find(x => x.id === 'landlord').wallet + fee + q.fee);
    assert.equal(w.activities.plots.payouts.landlord, undefined);
    assert.equal(w.activities.plots.metrics.transferred - before.activities.plots.metrics.transferred, q.fee + fee + q.fee);
    assert.equal(w.budget.operationSequence, sequence + 1); assert.equal(w.budget.cashHeads.user, heads.user + 1); assert.equal(w.budget.cashHeads.landlord, heads.landlord + 1);
    assert.deepEqual([...a(w, 'landlord').conditions], ownerPhysical); assert.equal(known(w, 'landlord', 'pistol'), 0);
    assert.deepEqual(oldBook.budgetTelemetry, oldTelemetry, 'Old COW book/telemetry remains unchanged');
    let inputMarks = 0; for (const sku of ['ore', 'wood']) inputMarks += (input.get(sku) - inv(w, 'user', sku)) * core.items.get(sku).basePrice;
    const previousBasis = (before.book.budgetTelemetry.selfProvisionShards[crypto.createHash('sha256').update('user').digest('hex').slice(0, 2)].user.goods[JSON.stringify(['bag', 'ammo9'])]?.lots || []).reduce((n, x) => n + (x.cashBasisMicros || 0), 0);
    assert.equal(known(w, 'user', 'ammo9') - previousBasis, (inputMarks + q.fee) * 1000000);
    assert.equal(exact(w).cash.issued, exact(core.restore(before)).cash.issued);
    assert(budget.audit(w).audit.reconciled); const saved = wire(w); assert.deepEqual(wire(core.restore(saved)), saved);
    pass('online craft transfers genuine full backlog, records child cash once and preserves paid output basis', { fee: q.fee, backlog: fee });
  });
  // 2. Stale active flag outside a current phase is not online. The explicit
  // targeted primitive later claims once without simulating a full HTTP call.
  group(2, () => {
    const { world: w } = fixture(); phase(w, ['user', 'landlord']); finishHour(w);
    assert.equal(a(w, 'landlord').active, true); assert(!w.phaseState);
    const result = core.craft(w, 'user', 'ammo9'); assert(result.ok, result.error || result.reason);
    const pending = w.activities.plots.payouts.landlord; assert(pending > 0);
    const saved = wire(w), restored = core.restore(saved); assert.deepEqual(wire(restored), saved);
    activities.applyHour(restored, core, { worldActivities: { events: [] } }); assert.equal(restored.activities.plots.payouts.landlord, pending);
    phase(restored, ['landlord']); assert.equal(claim(restored, 'landlord').amount, pending);
    assert.equal(claim(restored, 'landlord', 'empty_target_claim').amount, 0);
    const head = wire(restored); assert.equal(claim(restored, 'landlord').amount, 0); assert.deepEqual(wire(restored), head);
    assert(!restored.activities.receipts['event:target_claim'], 'Targeted state delivery does not add permanent receipts');
    pass('offline Map/stale active retains custody; targeted online backlog claim/repeat/restart is once');
  });
  // 3. Gross bid debit and old bidder refund are distinct child cash frames.
  group(3, () => {
    const { world: w, emptyLot } = fixture(); phase(w, ['user', 'landlord']);
    const base = { kind: 'plotBid', locationId: 'settlement', objectId: emptyLot.id };
    action(w, { ...base, id: 'first_plot_bid', agentId: 'landlord', amount: w.economy.plots.minBid });
    const plotId = plots.plotIdFor('settlement', emptyLot.id), amount = plots.minNextBid(w.activities.plots.plots[plotId], w.economy.plots);
    const before = wire(w), sequence = w.budget.operationSequence, heads = { ...w.budget.cashHeads }, prior = w.activities.plots.plots[plotId].bid.amount;
    const second = { ...base, id: 'second_plot_bid', agentId: 'user', amount }, old = refs(w), originalCredit = core.credit;
    let faultObserved = false;
    core.credit = (...args) => {
      if (args[3]?.id === 'plot-payout') { faultObserved = true; return { ok: false, reason: 'late-outbid-refund-credit-fault' }; }
      return originalCredit(...args);
    };
    let refused;
    try { refused = activities.performPlotAction(w, core, second); } finally { core.credit = originalCredit; }
    assert(faultObserved); assert.equal(refused.ok, false); assert.deepEqual(wire(w), before); unchangedRefs(w, old);
    action(w, second);
    assert.equal(a(w, 'user').wallet, before.agents.find(x => x.id === 'user').wallet - amount);
    assert.equal(a(w, 'landlord').wallet, before.agents.find(x => x.id === 'landlord').wallet + prior);
    assert.equal(w.activities.plots.payouts.landlord, undefined); assert.equal(w.budget.operationSequence, sequence + 1);
    assert.equal(w.budget.cashHeads.user, heads.user + 1); assert.equal(w.budget.cashHeads.landlord, heads.landlord + 1);
    assert.equal(w.activities.plots.metrics.transferred - before.activities.plots.metrics.transferred, amount + 2 * prior);
    const accepted = wire(w); assert(action(w, second).replay); assert.deepEqual(wire(w), accepted);
    const denied = activities.performPlotAction(w, core, { ...base, id: 'leading_bid_rejected', agentId: 'user', amount: amount + 100 });
    assert.equal(denied.ok, false); assert.deepEqual(wire(w), accepted);
    const offline = core.restore(before); finishHour(offline); phase(offline, ['user']);
    action(offline, second); assert.equal(offline.activities.plots.payouts.landlord, prior);
    assert.equal(a(offline, 'landlord').wallet, before.agents.find(x => x.id === 'landlord').wallet);
    finishHour(offline); phase(offline, ['landlord']); assert.equal(claim(offline, 'landlord', 'later_refund_claim').amount, prior);
    pass('native outbid returns actual escrow to online old bidder; rejected/replayed bid never duplicates refund', { escrow: amount, refund: prior });
  });
  // 4. Use the authored cap, retain the exact residual, then open room with an
  // actual native listing setup fee rather than an invented wallet decrement.
  group(4, () => {
    const { world: w, fee } = prepareBacklog(3, { receiverWallet: roomCap() - 1 }); phase(w, ['landlord']);
    const total = w.activities.plots.payouts.landlord; assert.equal(total, fee); assert(total > 1);
    assert.equal(claim(w, 'landlord', 'capped_claim').amount, 1); assert.equal(a(w, 'landlord').wallet, roomCap());
    assert.equal(w.activities.plots.payouts.landlord, total - 1); assert.equal(claim(w, 'landlord', 'zero_room_claim').amount, 0);
    const wallet = a(w, 'landlord').wallet, listed = core.list(w, 'landlord', 'medkit', 1, core.items.get('medkit').basePrice); assert(listed.ok, listed.reason);
    const paidSetup = wallet - a(w, 'landlord').wallet; assert(paidSetup > 0);
    const expected = Math.min(paidSetup, total - 1); assert.equal(claim(w, 'landlord', 'after_native_fee_claim').amount, expected);
    assert.equal(w.activities.plots.payouts.landlord || 0, total - 1 - expected); exact(w);
    pass('authored currency headroom gives partial/zero delivery with retained remainder and real-spend release');
  });
  // 5. Both a refused late credit and a throwable final bind discard the SAME
  // pending craft/payment/receiver/capability draft, then retry once.
  group(5, () => {
    faultPending('wallet'); faultPending('binding');
    pass('late take/credit and final-bind faults roll back both owners/full wire/refs/pending; JSON single retry matches');
  });
  // 6. The minute clock does not settle native plot auctions. A targeted
  // financial claim must not settle a due unrelated lot; the explicit native
  // settlement is separately tested and never pays mapped online/offline actors.
  group(6, () => {
    const { world: w, openingRefs, emptyLot } = fixture(); phase(w, ['user']); craft(w);
    a(w, 'user').stationRefs.ammo_bench = openingRefs.supplier; craft(w); finishHour(w);
    const liabilities = structuredClone(w.activities.plots.payouts); assert(liabilities.landlord > 0 && liabilities.supplier > 0);
    // A different bidder must not legitimately drain supplier's fee backlog
    // through that supplier's own successful native plot-action reply.
    phase(w, ['user']); action(w, { id: 'unrelated_native_bid', kind: 'plotBid', agentId: 'user', locationId: 'settlement', objectId: emptyLot.id, amount: w.economy.plots.minBid });
    const plotId = plots.plotIdFor('settlement', emptyLot.id), due = w.activities.plots.plots[plotId].auctionEndsAt;
    finishHour(w);
    while (w.now < due) core.step(w, { activeIds: [] });
    assert(w.activities.plots.plots[plotId].bid); phase(w, ['landlord', 'supplier']);
    assert.equal(claim(w, 'landlord', 'target_without_settlement').amount, liabilities.landlord);
    assert(w.activities.plots.plots[plotId].bid, 'Targeted claim does not settle unrelated due lease');
    assert.equal(w.activities.plots.payouts.supplier, liabilities.supplier);
    const supplierWallet = a(w, 'supplier').wallet;
    activities.applyHour(w, core, { worldActivities: { events: [] } });
    assert(!w.activities.plots.plots[plotId].bid); assert.equal(w.activities.plots.plots[plotId].lessee.characterId, 'user');
    assert.equal(a(w, 'supplier').wallet, supplierWallet); assert.equal(w.activities.plots.payouts.supplier, liabilities.supplier); exact(w);
    // Same actual craft path: own fee is zero; expired/unleased fee is a burn,
    // never a payee transfer. These edits declare existing opening lease state,
    // not a claim that this test waited a week or paid renewal rent.
    const own = fixture().world; a(own, 'user').stationRefs.ammo_bench = openingRefs.landlord;
    own.activities.plots.plots[openingRefs.landlord.plotId].lessee = { characterId: 'user', name: 'user' };
    phase(own, ['user', 'landlord']); assert.equal(quote(own).quote.fee, 0); craft(own); assert(!own.activities.plots.payouts.landlord);
    const unleased = fixture().world, p = unleased.activities.plots.plots[openingRefs.landlord.plotId];
    p.lessee = null; p.leaseStartsAt = 0; p.leaseEndsAt = 0; activities.snapshot(unleased);
    phase(unleased, ['user', 'landlord']); const before = exact(unleased).cash.burned, q = quote(unleased).quote; assert(!q.payee); craft(unleased);
    assert.equal(exact(unleased).cash.burned - before, q.fee); assert(!unleased.activities.plots.payouts.landlord);
    pass('native lease-only settlement holds unrelated liabilities; targeted claim and own/unleased craft remain distinct');
  });
  // 7. Private capabilities are neither JSON certificates nor reusable. A
  // diagnostic event cap changes completeness only, never accepted physics.
  group(7, () => {
    const { world: w } = fixture(); phase(w, ['user', 'landlord']);
    const before = wire(w); assert.throws(() => plotBudget.beginPayout(w, {}, { payeeId: 'landlord', payerId: 'user', trigger: 'craft-fee' }));
    assert.deepEqual(wire(w), before);
    let observed = 0; const original = operations.payout;
    operations.payout = (draft, cap, mutate) => {
      const parent = operations.plotParentCapability(draft);
      assert.throws(() => plotBudget.payoutActor(draft, JSON.parse(JSON.stringify(cap)), parent));
      const result = original(draft, cap, mutate); assert.throws(() => plotBudget.payoutActor(draft, cap, parent)); observed++; return result;
    };
    try { craft(w); } finally { operations.payout = original; }
    assert(observed > 0); exact(w);
    const full = fixture().world, small = fixture({ maxEventsPerHour: 1 }).world;
    phase(full, ['user', 'landlord']); phase(small, ['user', 'landlord']); craft(full); craft(small); craft(full); craft(small);
    const normalize = world => { const saved = wire(world); delete saved.events; delete saved.eventsDropped; delete saved.options.maxEventsPerHour; return saved; };
    assert.deepEqual(normalize(small), normalize(full)); assert(small.eventsDropped > 0);
    pass('private payout proof rejects forged/reused capabilities; diagnostic truncation cannot alter delivery physics');
  });
  const afterHashes = runner.sourceHashes({ nativePlots: true }); assert.deepEqual(afterHashes, beforeHashes);
  return { status: selection ? 'partial-pass' : 'pass', groups, selectedGroups: selectedGroups || [1, 2, 3, 4, 5, 6, 7], sourceHashes: beforeHashes, sourceChanged: [],
    scope: 'exercised finite native plot financial transfer fixtures; no HTTP/geographic/72h market-equilibrium certificate',
    opening: 'declared finite public infrastructure, personal wallets/items; recipe inputs then bought natively',
    notes: ['One separate 24h zero-actor clock advance tests actual unrelated auction due time; no construction matrix rerun.',
      'Embedded loaded-ammo quantity remains outside model accounting; receiver runtime metadata is preserved unchanged.',
      'Targeted state primitive does not simulate production handler preliminary lease tick or invent request frequency.'] };
}
if (require.main === module) console.log(JSON.stringify(run(), null, 2));
module.exports = { run, fixture };
