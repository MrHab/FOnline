'use strict';

// Canonical imports; the scratch loader may compile these same bytes under
// their eventual tools paths. No production data/saves or legacy suites run.
const assert = require('node:assert/strict');
const investmentModule = require('./reward-world-station-investment');
const factory = investmentModule.createAdapter;
let investment;
investmentModule.createAdapter = options => (investment = factory(options));
const core = require('./reward-world-model');
const stations = require('./reward-world-station-plots');
const activities = require('./reward-world-activities');
const stationView = require('./reward-world-station-budget-view');
const plots = require('../src/server/crafting-plots');
const { createProgressionAdapter } = require('./reward-world-progression');
const HOUR = core.HOUR, POLL = 60000;
const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
const founder = world => world.agents.get('founder');
const quantity = (world, sku) => founder(world).inventory.get(sku) || 0;
const adapter = () => { assert(investment, 'Core must initialize the actual investment adapter'); return investment; };
function exact(world) {
  const result = core.conservation(world);
  assert.equal(result.cash.difference, 0); assert.equal(result.items.difference, 0);
  assert.equal(result.runtimeInstances.duplicates, 0); return result;
}
function fixture({ listSeed = true, cap = 1000, resources = true, mode = 'bootstrap-t1', shared = false } = {}) {
  const world = core.createWorld({ sourceMode: 'authored', strategyMode: 'maintained', progressionMode: 'native',
    intentMode: 'persistent', clockMode: 'native', budgetMode: 'native', stationAccessMode: 'native-plots',
    plotBudgetMode: 'native', budgetMarketHubLocationId: 'settlement', seedProfile: 'none', premiumShare: 0,
    resourceLocationIds: resources ? ['settlement'] : [], seed: 17,
    ...(mode === null ? {} : { investmentMode: mode }),
    ...(mode === 'bootstrap-t1' ? { investmentFounderId: 'founder', investmentCityLocationId: 'settlement',
      investmentMaxOwnCash: cap, investmentPollMs: POLL,
      ...(shared ? { investmentShareStationRefs: true, investmentActorsSameCity: true } : {}) } : {}),
    agents: [
      { id: 'founder', role: 'producer', tier: 1, professionTier: 1, wallet: 1000, premium: false,
        inventory: [{ id: 'pickaxe', qty: 1 }, { id: 'axe', qty: 1 }] },
      { id: 'supplier', role: 'producer', tier: 1, professionTier: 1, wallet: 1000, premium: false,
        inventory: [{ id: 'metalBar', qty: 5 }, { id: 'chemicals', qty: 16 }, { id: 'medicine', qty: 4 }] }
    ] });
  if (resources) {
    assert(world.resources.some(row => row.itemId === 'wood'), 'Use a real native wood node; never synthesize fixture nodes');
    assert(world.resources.some(row => row.itemId === 'ore'), 'Use a real native ore node');
  }
  if (listSeed) offerSeed(world);
  exact(world); return world;
}
function offerSeed(world) {
  for (const [sku, qty] of Object.entries({ metalBar: 5, chemicals: 16, medicine: 4 })) {
    const price = Math.ceil(core.items.get(sku).basePrice * 1.15);
    const accepted = core.list(world, 'supplier', sku, qty, price); assert(accepted.ok, accepted.reason || accepted.error);
  }
}
function job(world) { return core.step(world, world.phaseState ? { maxEvents: 1 } : { activeIds: ['founder'], maxEvents: 1 }); }
function until(world, predicate, bound = 20000) {
  for (let n = 0; n < bound; n++) { if (predicate(world)) return world; job(world); }
  assert.fail(`Bounded native jobs did not reach target: ${JSON.stringify(adapter().summary(world))}`);
}
function closePhase(world) { if (world.phaseState) core.step(world); }
function actualActivity(world, event) {
  const result = activities.applyHour(world, core, { worldActivities: { hourIndex: world.hour,
    events: [{ hour: world.hour, ...event }] } }).events[0];
  assert(result.ok, result.reason || result.error); exact(world); return result;
}
function pass(groups, name, details = {}) { groups.push({ name, ...details }); console.log(`PASS ${groups.length}: ${name}`); }
function run() {
  const groups = [];
  // No source loader/baseline is needed to prove the inactive branch's actual
  // state contract. Explicit none differs only by that declared input option.
  {
    const absent = fixture({ mode: null, listSeed: false, resources: false });
    const none = fixture({ mode: 'none', listSeed: false, resources: false });
    const a = wire(absent), n = wire(none); delete n.options.investmentMode;
    assert.deepEqual(n, a); assert.equal(absent.investment, undefined);
    assert.deepEqual(wire(core.restore(a)), a); assert.equal(core.restore(a).investment, undefined);
    pass(groups, 'absent/none retains existing snapshot and pure restart');
  }
  {
    const world = fixture({ listSeed: false, resources: false }), start = wire(world), id = world.investment.id;
    until(world, w => w.investment.status === 'blocked');
    assert.match(world.investment.reason, /missing-offer:metalBar/); assert.equal(quantity(world, 'metalBar'), 0);
    assert.equal(world.investment.grossDebited, 0); assert.equal(founder(world).workedMs, 0);
    const head = world.investment.actionHead, before = wire(world), phase = world.phaseState;
    const result = adapter().act(world, 'founder'); assert(result.calendarWait); assert.equal(result.retryAt, world.investment.nextRetryAt);
    assert.deepEqual(wire(world), before); assert.equal(world.phaseState, phase);
    offerSeed(world);
    until(world, w => w.investment.purchases.medicine.qty === 4);
    assert.equal(world.investment.id, id); assert(world.investment.actionHead > head);
    assert.equal(world.investment.grossDebited, 421); assert.equal(founder(world).wallet, 579);
    assert.equal(world.openingMarks, start.openingMarks); assert.equal(founder(world).workedMs, 0);
    assert.deepEqual(wire(core.restore(wire(world))), wire(world)); exact(world);
    pass(groups, 'temporary missing offers resume same funded project after real native arrival', { actualSeedPayments: 421 });
  }
  {
    const world = fixture({ cap: 60, resources: false });
    until(world, w => w.investment.status === 'blocked' || w.investment.status === 'failed');
    assert.equal(quantity(world, 'metalBar'), 4); assert.equal(world.investment.grossDebited, 52);
    assert.equal(founder(world).wallet, 948); assert(world.investment.grossDebited <= world.investment.maxOwnCash);
    const s = wire(world), ref = founder(world);
    assert.equal(core.list(world, 'founder', 'metalBar', 1, 13).reason, 'investment-material-reserved');
    assert.deepEqual(wire(world), s); assert.equal(founder(world), ref);
    assert.equal(core.consumeItems(world, 'founder', [{ id: 'metalBar', qty: 1 }], 'unrelated').reason, 'investment-material-reserved');
    assert.deepEqual(wire(world), s); exact(world);
    pass(groups, 'actual partial purchase obeys gross cap and protects sale plus consumption');
  }
  {
    const full = fixture({ resources: false }), capped = core.restore(wire(full));
    capped.options.maxEventsPerHour = 1;
    until(full, w => w.investment.purchases.medicine.qty === 4);
    until(capped, w => w.investment.purchases.medicine.qty === 4);
    assert(capped.eventsDropped > 0);
    const physical = world => {
      const value = wire(world); delete value.options.maxEventsPerHour;
      value.events = []; value.eventsDropped = 0;
      if (value.lastPhase) value.lastPhase.eventsDropped = 0;
      return value;
    };
    assert.deepEqual(physical(capped), physical(full)); exact(capped); exact(full);
    pass(groups, 'diagnostic event retention cannot alter accepted purchases/project/clock/RNG/pending');
  }
  const base = fixture();
  until(base, w => w.pendingActions.founder?.kind === 'gather');
  {
    const before = wire(base), pending = base.pendingActions.founder;
    assert(pending.investment); assert.equal(base.investment.pending.actionId, pending.investment.actionId);
    const saved = core.restore(before); assert.deepEqual(wire(saved), before);
    const id = pending.investment.actionId;
    until(base, w => w.pendingActions.founder?.investment?.actionId !== id);
    until(saved, w => w.pendingActions.founder?.investment?.actionId !== id);
    assert.deepEqual(wire(saved), wire(base)); assert(founder(base).workedMs > 0);
    const malformed = structuredClone(before); malformed.investment.pending = null;
    assert.throws(() => core.restore(malformed), /Stray|pending/);
    const badTag = structuredClone(before); badTag.pendingActions.founder.investment.itemId = 'medicine';
    assert.throws(() => core.restore(badTag), /pending/); exact(base);
    pass(groups, 'native gather admission, exact pending JSON completion and strict saved tag');
  }
  until(base, w => w.investment.targets[0].status === 'bidding');
  closePhase(base);
  const bidState = wire(base), deadline = base.investment.targets[0].bidEndsAt;
  {
    const world = core.restore(bidState), worked = founder(world).workedMs, beforeXp = structuredClone(founder(world).professionXp);
    while (world.now < deadline) core.step(world, { activeIds: [] });
    assert.equal(world.investment.targets[0].status, 'leased'); assert.equal(world.investment.targets[0].builtAt, null);
    assert.equal(founder(world).workedMs, worked); assert.deepEqual(founder(world).professionXp, beforeXp);
    const plot = world.activities.plots.plots[world.investment.targets[0].plotId];
    assert.equal(plot.leaseStartsAt, deadline); assert(!plot.station);
    assert.equal(world.investment.cashBySource['plot-escrow'], 100); assert.equal(world.investment.grossDebited, 521);
    assert.equal(world.activities.plots.metrics.burned, 100);
    assert.equal(founder(world).stationRefs.tool_bench, undefined);
    assert.deepEqual(wire(core.restore(wire(world))), wire(world)); exact(world);
    pass(groups, 'real 24h bid settles exactly offline without labor/build/free reference');

    until(world, w => w.investment.targets[0].status === 'built');
    const target = world.investment.targets[0], ref = founder(world).stationRefs.tool_bench;
    assert(ref); assert.equal(ref.plotId, target.plotId); assert(core.resolveStation(world, 'founder', 'metalBar').ok);
    assert.equal(world.agents.get('supplier').stationRefs.tool_bench, undefined);
    assert(world.activities.receipts[target.buildReceiptId]);
    const currentPlot = world.activities.plots.plots[target.plotId];
    assert(currentPlot.stationRefund.amount > 0); assert.equal(currentPlot.stationCost.wood, 10);
    assert.equal(currentPlot.stationCost.metalBar, 5); assert.equal(world.investment.grossDebited, 521);
    const firstBuilt = wire(world); assert.deepEqual(wire(core.restore(firstBuilt)), firstBuilt);
    assert(core.transaction(world, () => ({ ok: true })).ok); assert.deepEqual(wire(world), firstBuilt);
    until(world, w => w.pendingActions.founder?.kind === 'craft');
    const pending = world.pendingActions.founder, pendingWire = wire(world), xp = structuredClone(founder(world).professionXp);
    assert.equal(pending.args.id, 'metalBar'); assert.equal(quantity(world, 'metalBar'), 0);
    {
      const faulty = core.restore(pendingWire);
      until(faulty, w => {
        const first = w.phaseState.queue.slice().sort((a, b) => a.at - b.at || a.order - b.order)[0];
        return first?.complete && first.agentId === 'founder';
      });
      const before = wire(faulty), refs = { actor: founder(faulty), book: faulty.book, budget: faulty.budget,
        activities: faulty.activities, investment: faulty.investment, pending: faulty.pendingActions,
        child: faulty.pendingActions.founder, phase: faulty.phaseState, queue: faulty.phaseState.queue };
      const clean = core.restore(before); job(clean);
      const original = stationView.createAdapter; let observed = false;
      stationView.createAdapter = options => {
        const actual = original(options);
        return { ...actual, validateOptions(draft) {
          if (draft !== faulty && (draft.agents.get('founder').inventory.get('metalBar') || 0) > 0) {
            observed = true; throw Error('investment-paid-pending-final-binding-fault');
          }
          return actual.validateOptions(draft);
        } };
      };
      try { assert.throws(() => job(faulty), /investment-paid-pending-final-binding-fault|Prevalidated pending action failed/); }
      finally { stationView.createAdapter = original; }
      assert(observed, 'Fault must reach actual staged native refined output');
      const expectedRollback = structuredClone(before); expectedRollback.now = refs.child.finishAt;
      assert.deepEqual(wire(faulty), expectedRollback);
      for (const key of ['book', 'budget', 'activities', 'investment', 'pendingActions'])
        assert.equal(faulty[key], refs[key === 'pendingActions' ? 'pending' : key]);
      assert.equal(founder(faulty), refs.actor); assert.equal(faulty.phaseState, refs.phase);
      assert.equal(faulty.phaseState.queue, refs.queue); assert.equal(faulty.pendingActions.founder, refs.child);
      const retry = core.restore(wire(faulty)); job(retry); assert.deepEqual(wire(retry), wire(clean)); exact(retry);
      pass(groups, 'late final-binding craft fault rolls back project/domain/pending and one JSON retry is exact');
    }
    const restarted = core.restore(pendingWire), childId = pending.investment.actionId;
    const packet = createProgressionAdapter({ tierConfig: core.catalogs.config, items: core.catalogs.itemCatalog.items,
      recipes: core.catalogs.recipeCatalog.recipes, harvestXp: core.runtime.harvestXp }).craft({ professionXp: xp,
      recipeId: core.recipes.get('metalBar').id, requirementsByBatch: Array.from({ length: pending.args.options.batches }, () => core.recipes.get('metalBar').inputs) });
    until(world, w => w.pendingActions.founder?.investment?.actionId !== childId);
    until(restarted, w => w.pendingActions.founder?.investment?.actionId !== childId);
    assert.deepEqual(wire(restarted), wire(world)); assert.deepEqual(founder(world).professionXp, packet.nextProfessionXp);
    assert(quantity(world, 'metalBar') >= 9); assert.equal(world.investment.grossDebited, 521); exact(world);
    pass(groups, 'actual paid tool construction enables real native timed refining with exact XP/restart');

    const malformed = wire(world); malformed.investment.status = 'completed'; malformed.investment.phase = 'complete';
    assert.throws(() => core.restore(malformed), /Incomplete investment/);
    until(world, w => w.investment.targets.slice(1).every(t => t.status === 'bidding'));
    assert.equal(world.investment.grossDebited, 721); assert.equal(world.investment.metrics.bids, 3);
    closePhase(world);
    const secondDeadline = Math.max(...world.investment.targets.slice(1).map(t => t.bidEndsAt));
    while (world.now < secondDeadline) core.step(world, { activeIds: [] });
    assert(world.investment.targets.slice(1).every(t => t.status === 'leased'));
    until(world, w => w.investment.status === 'completed');
    assert.equal(world.investment.metrics.builds, 3); assert.equal(world.investment.grossDebited, 721);
    for (const sku of ['medicine', 'ammo9']) assert(core.resolveStation(world, 'founder', sku).ok);
    assert.deepEqual(wire(core.restore(wire(world))), wire(world)); exact(world);
    pass(groups, 'second real auction round builds chem/ammo once with no extra funding', { grossDebited: 721 });
  }
  // Loss is actual competing player funding, native refund, and native same-time
  // settlement, never synthetic project compensation or cap reset.
  {
    const world = core.restore(bidState), target = world.investment.targets[0], before = world.investment.grossDebited;
    actualActivity(world, { id: 'actual_competing_bid', kind: 'plotBid', agentId: 'supplier', plotId: target.plotId,
      amount: plots.minNextBid(world.activities.plots.plots[target.plotId], world.economy.plots) });
    const result = adapter().onClock(world); assert(result.ok); assert.equal(world.investment.status, 'failed');
    assert.equal(world.investment.reason, 'investment-bid-lost'); assert.equal(world.investment.grossDebited, before);
    assert.equal(founder(world).wallet, 579); assert.equal(founder(world).stationRefs.tool_bench, undefined); exact(world);
    pass(groups, 'real outbid returns only native actual escrow without resetting gross cap');
  }
  console.log(JSON.stringify({ status: 'pass', groups: groups.length, cashItemGaps: 0,
    fullServerCoverage: false, interpretation: 'Bounded explicit builder proof; finite opening supplier basket, not profitability/equilibrium' }));
  return groups;
}
if (require.main === module) run();
module.exports = { run, fixture, offerSeed, until };
