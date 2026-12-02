'use strict';

// New focused behavior for the private draft-copy path. Canonical imports only;
// run in a separately pinned physical source fixture after explicit GO.
const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const budget = require('./reward-world-budget');
const activities = require('./reward-world-activities');
const stations = require('./reward-world-station-plots');
const plots = require('../src/server/crafting-plots');
const wire = w => JSON.parse(JSON.stringify(core.snapshot(w)));
const row = (w, id = 'user') => w.agents.get(id);
function exact(w) {
  const result = core.conservation(w);
  assert.equal(result.cash.difference, 0); assert.equal(result.items.difference, 0);
  assert.equal(result.runtimeInstances.duplicates, 0); return result;
}
function references(w) {
  return { agents: w.agents, owners: new Map(w.agents), phase: w.phaseState, queue: w.phaseState?.queue,
    book: w.book, budget: w.budget, auction: w.auction, activities: w.activities,
    pending: w.pendingActions, child: w.pendingActions.user, job: w.phaseState?.queue[0],
    resources: w.resources, cash: w.cash, events: w.events, sources: w.sources };
}
function stableOwners(w, old) {
  for (const [id, owner] of old.owners) assert.equal(w.agents.get(id), owner, 'Canonical owner ' + id);
  assert.equal(w.phaseState, old.phase, 'Canonical phase');
}
function stableRollback(w, old) {
  stableOwners(w, old);
  for (const key of ['agents', 'book', 'budget', 'auction', 'activities', 'resources', 'cash', 'events', 'sources'])
    assert.equal(w[key], old[key], 'Rollback reference ' + key);
  assert.equal(w.pendingActions, old.pending); assert.equal(w.pendingActions.user, old.child);
  if (old.phase) { assert.equal(w.phaseState.queue, old.queue); assert.equal(w.phaseState.queue[0], old.job); }
}
function prepare() {
  const bill = plots.stationBuildCost(core.economy.plots, 'tool_bench'), recipe = core.recipes.get('axe');
  assert(recipe && recipe.station === 'tool_bench');
  const w = core.createWorld({ sourceMode: 'authored', resourceLocationIds: ['settlement'], seedProfile: 'none', seed: 17,
    budgetMode: 'native', stationAccessMode: 'native-plots', plotBudgetMode: 'native', budgetMarketHubLocationId: 'settlement',
    progressionMode: 'native', strategyMode: 'maintained', clockMode: 'native', referenceMode: 'authored',
    intentMode: 'persistent', premiumShare: 0, actionBudgetSeconds: 10, agents: [
      { id: 'owner', tier: 1, role: 'producer', wallet: 1000, professionTier: 1,
        inventory: Object.entries(bill).filter(([id]) => id !== 'silver').map(([id, qty]) => ({ id, qty })) },
      { id: 'user', tier: 1, role: 'producer', wallet: 2000, professionTier: 1,
        inventory: [...Object.entries(recipe.inputs).filter(([id]) => id !== 'silver').map(([id, qty]) => ({ id, qty: qty * 4 })),
          { id: 'pistol', qty: 1, condition: 67 }] },
      { id: 'supplier', tier: 1, role: 'producer', wallet: 1000, professionTier: 1, inventory: [{ id: 'ore', qty: 4 }] }
    ] });
  const lot = stations.location(core.catalogs, 'settlement').cityPlan.plots.find(p => p.open); assert(lot);
  const plotId = plots.plotIdFor('settlement', lot.id);
  const apply = event => {
    const result = activities.applyHour(w, core, { worldActivities: { hourIndex: w.hour,
      events: event ? [{ hour: w.hour, ...event }] : [] } });
    assert.equal(result.rejected, 0); exact(w); return result;
  };
  assert.equal(apply({ id: 'copy_fixture_bid', kind: 'plotBid', agentId: 'owner', locationId: 'settlement', objectId: lot.id,
    amount: core.economy.plots.minBid }).applied, 1);
  const due = w.activities.plots.plots[plotId].auctionEndsAt;
  assert(due > w.now && due - w.now <= 24 * core.HOUR);
  while (w.now < due) core.step(w, { activeIds: [] });
  apply();
  assert.equal(apply({ id: 'copy_fixture_build', kind: 'plotBuild', agentId: 'owner', plotId, station: 'tool_bench' }).applied, 1);
  const object = stations.stationObjects(w, 'settlement').find(o => o.interactive?.plotId === lot.id
    && stations.matchesStation(core.catalogs, o, 'tool_bench')); assert(object);
  row(w).stationRefs = { tool_bench: { locationId: 'settlement', objectId: object.id, plotId } };
  assert(core.resolveStation(w, 'user', 'axe').quote.fee > 0);
  assert(core.list(w, 'supplier', 'ore', 2, core.items.get('ore').basePrice).ok);
  assert.equal(budget.coverage(w).complete, true); exact(w);
  return { saved: wire(w), fixture: { hours: w.hour, plotId, due, minBid: core.economy.plots.minBid,
    finiteNativeListing: { itemId: 'ore', qty: 2, price: core.items.get('ore').basePrice } } };
}

