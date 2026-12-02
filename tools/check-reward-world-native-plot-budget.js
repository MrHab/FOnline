#!/usr/bin/env node
'use strict';

// Canonical tools imports. Run only after the native plot budget component and
// its core/activities/adoption glue are installed in the same real workspace.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const core = require('./reward-world-model');
const stations = require('./reward-world-station-plots');
const stationView = require('./reward-world-station-budget-view');
const budget = require('./reward-world-budget');
const activities = require('./reward-world-activities');
const runner = require('./analyze-reward-world');
const plots = require('../src/server/crafting-plots');
const auction = require('../src/server/faction-market');
const { createProgressionAdapter } = require('./reward-world-progression');

const MINUTE = 60000, MICRO = 1000000;
const ACTIVE = new Set(['active', 'active-viability-limited']);
const SUPPLIES = ['ammo9', 'medkit', 'repairKit'];
const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
const hunter = world => world.agents.get('hunter');
const quantity = (world, id) => hunter(world).inventory.get(id) || 0;
function conservation(world) {
  const result = core.conservation(world);
  assert.equal(result.cash.difference, 0); assert.equal(result.items.difference, 0);
  assert.equal(result.runtimeInstances.duplicates, 0);
  for (const actor of world.agents.values()) assert(!actor.inventory.has('silver'));
  return result;
}
function basis(world) {
  const shard = crypto.createHash('sha256').update('hunter').digest('hex').slice(0, 2);
  return world.book.budgetTelemetry.selfProvisionShards[shard].hunter;
}
function knownValue(world, sku) {
  const row = basis(world).goods[JSON.stringify(['bag', sku])];
  return (row?.lots || []).reduce((n, lot) => n + (lot.cashBasisMicros || 0), 0);
}
function snapshots(world) {
  const current = basis(world);
  const lots = id => current.goods[JSON.stringify(['bag', id])]?.lots || [];
  const known = Object.fromEntries(SUPPLIES.map(id => [id,
    lots(id).filter(row => row.cashBasisMicros !== null).reduce((n, row) => n + row.qty, 0)]));
  for (const id of SUPPLIES) assert(known[id] <= quantity(world, id), 'Known evidence cannot exceed physical ownership');
  return { quantity: Object.fromEntries(SUPPLIES.map(id => [id, quantity(world, id)])),
    cost: Object.fromEntries(SUPPLIES.map(id => [id, knownValue(world, id)])),
    known,
    // Native basis omits a SKU whose entire holding is unknown. Absence is
    // unresolved physical ownership, never evidence that the holding is zero.
    unknown: Object.fromEntries(SUPPLIES.map(id => [id, quantity(world, id) - known[id]])),
    eventHead: current.eventHead, consumedEpoch: current.consumedEpoch };
}
function activity(world, input) {
  const outcome = activities.applyHour(world, core, { worldActivities: { hourIndex: world.hour,
    events: [{ hour: world.hour, ...input }] } }).events[0];
  assert(outcome?.ok, outcome?.reason || outcome?.error); conservation(world); return outcome;
}
function list(world, sku, qty) {
  const price = Math.ceil(core.items.get(sku).basePrice * world.options.askMultiplier);
  const result = core.list(world, 'supplier', sku, qty, price);
  assert(result.ok, `${sku}: ${result.reason || result.error}`);
  const order = Object.values(world.auction.orders).findLast(row => row.ownerCharacterId === 'supplier' && row.itemId === sku);
  assert(order); return { id: order.id, price, qty };
}
function buy(world, sku, qty) {
  const result = core.buyAuction(world, 'hunter', sku, qty);
  assert(result.ok, `${sku}: ${result.reason}`); assert.equal(result.qty, qty); return result;
}
function tick(world) { return core.step(world, { activeIds: ['hunter'], maxEvents: 1 }); }
function earliest(world) {
  return world.phaseState?.queue?.slice().sort((a, b) => a.at - b.at || a.order - b.order)[0];
}
function pendingCompletion(world) {
  // Native actor policy creates the actual hunt child. Only chronological
  // native jobs are processed; no clock or monetary head is assigned here.
  for (let jobs = 0; jobs < 10000; jobs++) {
    const next = earliest(world), child = world.pendingActions.hunter;
    if (child?.kind === 'hunt' && next?.complete && next.agentId === 'hunter') return child;
    tick(world);
  }
  assert.fail('No actual pending hunt completion within bounded native jobs');
}
function nextHunt(world) {
  const target = hunter(world).huntHead + 1;
  for (let jobs = 0; jobs < 10000; jobs++) {
    const before = snapshots(world), at = world.now;
    tick(world);
    if (hunter(world).huntHead === target) {
      const result = hunter(world).lastHunt, after = snapshots(world);
      const consumed = Object.fromEntries(SUPPLIES.map(id => [id, before.quantity[id] - after.quantity[id]]));
      assert(consumed.ammo9 > 0); assert(SUPPLIES.every(id => consumed[id] >= 0));
      let knownQty = 0, unknownQty = 0, cashBasisMicros = 0;
      for (const id of SUPPLIES) {
        const known = before.known[id] - after.known[id], unknown = before.unknown[id] - after.unknown[id];
        assert(known >= 0 && unknown >= 0); assert.equal(known + unknown, consumed[id]);
        assert.equal(unknown, Math.min(before.unknown[id], consumed[id]), 'Actual unknown-first FIFO must match physical use');
        const paidCost = before.cost[id] - after.cost[id]; assert(paidCost >= 0);
        if (!known) assert.equal(paidCost, 0);
        knownQty += known; unknownQty += unknown; cashBasisMicros += paidCost;
      }
      const cost = result.budgetPolicy?.cashCostBasis;
      assert(result.budgetPolicy, 'Actual native reward must expose its admission decision');
      // Warming/stale/no-apply decisions return before planActivity constructs
      // cost metadata. Accepted domain use and capture heads are still exact.
      if (ACTIVE.has(result.budgetPolicy.status)) assert(cost, 'An active native proof requires current cost evidence');
      if (cost) {
        assert.equal(cost.usedQty, SUPPLIES.reduce((n, id) => n + consumed[id], 0));
        assert.equal(cost.knownQty, knownQty); assert.equal(cost.unknownQty, unknownQty);
        assert.equal(cost.cashBasisMicros, cashBasisMicros);
      }
      assert.equal(after.eventHead, before.eventHead + 1, 'Same reward must close exactly one actual use episode');
      assert(after.consumedEpoch > before.consumedEpoch);
      assert.equal(basis(world).pending.usedQty, 0, 'Same reward must consume its own use episode once');
      assert.deepEqual(world.book.receipts[result.eventId].budgetPolicy, result.budgetPolicy);
      const event = world.events.findLast(row => row.kind === 'hunt' && row.eventId === result.eventId);
      assert(event); assert.deepEqual(event.budgetPolicy, result.budgetPolicy);
      assert.equal(event.budget, result.budget); assert.equal(result.eventId, `world_hunter_hunt_${target}`);
      assert(world.now >= at); conservation(world);
      return { result, consumed, at: world.now, before, after };
    }
    assert(hunter(world).huntHead < target);
  }
  assert.fail('No completed native hunt within bounded native jobs');
}
function active(result) {
  assert(ACTIVE.has(result.budgetPolicy?.status), JSON.stringify(result.budgetPolicy));
  assert(result.budgetPolicy.cashCostBasis, 'Final active witness must include native cost evidence');
  assert(result.budget <= result.authoredBudget);
}
function noIncomeCredit(result) {
  assert.equal(result.budgetPolicy.incomeAttributionUsed, false, 'Initial cash purchases and supplier gifts cannot become later PvE-funded use');
  assert.equal(result.budgetPolicy.verifiedIncomeCredit, 0);
}

