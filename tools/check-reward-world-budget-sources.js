#!/usr/bin/env node
'use strict';
// Run in the isolated integration workspace until the opt-in patch is merged.
const assert = require('node:assert/strict');
const core = require('./reward-world-model'), budget = require('./reward-world-budget');
const operations = require('./reward-world-budget-operations'), sources = require('./reward-world-sources');
const activities = require('./reward-world-activities'), reward = require('../src/server/reward-market');
const residents = require('../src/server/base-residents'), residentCatalog = require('../data/base-residents.json');
const baseCatalog = require('../data/kromka/base-building.json');
const reason = 'nondelegated-source-cost-adapters-unconfirmed';
const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
const owner = world => world.agents.get('owner');
let scenarios = 0;
function fixture(inventory = []) {
  const world = core.createWorld({ budgetMode: 'authored', sourceMode: 'legacy-v3', strategyMode: 'maintained',
    profile: 'young', seedProfile: 'none', agents: [{ id: 'owner', premium: false, wallet: 20000, inventory }] });
  owner(world).timeRemainingMs = core.HOUR; return world;
}
function activate(world) { world.options.budgetMode = 'native'; operations.initialize(world); assert(budget.coverage(world).complete); return world; }
function extra(world, kind, fields) {
  const result = activities.applyHour(world, core, { worldActivities: { hourIndex: world.hour, events: [
    { id: `setup_${kind}_${world.activities.outcomes?.length || 0}`, hour: world.hour, agentId: 'owner', kind, ...fields }] } });
  assert.equal(result.rejected, 0, JSON.stringify(result.events)); core.conservation(world);
}
function baseFixture() {
  const world = fixture([{ id: 'metalBar', qty: 30 }, { id: 'medicine', qty: 8 }, { id: 'chemicals', qty: 8 },
    { id: 'wood', qty: 8 }, { id: 'oil', qty: 4 }, { id: 'culinaryHerbs', qty: 6 }]);
  extra(world, 'baseRights', { outcomeId: 'witness', questCompleted: true });
  extra(world, 'personalBuild', { typeId: 'medical_bench', x: -4, z: 0 });
  extra(world, 'personalBuild', { typeId: 'storage_crate', x: 4, z: 0 });
  return world;
}

// Source lookup remains pure; rejected/stale entries cannot disable a complete
// cohort. The accepted actual cache must disable scope BEFORE native award.
{
  const world = activate(fixture()), cache = Object.values(sources.graph().sources).find(row => row.kind === 'cache'
    && !row.locked && !row.terminalLocked && row.yieldRows.some(item => item.id === 'ore'));
  assert(cache); world.options.sourceAssumptions = { personalCaches: [cache.id], cacheAccessMs: 1900 };
  const beforeScope = structuredClone(world.budget), op = sources.opportunities(world, owner(world), 'ore')
    .find(row => row.kind === 'cache' && row.id === cache.id); assert(op);
  assert.deepEqual(world.budget, beforeScope); assert(budget.coverage(world).complete);
  const beforeQuery = wire(world);
  const stale = sources.performSource(world, core, owner(world), { ...op, operationId: 'stale' });
  assert.equal(stale.ok, false); assert.deepEqual(wire(world), beforeQuery);
  owner(world).timeRemainingMs = 0;
  const beforeFailure = wire(world), rejected = sources.performSource(world, core, owner(world), op);
  assert.equal(rejected.ok, false); assert.deepEqual(wire(world), beforeFailure); assert(budget.coverage(world).complete);
  owner(world).timeRemainingMs = core.HOUR;
  const beforeDeliveryFailure = wire(world), acceptedBook = world.book;
  const refused = sources.performSource(world, { ...core, grantItems() {
    return { ok: false, reason: 'injected-source-delivery-refusal' };
  } }, owner(world), op);
  assert.equal(refused.reason, 'injected-source-delivery-refusal');
  assert.deepEqual(wire(world), beforeDeliveryFailure, 'Rejected delivery published scope/draw/time without physical items');
  assert.equal(world.book, acceptedBook); assert(budget.coverage(world).complete);
  const original = reward.awardActivity; let calls = 0, currentDraft;
  const checkedApi = { ...core, transaction(w, mutate) {
    return core.transaction(w, draft => { currentDraft = draft; return mutate(draft); });
  } };
  try {
    reward.awardActivity = (book, config, input) => {
      calls++; assert.equal(budget.coverage(world).complete, true, 'Live owner must not publish its draft scope early');
      assert.equal(budget.coverage(currentDraft).complete, false, 'Cache award ran before its draft scope guard');
      assert(budget.coverage(currentDraft).unresolved.includes(reason));
      const result = original(book, config, input);
      assert.equal(result.budgetPolicy.reason, input.baseMarks ? 'coverage-incomplete' : 'authored-zero');
      return result;
    };
    const accepted = sources.performSource(world, checkedApi, owner(world), op); assert(accepted.ok, JSON.stringify(accepted));
  } finally { reward.awardActivity = original; }
  assert.equal(calls, 1); assert.equal(budget.coverage(world).complete, false);
  assert(budget.coverage(world).unresolved.includes(reason));
  core.conservation(world);
  const saved = wire(world), restored = core.restore(saved);
  assert.equal(budget.coverage(restored).complete, false); assert.equal(restored.budget.manifestHash, world.budget.manifestHash);
  assert(sources.performSource(restored, core, owner(restored), op).replay);
  assert.equal(restored.book.metrics.issued, world.book.metrics.issued); scenarios++;
}

