#!/usr/bin/env node
'use strict';
// Actual funded native vertical; observation never performs another cash/item
// mutation. Default imports work from a clean checkout after integration.
const assert = require('node:assert/strict'), fs = require('node:fs'), path = require('node:path');
const Module = require('node:module'), crypto = require('node:crypto');
const ROOT = path.resolve(__dirname, '..'), copy = value => structuredClone(value);
const hash = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
function loadObserver(candidate) {
  if (!candidate) return require('./reward-world-intent-observation');
  const filename = path.join(ROOT, 'tools/reward-world-intent-observation.js'), mod = new Module(filename, module);
  mod.filename = filename; mod.paths = Module._nodeModulePaths(path.dirname(filename));
  mod._compile(fs.readFileSync(candidate, 'utf8'), filename); return mod.exports;
}
function run({ core, fixture, runToFirstDelivery, observer = loadObserver() }) {
  const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
  const cases = [], record = (name, operation) => { operation(); cases.push(name); };
  let world = fixture();
  assert(world.agents instanceof Map); assert.equal(world.hour, 0); assert(!world.phaseState);
  const opening = core.conservation(world), openingProcurement = world.book.metrics.procurementIssued;
  const initialState = observer.begin(world);
  const actual = runToFirstDelivery(world); world = actual?.world || actual || world;
  if (world.phaseState) {
    assert.equal(Object.keys(world.pendingActions).length, 0, 'First delivery must finish its actual paid child');
    world.phaseState.queue = world.phaseState.queue.filter(job => job.economyClock);
    core.step(world);
  }
  assert.equal(world.hour, 1, 'New focused fixture must expose the first completed hour');
  const accepted = wire(world), delivery = world.events.find(row => row.kind === 'trade' && row.intentId);
  assert(delivery, 'Missing actual native P2P intent settlement');
  const start = world.events.find(row => row.kind === 'production-intent' && row.action === 'started' && row.intentId === delivery.intentId);
  assert(start); assert.equal(start.bidKind, 'auction-buy'); assert.equal(start.bidId, delivery.bidId);
  const seller = world.agents.get(delivery.sellerId), nativeGoal = seller.productionIntents.lastClosed;
  assert.equal(nativeGoal.id, delivery.intentId); assert.equal(nativeGoal.status, 'completed');
  let observed, summary;
  record('actual funded native trade is one player delivery, never procurement or another burn', () => {
    observed = copy(initialState); const before = wire(world), money = core.conservation(world);
    observer.observe(world, observed); summary = observer.summarize(world, observed);
    assert.equal(summary.eventsComplete, true); assert.equal(summary.totals.started, 1);
    assert.equal(summary.totals.completed, 1); assert.equal(summary.totals.cancelled, 0);
    assert.equal(summary.totals.deliveryUnits, delivery.qty); assert.equal(summary.totals.actualProceeds, delivery.proceeds);
    assert.equal(summary.totals.grossSpent, nativeGoal.spent);
    assert.deepEqual(summary.totals.byDeliverySource['auction-buy'], { events: 1, units: delivery.qty,
      actualProceeds: delivery.proceeds, completedGoals: 1 });
    assert.deepEqual(summary.totals.byDeliverySource.procurement, { events: 0, units: 0, actualProceeds: 0, completedGoals: 0 });
    assert.equal(summary.byGroup[`${seller.role}:T${seller.tier}:${seller.premium ? 'premium' : 'ordinary'}`]
      .byDeliverySource['auction-buy'].actualProceeds, delivery.proceeds);
    assert.equal(summary.pendingAtWindowEnd.goals, 0); assert.equal(summary.productionProfitMeasured, false);
    assert.equal(summary.monetaryMutations, false); assert.deepEqual(wire(world), before);
    assert.deepEqual(core.conservation(world), money); assert.equal(money.cash.difference, 0); assert.equal(money.items.difference, 0);
    assert.equal(world.book.metrics.procurementIssued, openingProcurement);
    assert.equal(world.events.filter(row => row.kind === 'procurement' && row.intentId === delivery.intentId).length, 0);
  });
  record('JSON world/observer restart retains exact source counts and bounded owner state', () => {
    const restored = core.restore(accepted), state = JSON.parse(JSON.stringify(observed));
    assert.deepEqual(observer.summarize(restored, state), summary);
    assert.deepEqual(wire(restored), accepted);
    assert.equal(Object.keys(state.owners).length, world.agents.size);
    assert(Object.values(state.owners).filter(row => row?.active).length <= world.agents.size);
    assert.deepEqual(Object.keys(summary.totals.byDeliverySource).sort(), ['auction-buy', 'procurement']);
    assert.equal(summary.totals.completionTime.histogram.length, 9);
  });
  for (const [name, mutate, expected] of [
    ['wrong native bid', w => { w.events.find(e => e.kind === 'trade' && e.intentId).bidId += '_other'; }, 'auction-delivery-unconfirmed'],
    ['wrong native proceeds', w => { w.events.find(e => e.kind === 'trade' && e.intentId).proceeds++; }, 'auction-delivery-payment-differs'],
    ['wrong buyer account', w => { w.events.find(e => e.kind === 'trade' && e.intentId).buyerAccountId += '_other'; }, 'auction-delivery-unconfirmed'],
    ['P2P recast as procurement', w => { const e = w.events.find(e => e.kind === 'trade' && e.intentId);
      Object.assign(e, { kind: 'procurement', source: 'reward-market', paid: e.proceeds }); }, 'native-delivery-unconfirmed'],
    ['missing exact fill', w => { w.events = w.events.filter(e => !(e.kind === 'trade' && e.intentId)); }, 'owner-counter-or-observation-head-differs'],
    ['duplicate exact fill', w => { w.events.push(copy(w.events.find(e => e.kind === 'trade' && e.intentId))); }, 'duplicate-or-unconfirmed-event-sequence'],
    ['dropped events', w => { w.eventsDropped++; }, 'events-dropped'],
    ['wrong start market', w => { w.events.find(e => e.kind === 'production-intent' && e.action === 'started').bidKind = 'procurement'; }, 'native-delivery-unconfirmed']
  ]) record(`${name} disables all complete outcome totals`, () => {
    const altered = core.restore(accepted), state = copy(initialState); mutate(altered); const before = wire(altered);
    observer.observe(altered, state); const result = observer.summarize(altered, state);
    assert.equal(result.eventsComplete, false); assert.equal(result.totals, null); assert.equal(result.byGroup, null);
    assert.equal(result.pendingAtWindowEnd, null); assert(result.diagnostics[expected], JSON.stringify(result.diagnostics));
    assert.deepEqual(wire(altered), before, 'Even a malformed stream must not mutate native custody or counters');
  });
  record('prior serialized observer schema is rejected rather than invented source coverage', () => {
    const old = copy(initialState); old.version = 1;
    assert.throws(() => observer.observe(world, old), /Unsupported intent observation state/);
  });
  return { ok: true, cases, observerVersion: summary.version,
    actual: { intentId: delivery.intentId, nativeBidId: delivery.bidId, qty: delivery.qty, gross: delivery.qty * delivery.unitPrice,
      tax: delivery.tax, sellerProceeds: delivery.proceeds, goalCashSpent: nativeGoal.spent,
      sourceCounts: summary.totals.byDeliverySource, openingCash: opening.cash.opening,
      finalCash: core.conservation(world).cash },
    limitations: ['Explicit opening materials/access in a focused vertical fixture; no recurring supply/profit/equilibrium claim.',
      'Observers are metadata only; native tax, funding, delivery, ownership and cost heads remain authoritative.'] };
}
if (require.main === module) {
  const loader = process.argv.find(v => v.startsWith('--loader='))?.slice(9);
  const vertical = process.argv.find(v => v.startsWith('--fixtures='))?.slice(11);
  const observed = process.argv.find(v => v.startsWith('--observer='))?.slice(11);
  const output = process.argv.find(v => v.startsWith('--out='))?.slice(6);
  const core = loader ? require(path.resolve(ROOT, loader)).core : require('./reward-world-model');
  const fixtureModule = vertical ? require(path.resolve(ROOT, vertical)) : require('./check-reward-world-player-demand');
  const fixtures = fixtureModule.createHarness ? fixtureModule.createHarness(core) : fixtureModule;
  const result = run({ core, fixture: fixtures.fixture, runToFirstDelivery: fixtures.runToFirstDelivery,
    observer: loadObserver(observed ? path.resolve(ROOT, observed) : null) });
  result.checkedAt = new Date().toISOString();
  result.sourceHashes = Object.fromEntries([__filename, path.join(ROOT, 'tools/reward-world-model.js'),
    path.join(ROOT, 'tools/reward-world-intent-observation.js'),
    ...(loader ? [path.resolve(ROOT, loader)] : []),
    ...(observed ? [path.resolve(ROOT, observed)] : []),
    [vertical ? path.resolve(ROOT, vertical) : path.join(ROOT, 'tools/check-reward-world-player-demand.js')]].flat()
    .map(file => [path.relative(ROOT, file).replaceAll('\\', '/'), hash(fs.readFileSync(file))]));
  if (output) fs.writeFileSync(path.resolve(ROOT, output), JSON.stringify(result, null, 2) + '\n');
  console.log(JSON.stringify(result));
}
module.exports = { run, loadObserver };