function fixture() {
  const options = { profile: 'established', seed: 17, premiumShare: 0, sourceMode: 'authored',
    resourceLocationIds: ['settlement'], seedProfile: 'none', strategyMode: 'maintained',
    budgetMode: 'native', clockMode: 'native', referenceMode: 'authored', progressionMode: 'native',
    intentMode: 'persistent', stationAccessMode: 'native-plots', plotBudgetMode: 'native',
    budgetMarketHubLocationId: 'settlement', killsPerHour: 10 };
  const world = core.createWorld({ ...options, agents: [
    { id: 'hunter', role: 'hunter', tier: 1, professionTier: 1, species: 'dustling', mode: 'peaceful',
      wallet: 100000, premium: false, inventory: [{ id: 'pistol', qty: 1 }] },
    { id: 'landlord', role: 'producer', tier: 1, professionTier: 1, wallet: 100000, premium: false,
      inventory: [{ id: 'metalBar', qty: 5 }, { id: 'chemicals', qty: 6 }] },
    { id: 'supplier', role: 'producer', tier: 1, professionTier: 1, wallet: 100000, premium: false,
      inventory: [{ id: 'ore', qty: 200 }, { id: 'wood', qty: 200 }, { id: 'medkit', qty: 20 },
        { id: 'repairKit', qty: 20 }, { id: 'ammo9', qty: 100 }] }
  ] });
  assert(budget.coverage(world).complete, JSON.stringify(budget.coverage(world)));
  const lot = stations.budgetLocation(world, 'settlement').cityPlan.plots.find(row => row.open);
  assert(lot); const plotId = plots.plotIdFor('settlement', lot.id);
  const openingWallet = world.agents.get('landlord').wallet;
  activity(world, { id: 'budget_paid_bid', kind: 'plotBid', agentId: 'landlord', locationId: 'settlement',
    objectId: lot.id, amount: core.economy.plots.minBid });
  assert.equal(world.agents.get('landlord').wallet, openingWallet - core.economy.plots.minBid);
  for (let hour = 0; hour < core.economy.plots.auctionHours; hour++) core.step(world, { activeIds: [] });
  activities.applyHour(world, core, { worldActivities: { hourIndex: world.hour, events: [] } });
  assert(plots.leaseActive(world.activities.plots.plots[plotId], world.now));
  activity(world, { id: 'budget_paid_build', kind: 'plotBuild', agentId: 'landlord', plotId, station: 'ammo_bench' });
  const object = stations.stationObjects(world, 'settlement').find(row => row.interactive?.plotId === lot.id && row.model === 'craftStationAmmo');
  assert(object); const ref = { locationId: 'settlement', objectId: object.id, plotId };
  hunter(world).stationRefs = { ammo_bench: { ...ref } };
  world.agents.get('landlord').stationRefs = { ammo_bench: { ...ref } };

  const recipe = core.recipes.get('ammo9'), route = core.runtime.route('dustling', 1, 'peaceful', 'pistol');
  const output = core.runtime.outputQty(recipe, hunter(world).profile);
  // Round up whole REAL batches to >=12 kills and an exact shot multiple, so
  // known stock ends through hunting, never by resetting or discarding basis.
  let batches = Math.ceil(12 * route.shotsPerKill / output);
  while (output * batches % route.shotsPerKill) batches++;
  const craftedQty = output * batches, hunts = craftedQty / route.shotsPerKill;
  assert(hunts >= 12); assert(craftedQty <= core.items.get('ammo9').stackLimit);
  const paid = {};
  for (const [id, n] of Object.entries(recipe.inputs)) {
    assert.notEqual(id, 'silver', 'This witness uses the real nonmonetary ammo recipe');
    list(world, id, n * batches); paid[id] = buy(world, id, n * batches);
  }
  for (const [id, n] of [['medkit', 10], ['repairKit', 10]]) { list(world, id, n); buy(world, id, n); }
  const wallet = hunter(world).wallet, bag = new Map(hunter(world).inventory), beforeXp = structuredClone(hunter(world).professionXp);
  const quote = core.resolveStation(world, 'hunter', 'ammo9').quote; assert.equal(quote.payee, 'landlord');
  // An explicitly reserved player issues a native craft command. The accepted
  // pending child determines the completion job; all background jobs remain.
  core.step(world, { activeIds: ['hunter'], reservedIds: ['hunter'], maxEvents: 0 });
  const admitted = core.craft(world, 'hunter', 'ammo9', { batches }); assert(admitted.pending, admitted.reason || admitted.error);
  assert.equal(hunter(world).wallet, wallet); assert.equal(quantity(world, 'ammo9'), 0);
  const pending = world.pendingActions.hunter;
  world.phaseState.queue.push({ at: pending.finishAt, order: ++world.phaseState.order, agentId: 'hunter',
    round: world.options.maxActionsPerHour, complete: true });
  world.phaseState.queue.sort((a, b) => a.at - b.at || a.order - b.order);
  const savedPending = wire(world), restoredPending = core.restore(savedPending);
  assert.deepEqual(wire(restoredPending), savedPending);
  core.step(world); core.step(restoredPending); assert.deepEqual(wire(restoredPending), wire(world));
  assert.equal(quantity(world, 'ammo9'), craftedQty); assert.equal(hunter(world).wallet, wallet - quote.fee * batches);
  // The authoritative result retains returns; use actual bag deltas instead
  // of relying on diagnostic event retention for the paid basis proof.
  let consumedCost = 0;
  for (const [id, payment] of Object.entries(paid)) consumedCost += ((bag.get(id) || 0) - (hunter(world).inventory.get(id) || 0)) * (payment.paid / payment.qty);
  assert.equal(knownValue(world, 'ammo9'), (consumedCost + quote.fee * batches) * MICRO);
  const progression = createProgressionAdapter({ tierConfig: core.catalogs.config, items: core.catalogs.itemCatalog.items,
    recipes: core.catalogs.recipeCatalog.recipes, harvestXp: core.runtime.harvestXp });
  const xp = progression.craft({ professionXp: beforeXp, recipeId: recipe.id,
    requirementsByBatch: Array.from({ length: batches }, () => recipe.inputs) });
  assert.deepEqual(hunter(world).professionXp, xp.nextProfessionXp);
  assert.equal(world.events.filter(row => row.kind === 'craft').length, 1);
  assert(budget.coverage(world).complete, JSON.stringify(budget.coverage(world))); conservation(world);
  craftBindFault(savedPending, craftedQty);
  return { world, recipe, route, batches, craftedQty, hunts, ref };
}