// The comparison path is actual public restore(snapshot(w)), including its
// full clone and all native validators in THIS same physical source version.
// It is not a second model revision and does not forge source hashes.
function compare(saved, operation) {
  const optimized = core.restore(saved), expected = core.restore(core.snapshot(optimized));
  const input = wire(optimized), entry = wire(expected), old = references(optimized);
  const referenceResult = operation(expected); assert(referenceResult?.ok !== false);
  exact(expected); const expectedWire = wire(expected); let entered = false;
  const result = core.transaction(optimized, draft => {
    entered = true; assert.deepEqual(wire(draft), entry, 'Optimized private draft equals strict public construction');
    assert.notEqual(draft.book, optimized.book); assert.notEqual(row(draft), row(optimized));
    return operation(draft);
  });
  assert(entered); assert.deepEqual(result, referenceResult); assert.deepEqual(wire(optimized), expectedWire);
  stableOwners(optimized, old); exact(optimized);
  assert.deepEqual(wire(core.restore(input)), input, 'Original saved input remains a pure restore source');
  return optimized;
}
function run() {
  const results = [], pass = (name, facts = {}) => { results.push({ name, ...facts }); console.log('PASS ' + results.length + ': ' + name); };
  const prepared = prepare(), start = prepared.saved;
  {
    const w = core.restore(start), before = wire(w), refs = references(w), saved = core.snapshot(w);
    const restored = core.restore(saved); restored.book.bootstrap.copy_probe = { nested: [1] };
    row(restored).conditions.get('pistol')[0].record.weaponMods.copy_probe = 1;
    assert.deepEqual(wire(w), before); assert.equal(saved.book.bootstrap.copy_probe, undefined);
    const expected = core.restore(core.snapshot(w));
    const result = core.transaction(w, draft => {
      assert.deepEqual(wire(draft), wire(expected));
      draft.book.bootstrap.copy_probe = { nested: [1] };
      draft.book.bootstrap.copy_probe.nested.push(2);
      draft.book.receipts.copy_probe = { nested: { value: 3 } };
      row(draft).conditions.get('pistol')[0].record.condition = 1;
      draft.activities.plots.payouts.owner = 19; // discarded fault seam, never accepted money
      return { ok: false, reason: 'copy-isolation-refusal' };
    });
    assert.equal(result.reason, 'copy-isolation-refusal'); assert.deepEqual(wire(w), before); stableRollback(w, refs); exact(w);
    pass('Public isolation and private nested-book refusal retain exact wire/references');
  }
  {
    const w = compare(start, draft => {
      assert(core.transferCash(draft, 'user', 'owner', 7, 'copy-check-transfer').ok);
      const bought = core.buyAuction(draft, 'user', 'ore', 1); assert.equal(bought.qty, 1); assert(bought.paid > 0);
      return bought;
    });
    assert.equal(w.events.filter(e => e.kind === 'trade' && e.itemId === 'ore').length, 1);
    pass('Strict public construction versus optimized transaction: actual transfer and native finite fill');
  }
  {
    const w = core.restore(start), before = wire(w), refs = references(w); let filled = false;
    const result = core.transaction(w, draft => {
      const bought = core.buyAuction(draft, 'user', 'ore', 1); assert.equal(bought.qty, 1); filled = true;
      throw Error('copy-after-native-fill');
    });
    assert(filled); assert.equal(result.reason, 'transaction-aborted'); assert.match(result.error, /copy-after-native-fill/);
    assert.deepEqual(wire(w), before); stableRollback(w, refs); exact(w);
    const clean = compare(start, draft => core.buyAuction(draft, 'user', 'ore', 1));
    assert(core.transaction(w, draft => core.buyAuction(draft, 'user', 'ore', 1)).ok);
    assert.deepEqual(wire(w), wire(clean));
    pass('Throw after actual native fill rolls back all state; one retry equals clean strict control');
  }
  let pending;
  {
    const phase = core.restore(start); core.step(phase, { activeIds: ['user'], reservedIds: ['user'], maxEvents: 0 });
    const w = compare(wire(phase), draft => {
      const result = core.craft(draft, 'user', 'axe'); assert(result.pending);
      return { ok: true, pendingResult: result }; // accepted prepaid admission, same native wrapper contract
    });
    const child = w.pendingActions.user; assert(child && child.finishAt > w.now);
    const job = { at: child.finishAt, order: ++w.phaseState.order, agentId: 'user', round: 1000, complete: true };
    w.phaseState.queue.push(job); w.phaseState.queue.sort((a, b) => a.at - b.at || a.order - b.order);
    pending = wire(w); assert.deepEqual(wire(core.restore(JSON.parse(JSON.stringify(pending)))), pending); exact(w);
    const completed = compare(pending, draft => { core.step(draft, { maxEvents: 1 }); return { ok: true }; });
    assert.equal(completed.pendingActions.user, undefined);
    const events = completed.events.filter(e => e.kind === 'craft' && e.agentId === 'user'); assert.equal(events.length, 1);
    assert(events[0].fee > 0); assert(events[0].qty > 0); exact(completed);
    pass('Real native paid craft admission/completion and exact pending JSON restart', { fee: events[0].fee,
      quantity: events[0].qty, pendingMilliseconds: child.milliseconds });
  }
  {
    const good = core.restore(pending); core.step(good, { maxEvents: 1 }); const expected = wire(good);
    const w = core.restore(pending), before = wire(w), refs = references(w), original = budget.prepareAdoption;
    let reached = false, domain;
    budget.prepareAdoption = function (target, draft) {
      const made = draft.events.find(e => e.kind === 'craft' && e.agentId === 'user');
      if (made) { reached = true; domain = { fee: made.fee, qty: made.qty,
        wallet: row(draft).wallet, outputQty: row(draft).inventory.get('axe') || 0 }; throw Error('copy-final-binding-after-paid-craft'); }
      return original(target, draft);
    };
    try { assert.throws(() => core.step(w, { maxEvents: 1 }), /Prevalidated pending action failed: transaction-aborted/); }
    finally { budget.prepareAdoption = original; }
    assert(reached); assert(domain.fee > 0 && domain.qty > 0 && domain.outputQty > 0);
    const advanced = structuredClone(before); advanced.now = before.pendingActions.user.finishAt;
    assert.deepEqual(wire(w), advanced); stableRollback(w, refs); exact(w);
    const checkpoint = wire(w), restored = core.restore(JSON.parse(JSON.stringify(checkpoint)));
    assert.deepEqual(wire(restored), checkpoint); core.step(restored, { maxEvents: 1 });
    assert.deepEqual(wire(restored), expected); assert.equal(restored.events.filter(e => e.kind === 'craft').length, 1);
    assert.equal(restored.pendingActions.user, undefined); exact(restored);
    pass('Late paid-craft binding fault retains accepted child/job; JSON single retry equals clean full wire', domain);
  }
  {
    const good = core.restore(start), original = wire(good);
    for (const invalid of [null, undefined, 1, 'saved', { version: 2 }]) assert.throws(() => core.restore(invalid));
    const saved = core.snapshot(good), sentinel = Error('public-saved-getter'), getter = { ...saved };
    let reads = 0; Object.defineProperty(getter, 'book', { enumerable: true, get() { reads++; throw sentinel; } });
    assert.throws(() => core.restore(getter), error => error === sentinel); assert.equal(reads, 1);
    const withFunction = { ...saved, unsupported: () => {} }; assert.throws(() => core.restore(withFunction), /clone|could not be cloned/i);
    const bad = core.restore(start), old = wire(bad); bad.book.stock.copy_probe = [{ c: 100, qty: 2, record: { id: 'copy_bad_instance' } }];
    const corrupt = wire(bad); let invoked = false;
    assert.throws(() => core.restore(core.snapshot(bad)), /instance lot must contain exactly one item/);
    assert.throws(() => core.transaction(bad, () => { invoked = true; return { ok: true }; }), /instance lot must contain exactly one item/);
    assert.equal(invoked, false); assert.deepEqual(wire(bad), corrupt); assert(!old.book.stock.copy_probe);
    const mismatch = core.restore(start); mismatch.budget.manifestHash = '0'.repeat(64); invoked = false;
    assert.throws(() => core.restore(core.snapshot(mismatch)), /snapshot changed policy or source manifest/);
    assert.throws(() => core.transaction(mismatch, () => { invoked = true; return { ok: true }; }), /snapshot changed policy or source manifest/);
    assert.equal(invoked, false); assert.deepEqual(wire(good), original); exact(good);
    pass('Public unsupported inputs remain strict; private draft still runs native instance and manifest validation');
  }
  return { schema: 'roa.privateTransactionBookCopyCheck.v1', status: 'pass', node: process.version,
    groups: results, count: results.length, fixture: prepared.fixture,
    comparison: 'Actual optimized core.transaction versus explicit public core.restore(core.snapshot(w)) in one physical candidate identity; no aliases or forged fingerprints.',
    interpretation: 'Focused isolation/normalization/rollback and finite native action proof. Fixture idle construction is prerequisite setup, not an economic comparison. No measured speedup or equilibrium claim.' };
}
if (require.main === module) console.log(JSON.stringify(run(), null, 2));
module.exports = { run };