// Real paid inputs and native timer start an accepted job. Pending claim is a
// rejection and rolls back its provisional invalidation; completion is durable.
{
  let world = activate(baseFixture());
  const op = sources.opportunities(world, owner(world), 'chemicals').find(row => row.kind === 'baseJobStart'); assert(op);
  const oil = owner(world).inventory.get('oil');
  const result = sources.performSource(world, core, owner(world), op); assert(result.ok && result.pending);
  assert.equal(owner(world).inventory.get('oil'), oil - 2);
  assert.equal(budget.coverage(world).complete, false); assert(budget.coverage(world).unresolved.includes(reason));
  assert.equal(world.activities.bases.owner.inventory.chemicals, undefined);
  world = core.restore(wire(world));
  const early = sources.opportunities(world, owner(world), 'chemicals').find(row => row.kind === 'baseJobClaim'); assert(early);
  const before = wire(world), pending = sources.performSource(world, core, owner(world), early);
  assert.equal(pending.ok, false); assert(pending.pending); assert.deepEqual(wire(world), before);
  world.now = result.readyAt;
  const ready = sources.opportunities(world, owner(world), 'chemicals').find(row => row.kind === 'baseJobClaim');
  const claimed = sources.performSource(world, core, owner(world), ready); assert(claimed.ok);
  assert.equal(world.activities.bases.owner.inventory.chemicals, 3);
  assert.equal(world.activities.itemCustody.chemicals, 3); assert.equal(world.book.itemFlows.byItem.chemicals.crafted, 3);
  const afterClaim = wire(world); assert(sources.performSource(world, core, owner(world), ready).replay);
  assert.deepEqual(wire(world), afterClaim);
  core.conservation(world); scenarios++;
}

// Starting with an already paid job is an explicit opening entitlement. An
// early claim may not invalidate a previously complete initialized cohort.
{
  const world = baseFixture();
  const start = sources.opportunities(world, owner(world), 'chemicals').find(row => row.kind === 'baseJobStart');
  const result = sources.performSource(world, core, owner(world), start); assert(result.ok);
  activate(world);
  const early = sources.opportunities(world, owner(world), 'chemicals').find(row => row.kind === 'baseJobClaim');
  const saved = wire(world); assert.equal(sources.performSource(world, core, owner(world), early).ok, false);
  assert.deepEqual(wire(world), saved); assert(budget.coverage(world).complete);
  scenarios++;
}

// Native resident prerequisites are paid/assigned before scope opens. Merely
// initializing or advancing without actual output leaves scope complete.
{
  let world = baseFixture();
  const base = world.activities.bases.owner;
  assert(residents.applyResidentAction(base, 'recruit', 'senya_haul', residentCatalog, baseCatalog, world.now).ok);
  activate(world);
  assert.equal(sources.advanceSources(world, core).accepted, 0); assert(budget.coverage(world).complete);
  const initialized = base.lastResidentProductionAt; world.now += 2 * core.HOUR;
  const produced = sources.advanceSources(world, core); assert.equal(produced.accepted, 4);
  assert.equal(base.lastResidentProductionAt, initialized + 2 * core.HOUR);
  assert.equal(world.activities.itemCustody.ore, 4); assert.equal(budget.coverage(world).complete, false);
  assert(budget.coverage(world).unresolved.includes(reason));
  const hash = world.budget.manifestHash, crafted = world.book.itemFlows.byItem.ore.crafted;
  assert.equal(sources.advanceSources(world, core).accepted, 0); assert.equal(world.budget.manifestHash, hash);
  assert.equal(world.book.itemFlows.byItem.ore.crafted, crafted); core.conservation(world);
  world = core.restore(wire(world)); assert.equal(world.budget.manifestHash, hash); assert(!budget.coverage(world).complete);
  scenarios++;
}

// Delegated gather keeps its existing native cost proof and full exercised
// scope. The source adapter must not relabel this covered operation unknown.
{
  const world = activate(fixture([{ id: 'pickaxe', qty: 1 }]));
  const op = sources.opportunities(world, owner(world), 'ore').find(row => row.delegated && row.kind === 'gather'); assert(op);
  const result = sources.performSource(world, core, owner(world), op); assert(result.ok, result.reason);
  assert(budget.coverage(world).complete); assert(!budget.coverage(world).unresolved.includes(reason));
  const before = wire(world); assert(sources.performSource(world, core, owner(world), op).replay);
  assert.deepEqual(wire(world), before); core.conservation(world); scenarios++;
}
console.log(`PASS native budget source scope: ${scenarios} behavioral scenarios`);