function craftBindFault(prepared, craftedQty) {
  const world = core.restore(prepared);
  for (let jobs = 0; jobs < 10000; jobs++) {
    const next = earliest(world);
    if (next?.complete && next.agentId === 'hunter' && world.pendingActions.hunter?.kind === 'craft') break;
    assert(jobs < 9999, 'No accepted craft completion job'); tick(world);
  }
  const pending = world.pendingActions.hunter, before = wire(world), expected = core.restore(before);
  tick(expected); assert.equal(quantity(expected, 'ammo9'), craftedQty);
  assert.equal(expected.pendingActions.hunter, undefined);
  const refs = { book: world.book, budget: world.budget, activities: world.activities, actor: hunter(world),
    phase: world.phaseState, queue: world.phaseState.queue, pending: world.pendingActions,
    child: world.pendingActions.hunter, completion: earliest(world) };
  const original = stationView.createAdapter, oldWallet = hunter(world).wallet;
  const expectedWallet = hunter(expected).wallet, expectedPayout = expected.activities.plots.payouts.landlord;
  assert(expectedWallet < oldWallet, 'This is an actually paid foreign-station craft');
  let observed = false;
  stationView.createAdapter = options => {
    const current = original(options);
    return { ...current, validateOptions(draft) {
      if (draft !== world && draft.agents?.get('hunter')?.inventory.get('ammo9') === craftedQty) {
        observed = true;
        assert.equal(hunter(draft).wallet, expectedWallet, 'Fault must occur after the actual staged fee');
        assert.equal(draft.activities.plots.payouts.landlord, expectedPayout);
        throw new Error('native-plot-paid-craft-precommit-binding-fault');
      }
      return current.validateOptions(draft);
    } };
  };
  try { assert.throws(() => tick(world), /native-plot-paid-craft-precommit-binding-fault|Prevalidated pending action failed: transaction-aborted/); }
  finally { stationView.createAdapter = original; }
  assert(observed, 'Paid craft must reach the advanced-output precommit binding');
  const unchanged = structuredClone(before); unchanged.now = pending.finishAt; assert.deepEqual(wire(world), unchanged);
  assert.equal(world.book, refs.book); assert.equal(world.budget, refs.budget); assert.equal(world.activities, refs.activities);
  assert.equal(hunter(world), refs.actor); assert.equal(world.phaseState, refs.phase); assert.equal(world.phaseState.queue, refs.queue);
  assert.equal(world.pendingActions, refs.pending); assert.equal(world.pendingActions.hunter, refs.child); assert.equal(earliest(world), refs.completion);
  const saved = wire(world), retry = core.restore(saved); assert.deepEqual(wire(retry), saved);
  tick(retry); assert.deepEqual(wire(retry), wire(expected), 'Single real craft retry must match fault-free fee/output/RNG/XP/heads');
  assert.equal(retry.events.filter(row => row.kind === 'craft').length, 1); conservation(retry);
}

