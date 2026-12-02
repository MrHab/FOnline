#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const Module = require('node:module');
const vm = require('node:vm');
const crypto = require('node:crypto');
const observer = require('./reward-world-intent-observation');
const ROOT = path.resolve(__dirname, '..'), hash = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
const argument = process.argv.find(arg => arg.startsWith('--candidates='))?.slice(13);
let manifest, core;
if (argument) {
  manifest = JSON.parse(fs.readFileSync(path.resolve(ROOT, argument)));
  for (const [file, expected] of [[manifest.realFile, manifest.originalSha256], [manifest.candidate, manifest.candidateSha256],
    [manifest.helper, manifest.helperSha256]]) assert.equal(hash(fs.readFileSync(file)), expected, `Changed candidate input: ${file}`);
  const mod = new Module(manifest.realFile, module); mod.filename = manifest.realFile;
  mod.paths = Module._nodeModulePaths(path.dirname(mod.filename));
  const ordinary = Module.createRequire(mod.filename), local = request => request === './reward-world-intents'
    ? require(manifest.helper) : ordinary(request);
  local.resolve = ordinary.resolve; local.cache = require.cache;
  new vm.Script(Module.wrap(fs.readFileSync(manifest.candidate, 'utf8')), { filename: mod.filename })
    .runInThisContext().call(mod.exports, mod.exports, local, mod, mod.filename, path.dirname(mod.filename));
  core = mod.exports;
} else core = require('./reward-world-model');
const reward = require(path.join(manifest?.baseRoot || ROOT, 'src/server/reward-market'));
const wire = value => JSON.parse(JSON.stringify(value)), snapshot = world => wire(core.snapshot(world));
const actor = world => world.agents.get('maker');
const traces = [];
let checks = 0;
function check(name, run) { try { run(); checks++; } catch (error) { error.message = `${name}: ${error.message}`; throw error; } }
function fixture(agent = {}, options = {}) {
  const world = core.createWorld({ sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none',
    intentMode: 'persistent', budgetMode: 'native', progressionMode: 'fixed', maxActionsPerHour: 5,
    agents: [{ id: 'maker', tier: 1, role: 'producer', premium: false, wallet: 1000, inventory: [], ...agent }], ...options });
  assert.equal(world.options.intentMode, 'persistent', 'Apply the model integration or pass --candidates=<manifest>');
  for (const owner of world.agents.values()) owner.timeRemainingMs = core.HOUR;
  return world;
}
function node(world, itemId) {
  const item = core.items.get(itemId), family = core.catalogs.config.families.find(row => row.raw.ids.includes(itemId));
  const definition = core.runtime.resourceDefs[family.resourceType];
  world.resources.push({ id: `intent_observer_${itemId}`, itemId, tier: item.tier, mode: 'peaceful', type: family.resourceType,
    toolId: definition.toolId, locationId: 'focused-intent-node', charges: 100, maxCharges: 100, respawnMs: core.runtime.resourceRespawnMs });
}
function demand(world, itemId) {
  reward.noteDemand(world.book, world.config, itemId, 1, world.now);
  reward.maintenanceProcurement(world.book, world.config, id => core.items.get(id)?.basePrice || 0, world.now);
  const bid = reward.availableOrder(world.book, world.config, itemId, core.items.get(itemId).basePrice);
  assert(bid.qty > 0); return bid;
}
function observeHour(world, state) {
  const beforeWorld = snapshot(world), beforeState = wire(state);
  observer.observe(world, state);
  const result = observer.summarize(world, state);
  assert.deepEqual(snapshot(world), beforeWorld, 'observer mutated native world');
  assert.notDeepEqual(wire(state), beforeState);
  return result;
}