function unknownBranch(known) {
  const world = core.restore(wire(known.world)); assert.equal(quantity(world, 'ammo9'), 0);
  const transferred = core.transferItems(world, 'supplier', 'hunter', [{ id: 'ammo9', qty: known.route.shotsPerKill }]);
  assert(transferred.ok, transferred.reason); assert.equal(knownValue(world, 'ammo9'), 0);
  assert.equal(basis(world).goods[JSON.stringify(['bag', 'ammo9'])], undefined, 'A wholly unknown native holding has no known basis row');
  assert.equal(snapshots(world).unknown.ammo9, known.route.shotsPerKill);
  const orders = { ammo9: list(world, 'ammo9', known.route.shotsPerKill + 1) };
  const makerBatches = Math.ceil(known.route.shotsPerKill / core.runtime.outputQty(known.recipe, hunter(world).profile));
  for (const [id, n] of Object.entries(known.recipe.inputs)) orders[id] = list(world, id, n * makerBatches);
  assert(budget.coverage(world).complete); conservation(world); return { world, orders };
}
function cancel(world, orderId) {
  // External supplier withdraws its actual ask. Native cancellation preserves
  // that owner's goods on its native shelf; no fake quote deletion or grant.
  const result = core.transaction(world, draft => auction.cancelOrder(draft.auction, orderId, 'supplier', draft.now));
  assert(result.ok, result.reason || result.error); conservation(world);
}