let delivered, deliveredState, deliveredSummary;
check('actual native 1000 owner spends897 and delivers1; metadata is not another burn', () => {
  let world = fixture({ tier: 5, stationTier: 5, professionTier: 5,
    inventory: [{ id: 'pistolT5', qty: 1, condition: 55 }, { id: 'pickaxeT5', qty: 1 },
      { id: 'metalBarT5', qty: 1 }, { id: 'metalBarT4', qty: 1 }, { id: 'weaponParts', qty: 1 }] });
  node(world, 'oreT5'); reward.fund(world.book, world.config, 100000, 5); demand(world, 'pistolT5');
  let state = observer.begin(world), previousBoundary = snapshot(world);
  for (let cells = 0; cells < 100 && actor(world).productionIntents.metrics.completed === 0; cells++) {
    core.step(world, { maxEvents: 1 });
    if (actor(world).productionIntents.metrics.completed && world.phaseState) {
      // Explicit scenario stop after the first outcome. Native completed work
      // is retained; the unused remainder of this hour receives no new task.
      assert.equal(Object.keys(world.pendingActions).length, 0); world.phaseState.queue = []; core.step(world);
    }
    if (!world.phaseState) {
      traces.push({ before: previousBoundary, observerBefore: wire(state), after: snapshot(world) });
      const summary = observeHour(world, state);
      if (!actor(world).productionIntents.metrics.completed) {
        assert.equal(summary.pendingAtWindowEnd.goals, 1); assert.equal(summary.rightCensoredGoals, 1);
        assert.equal(summary.totals.completed, 0); assert.equal(summary.totals.completionTime.count, 0);
      }
      const restored = core.restore(snapshot(world)), stateRestart = wire(state);
      assert.deepEqual(observer.summarize(restored, stateRestart), summary);
      world = restored; state = stateRestart; previousBoundary = snapshot(world);
    }
  }
  assert.equal(actor(world).productionIntents.metrics.completed, 1);
  const before = core.conservation(world), summary = observer.summarize(world, state);
  assert.equal(summary.eventsComplete, true); assert.equal(summary.totals.started, 1);
  assert.equal(summary.totals.completed, 1); assert.equal(summary.totals.cancelled, 0);
  assert.equal(summary.totals.deliveryUnits, 1); assert.equal(summary.totals.grossSpent, 897);
  assert.equal(summary.totals.actualProceeds, 2142); assert.equal(summary.pendingAtWindowEnd.goals, 0);
  assert.equal(summary.totals.completionTime.sumMs, actor(world).productionIntents.lastClosed.closedAt - actor(world).productionIntents.lastClosed.createdAt);
  assert.equal(summary.byGroup['producer:T5:ordinary'].grossSpent, 897);
  assert.equal(actor(world).wallet, 1000 - 897 + 2142);
  assert.equal(reward.stockCount(world.book, 'pistolT5'), 1);
  assert.equal(actor(world).conditions.get('pistolT5')[0].c, 55);
  assert.equal(summary.monetaryMutations, false); assert.equal(summary.productionProfitMeasured, false);
  assert.deepEqual(core.conservation(world), before); assert.equal(Object.keys(state.owners).length, 1);
  assert.equal(Object.values(state.owners).filter(row => row.active).length, 0);
  delivered = world; deliveredState = state; deliveredSummary = summary;
});
check('observation starting with an active goal counts opening exposure, not a new start or past spend', () => {
  const middle = traces.find(row => row.after.agents.find(a => a.id === 'maker').productionIntents.active);
  assert(middle, 'positive fixture must exercise a retained parent across hours');
  const opening = core.restore(middle.after), state = observer.begin(opening);
  const beforeSpent = actor(opening).productionIntents.metrics.spent;
  for (const trace of traces.filter(row => row.after.hour > opening.hour)) observeHour(core.restore(trace.after), state);
  const summary = observer.summarize(delivered, state);
  assert.equal(summary.totals.openingActive, 1); assert.equal(summary.totals.started, 0);
  assert.equal(summary.totals.completed, 1); assert.equal(summary.totals.grossSpent, 897 - beforeSpent);
});
check('cancel request during actual pending gather does not invent delivery or premature cancellation', () => {
  const world = fixture({}, { agents: [{ id: 'maker', tier: 1, role: 'producer', premium: false,
    wallet: 1000, inventory: [{ id: 'pickaxe', qty: 1 }] }, { id: 'competitor', tier: 1,
    role: 'producer', premium: true, wallet: 1000, inventory: [{ id: 'metalBar', qty: 500 }] }] });
  node(world, 'ore'); const bid = demand(world, 'metalBar'), state = observer.begin(world);
  world.phaseState = { hour: world.hour, from: world.now, through: world.now + core.HOUR,
    activeIds: ['maker'], reservedIds: [], queue: [], order: 0 };
  assert(core.actProducer(world, 'maker').pending);
  const id = actor(world).productionIntents.active.id, pending = world.pendingActions.maker;
  assert(core.sellToBook(world, 'competitor', 'metalBar', bid.qty, { surplus: true }).ok);
  assert(core.actProducer(world, 'maker').pending);
  assert.equal(actor(world).productionIntents.active.status, 'cancelling');
  assert.equal(actor(world).productionIntents.metrics.cancelled, 0);
  assert.throws(() => observer.observe(world, state), /completed hour/);
  world.phaseState.queue.push({ at: pending.finishAt, order: ++world.phaseState.order,
    agentId: 'maker', round: world.options.maxActionsPerHour, complete: true });
  core.step(world, { maxEvents: 1 });
  assert((actor(world).inventory.get('ore') || 0) > 0);
  assert.equal(core.actProducer(world, 'maker').reason, 'production-intent-cancelled');
  world.phaseState.queue = []; core.step(world);
  const summary = observeHour(world, state);
  assert.equal(summary.eventsComplete, true); assert.equal(summary.totals.started, 1);
  assert.equal(summary.totals.cancelled, 1); assert.equal(summary.totals.completed, 0);
  assert.equal(summary.totals.deliveryUnits, 0); assert.equal(summary.totals.actualProceeds, 0);
  assert.equal(summary.rightCensoredGoals, 0); assert.equal(summary.totals.cancellationTime.count, 1);
  assert.equal(actor(world).productionIntents.lastClosed.id, id); core.conservation(world);
});