function finalBindFault(prepared) {
  const world = core.restore(prepared); const pending = pendingCompletion(world), before = wire(world);
  const target = hunter(world).huntHead + 1, expected = core.restore(before);
  nextHunt(expected);
  const refs = { book: world.book, budget: world.budget, activities: world.activities, actor: hunter(world),
    phase: world.phaseState, queue: world.phaseState.queue, pending: world.pendingActions,
    child: world.pendingActions.hunter, completion: earliest(world) };
  const original = stationView.createAdapter; let observed = false;
  stationView.createAdapter = options => {
    const current = original(options);
    return { ...current, validateOptions(draft) {
      if (draft !== world && draft.agents?.get('hunter')?.huntHead === target) {
        observed = true; throw new Error('native-plot-final-precommit-binding-fault');
      }
      return current.validateOptions(draft);
    } };
  };
  try { assert.throws(() => tick(world), /native-plot-final-precommit-binding-fault/); }
  finally { stationView.createAdapter = original; }
  assert(observed, 'Fault must reach the actual advanced personal draft before canonical adoption');
  const unchanged = structuredClone(before); unchanged.now = pending.finishAt; assert.deepEqual(wire(world), unchanged);
  assert.equal(world.book, refs.book); assert.equal(world.budget, refs.budget); assert.equal(world.activities, refs.activities);
  assert.equal(hunter(world), refs.actor); assert.equal(world.phaseState, refs.phase); assert.equal(world.phaseState.queue, refs.queue);
  assert.equal(world.pendingActions, refs.pending); assert.equal(world.pendingActions.hunter, refs.child); assert.equal(earliest(world), refs.completion);
  const retry = core.restore(wire(world)); nextHunt(retry); assert.deepEqual(wire(retry), wire(expected)); conservation(retry);
}