for (const [name, change, reason] of [
  ['dropped stream', world => { world.eventsDropped = 1; }, 'events-dropped'],
  ['duplicate event', world => { world.events.push(copyEvent(world.events.find(e => e.kind === 'production-intent'))); }, 'duplicate-or-unconfirmed-event-sequence'],
  ['missing start', world => { world.events = world.events.filter(e => !(e.kind === 'production-intent' && e.action === 'started')); }, 'owner-counter-or-observation-head-differs'],
  ['malformed cost', world => { world.events.find(e => e.kind === 'production-cost').amount = -1; }, 'goal-cost-unconfirmed'],
  ['owner counter mismatch', world => { actor(world).productionIntents.metrics.spent++; }, 'owner-counter-or-observation-head-differs']
]) check(`${name} disables complete totals`, () => {
  const trace = traces.find(row => row.after.events.some(e => e.kind === 'production-intent' && e.action === 'started')
    && row.after.events.some(e => e.kind === 'production-cost'));
  assert(trace); const world = core.restore(trace.after), state = wire(trace.observerBefore); change(world);
  observer.observe(world, state); const summary = observer.summarize(world, state);
  assert.equal(summary.eventsComplete, false); assert.equal(summary.totals, null);
  assert.equal(summary.pendingAtWindowEnd, null); assert.equal(summary.rightCensoredGoals, null);
  assert.ok(summary.diagnostics[reason]); assert.equal(summary.observedPartial.meaning, 'Verified prefix only; not complete goal statistics');
});
function copyEvent(event) { return wire(event); }
check('fake completion event and malformed actual procurement cannot complete a goal', () => {
  const trace = traces.find(row => row.after.events.some(e => e.kind === 'procurement' && e.intentId)); assert(trace);
  for (const change of [world => { const e = world.events.find(e => e.kind === 'procurement' && e.intentId); e.kind = 'production-intent';
    e.agentId = e.sellerId; e.action = 'completed'; }, world => { world.events.find(e => e.kind === 'procurement' && e.intentId).paid++; }]) {
    const world = core.restore(trace.after), state = wire(trace.observerBefore); change(world);
    observer.observe(world, state); const summary = observer.summarize(world, state);
    assert.equal(summary.eventsComplete, false); assert.equal(summary.totals, null);
  }
});
check('one observation per completed hour, with no repeated delivery after JSON observer restart', () => {
  const state = wire(deliveredState), before = wire(state);
  assert.throws(() => observer.observe(delivered, state), /exactly once/); assert.deepEqual(state, before);
  assert.deepEqual(observer.summarize(delivered, wire(state)), deliveredSummary);
});
check('late owner/native event changes cannot leave a complete stale summary', () => {
  for (const change of [world => { actor(world).productionIntents.metrics.spent++; },
    world => { world.sequence++; }]) {
    const world = core.restore(snapshot(delivered)), state = wire(deliveredState), before = wire(state);
    change(world); const summary = observer.summarize(world, state);
    assert.equal(summary.eventsComplete, false); assert.equal(summary.totals, null);
    assert.deepEqual(state, before, 'summary mutated observer state');
  }
});
check('profile changes and noncanonical phase clock fail closed', () => {
  const trace = traces[0], world = core.restore(trace.after), state = wire(trace.observerBefore);
  actor(world).premium = true; observer.observe(world, state);
  const summary = observer.summarize(world, state);
  assert.equal(summary.eventsComplete, false); assert.equal(summary.totals, null);
  assert.ok(summary.diagnostics['owner-profile-changed']);
  const shifted = core.restore(trace.after); shifted.lastPhase.from++;
  assert.throws(() => observer.observe(shifted, wire(trace.observerBefore)), /phase clock/);
});
check('legacy mode is explicitly not applicable and never invents goals', () => {
  const world = core.createWorld({ sourceMode: 'authored', resourceLocationIds: [], intentMode: 'legacy',
    agents: [{ id: 'legacy', tier: 1, role: 'producer', premium: false, wallet: 0, inventory: [] }] });
  const state = observer.begin(world); core.step(world, { activeIds: [] }); observer.observe(world, state);
  const summary = observer.summarize(world, state);
  assert.equal(summary.applicable, false); assert.equal(summary.eventsComplete, null);
  assert.equal(summary.totals, null); assert.equal(summary.rightCensoredGoals, null);
  assert.equal(summary.notApplicableReason, 'persistent-intents-disabled');
});
if (manifest) for (const [file, expected] of [[manifest.realFile, manifest.originalSha256], [manifest.candidate, manifest.candidateSha256],
  [manifest.helper, manifest.helperSha256]]) assert.equal(hash(fs.readFileSync(file)), expected);
console.log(JSON.stringify({ passed: checks, candidateOnly: !!manifest, nativeDelivery: {
  initialOwnCash: 1000, grossSpent: deliveredSummary.totals.grossSpent,
  deliveredUnits: deliveredSummary.totals.deliveryUnits, actualProceeds: deliveredSummary.totals.actualProceeds },
  frozenInputsUnchanged: !!manifest, productionProfitMeasured: false }));