function run() {
  const beforeHashes = runner.sourceHashes({ nativePlots: true }), known = fixture(), config = structuredClone(known.world.config), completions = [];
  for (let n = 0; n < known.hunts; n++) {
    const completed = nextHunt(known.world); completions.push(completed);
    if (ACTIVE.has(completed.result.budgetPolicy.status)) active(completed.result);
    const cost = completed.result.budgetPolicy.cashCostBasis;
    if (cost) { assert.equal(cost.unknownQty, 0); assert.equal(cost.externalQuoteQty, 0); }
    assert.equal(completed.before.unknown.ammo9, 0); assert.equal(completed.after.unknown.ammo9, 0);
    assert.equal(completed.consumed.ammo9, known.route.shotsPerKill);
  }
  assert(completions.length >= 12); assert(completions.at(-1).at - completions[0].at >= 60 * MINUTE);
  assert(completions.slice(1).every((row, i) => row.at - completions[i].at <= 30 * MINUTE));
  assert.equal(quantity(known.world, 'ammo9'), 0); active(completions.at(-1).result);
  assert.equal(completions.at(-1).result.budgetPolicy.cashCostBasis.unknownQty, 0);
  assert.equal(completions.at(-1).result.budgetPolicy.cashCostBasis.externalQuoteQty, 0);
  noIncomeCredit(completions.at(-1).result);
  // Activation is the integration gate. A discount additionally depends on
  // actual positive excess, native cadence and viability floors; cheap inputs
  // alone cannot require one. Report a measured zero cut without retuning.
  assert(known.world.clock.monetarySamples >= 60); assert(budget.coverage(known.world).complete);
  assert.equal(budget.coverage(known.world).fullServerCoverage, false);

  const unknown = unknownBranch(known), ready = wire(unknown.world), positive = nextHunt(unknown.world);
  active(positive.result); assert.equal(positive.result.budgetPolicy.cashCostBasis.unknownQty, known.route.shotsPerKill);
  noIncomeCredit(positive.result);
  assert.equal(positive.result.budgetPolicy.cashCostBasis.externalQuoteQty, known.route.shotsPerKill);
  assert(!positive.result.budgetPolicy.unresolvedItems?.length);
  assert.deepEqual(unknown.world.config, config);

  for (const missing of ['station', 'ore', 'ammo9']) {
    const world = core.restore(ready);
    if (missing === 'station') activity(world, { id: 'budget_actual_demolish', kind: 'plotDemolish', agentId: 'landlord', plotId: known.ref.plotId });
    else cancel(world, unknown.orders[missing].id);
    const completed = nextHunt(world);
    assert.equal(completed.result.budgetPolicy.status, 'authored-fallback');
    assert.equal(completed.result.budgetPolicy.reason, 'supply-quote-unconfirmed');
    assert(completed.result.budgetPolicy.unresolvedItems?.some(row => row.id === 'ammo9'));
    assert.equal(completed.result.budget, completed.result.authoredBudget); conservation(world);
  }

  const restored = core.restore(ready); assert.deepEqual(wire(restored), ready);
  const replayedNext = nextHunt(restored); assert.deepEqual(replayedNext.result, positive.result);
  assert.deepEqual(wire(restored), wire(unknown.world));
  const accepted = wire(restored), replay = core.hunt(restored, 'hunter', { eventId: replayedNext.result.eventId });
  assert(replay.replay); assert.deepEqual(wire(restored), accepted);
  const token = budget.beginOperation(restored, hunter(restored), { operationId: 'unaccepted-json-proof-probe' });
  assert.throws(() => budget.commitOperation(restored, JSON.parse(JSON.stringify(token)), { ok: true }), /Untrusted|capability/);
  assert.deepEqual(wire(restored), accepted, 'A serialized private token cannot mint accepted payment/use');
  finalBindFault(ready);

  assert.deepEqual(runner.sourceHashes({ nativePlots: true }), beforeHashes);
  const knownResults = completions.map(row => row.result);
  const emittedCosts = knownResults.flatMap(row => row.budgetPolicy.cashCostBasis
    ? [row.budgetPolicy.cashCostBasis.cashBasisMicros] : []);
  const emittedFloors = knownResults.flatMap(row => Number.isSafeInteger(row.budgetPolicy.routeFloorBudget)
    ? [row.budgetPolicy.routeFloorBudget] : []);
  const statusCounts = new Map();
  for (const row of knownResults) statusCounts.set(row.budgetPolicy.status, (statusCounts.get(row.budgetPolicy.status) || 0) + 1);
  const range = rows => ({ count: rows.length, missing: completions.length - rows.length,
    min: rows.length ? Math.min(...rows) : null, max: rows.length ? Math.max(...rows) : null });
  const finalKnown = knownResults.at(-1);
  const summary = { status: 'pass', knownHunts: completions.length,
    knownSpanMinutes: (completions.at(-1).at - completions[0].at) / MINUTE,
    knownActiveCount: knownResults.filter(row => ACTIVE.has(row.budgetPolicy.status)).length,
    knownCutCount: knownResults.filter(row => row.budget < row.authoredBudget).length,
    knownStatusCounts: Object.fromEntries(statusCounts),
    knownBudgetTotalsIncludingWarmup: { authoredBudget: knownResults.reduce((n, row) => n + row.authoredBudget, 0),
      actualBudget: knownResults.reduce((n, row) => n + row.budget, 0) },
    emittedCashCostBasisMicros: { ...range(emittedCosts),
      scope: 'Actual accepted used-goods paid basis as emitted; excludes service charges and accrued wear; missing is not zero' },
    emittedRouteFloorBudget: { ...range(emittedFloors), scope: 'Native viability budget floor, not an additional cost or debit' },
    knownFinalDecision: { factorBps: known.world.budget.lastDecision?.factorBps,
      money: structuredClone(known.world.budget.lastDecision?.money) },
    finalKnown: { budget: finalKnown.budget, authoredBudget: finalKnown.authoredBudget,
      factorBps: finalKnown.budgetPolicy.factorBps, routeFloorBudget: finalKnown.budgetPolicy.routeFloorBudget,
      monotoneMinimumBudget: finalKnown.budgetPolicy.monotoneMinimumBudget,
      cashCostBasisMicros: finalKnown.budgetPolicy.cashCostBasis.cashBasisMicros },
    finalUnknown: { budget: positive.result.budget, authoredBudget: positive.result.authoredBudget,
      factorBps: positive.result.budgetPolicy.factorBps, routeFloorBudget: positive.result.budgetPolicy.routeFloorBudget,
      monotoneMinimumBudget: positive.result.budgetPolicy.monotoneMinimumBudget,
      cashCostBasisMicros: positive.result.budgetPolicy.cashCostBasis.cashBasisMicros },
    knownStatus: completions.at(-1).result.budgetPolicy.status, unknownStatus: positive.result.budgetPolicy.status,
    unknownQty: positive.result.budgetPolicy.cashCostBasis.unknownQty,
    sourceChanged: [], cashItemGaps: 0, fullServerCoverage: false,
    interpretation: 'Bounded native integration proof measurements, including warmup; not equilibrium or market stability' };
  console.log(JSON.stringify(summary)); return summary;
}

if (require.main === module) run();
module.exports = { run, fixture, nextHunt, pendingCompletion, unknownBranch, craftBindFault, finalBindFault };
