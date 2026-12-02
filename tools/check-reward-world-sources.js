'use strict';

const assert = require('node:assert/strict');
const sources = require('./reward-world-sources');
const core = require('./reward-world-model');
const activities = require('./reward-world-activities');
const residents = require('../src/server/base-residents');
const artifacts = require('../src/server/artifact-instances');
const baseCatalog = require('../data/kromka/base-building.json');
const residentCatalog = require('../data/base-residents.json');
const artifactCatalog = require('../data/artifacts.json');
const graph = sources.graph();
const clone = value => structuredClone(value);
function world(input = {}) {
  const value = core.createWorld({ sourceMode: 'legacy-v3', profile: 'young', seedProfile: 'none', nodesPerFamilyTier: 0,
    agents: [{ id: 'owner', premium: false, wallet: 20000, inventory: [], ...input }] });
  value.agents.get('owner').timeRemainingMs = core.HOUR;
  return value;
}
function use(w, itemId, pick = () => true) {
  const opportunity = sources.opportunities(w, 'owner', itemId, 1).find(pick);
  assert(opportunity, `No actual source opportunity for ${itemId}`);
  const result = sources.performSource(w, core, 'owner', opportunity);
  core.conservation(w); return { opportunity, result };
}
function extra(w, kind, fields) {
  const hour = w.hour;
  const result = activities.applyHour(w, core, { worldActivities: { hourIndex: hour,
    events: [{ id: `fixture_${kind}_${(w.activities?.outcomes?.length || 0) + 1}`, hour, agentId: 'owner', kind, ...fields }] } });
  assert.equal(result.rejected, 0, JSON.stringify(result.events)); return result.events[0];
}

assert.equal(graph.rules.randomLootTables, false); assert.equal(graph.rules.dailyContainerRestock, false);
assert(!graph.sources['gather:water']); assert(!graph.sources['gather:scrap']);
assert(!graph.sources['gather:medicine']); assert(!graph.sources['gather:chemicals']); assert(!graph.sources['gather:electronics']);
assert(graph.byItem.culinaryHerbs.roots.renewableEnabled.includes('gatherByproduct:culinaryHerbs'));
assert(graph.byItem.chemicals.roots.renewableEnabled.includes('baseJob:filters'));
assert.deepEqual(graph.byItem.chemicals.jobs[0], baseCatalog.jobs.find(row => row.id === 'filters'));
assert(graph.byItem.medicine.jobs.some(row => row.id === 'medicine'));
assert(graph.byItem.weaponParts.jobs.some(row => row.id === 'parts'));
assert.equal(core.items.has('ammoParts'), false);
assert.equal(core.recipes.has('ammoParts'), false);
assert.deepEqual(graph.byItem.chemicals.recipes[0].inputs, core.recipes.get('chemicals').inputs);
for (const target of graph.targets) for (const recipe of graph.byItem[target].recipes)
  for (const id of Object.keys(recipe.inputs)) assert(graph.byItem[id], `Recursive input missing: ${target} -> ${id}`);
for (let tier = 1; tier <= 5; tier++) {
  assert(graph.targets.includes(tier === 1 ? 'pistol' : `pistolT${tier}`));
  assert(graph.targets.some(id => core.items.get(id)?.culinaryRole === 'meal' && core.items.get(id)?.tier === tier));
}
const chemicalsClosure = sources.closurePaths('chemicals');
assert(chemicalsClosure.jobs.some(row => row.jobId === 'filters'));
assert(!JSON.stringify(chemicalsClosure).includes('"cycle"'), 'Retired water dependency cycle survived');
assert(!JSON.stringify(chemicalsClosure).includes('"executable":true'), 'Recipe existence was claimed as executable production');
assert(graph.locationScope.excludedLocations.some(row => row.reason === 'embedded-in-sector'));
assert(!Object.values(graph.sources).some(row => row.locationId === 'resourceChemSpring'), 'Obsolete standalone site duplicated sector sources');

{
  const w = world();
  assert.equal(sources.findSource(w, 'owner', 'water'), null);
  assert.equal(sources.findSource(w, 'owner', 'scrap'), null);
  assert.equal(w.activities.bases, undefined, 'Looking for water manufactured a base');
  assert.equal(core.conservation(w).items.difference, 0);
}
{
  let w = world();
  const cache = Object.values(graph.sources).find(row => row.kind === 'cache' && !row.locked && !row.terminalLocked
    && row.yieldRows.some(item => item.id === 'ore'));
  assert(cache, 'No enabled authored unlocked finite ore cache');
  w.options.sourceAssumptions = { personalCaches: [cache.id], cacheAccessMs: 1900 };
  const before = core.snapshot(w), opportunity = sources.findSource(w, 'owner', 'ore');
  assert(opportunity); w.agents.get('owner').timeRemainingMs = 0;
  const failed = sources.performSource(w, core, 'owner', opportunity);
  assert.equal(failed.ok, false); assert.deepEqual(w.book.metrics, before.book.metrics);
  assert.equal(w.sources.cacheClaims[`owner:${cache.id}`], undefined);
  w.agents.get('owner').timeRemainingMs = core.HOUR;
  const accepted = sources.performSource(w, core, 'owner', { ...opportunity, yieldRows: [{ id: 'ore', qty: 999999 }] });
  assert.equal(accepted.ok, true); assert(w.agents.get('owner').inventory.get('ore') < 999999);
  assert.equal(w.agents.get('owner').workedMs, 1900); core.conservation(w);
  const settled = core.snapshot(w);
  w = core.restart(w);
  assert.equal(sources.performSource(w, core, 'owner', opportunity).replay, true);
  assert.deepEqual(w.book.metrics, settled.book.metrics); assert.equal(sources.findSource(w, 'owner', 'ore'), null);
  assert.deepEqual([...w.agents.get('owner').inventory], settled.agents[0].inventory);
}
{
  const w = world({ inventory: [{ id: 'handPump', qty: 2 }], profile: { talentRanks: { recycler: 1 }, repairNorm: 0, scienceNorm: 0 } });
  w.randomState = 1;
  const first = use(w, 'ore', row => row.kind === 'salvage'); assert.equal(first.result.success, true);
  assert.equal(w.book.itemFlows.byItem.handPump.destroyed, 1); assert.equal(w.book.itemFlows.byItem.ore.recycled, 3);
  assert.equal(w.agents.get('owner').inventory.get('handPump'), 1);
  assert.equal(sources.performSource(w, core, 'owner', first.opportunity).replay, true);
  assert.equal(w.agents.get('owner').inventory.get('handPump'), 1);
  let seed = 1;
  const roll = n => { n ^= n << 13; n ^= n >>> 17; n ^= n << 5; return (n >>> 0) / 4294967296; };
  while (roll(seed) <= first.result.chance) seed++;
  w.randomState = seed;
  const second = use(w, 'ore', row => row.kind === 'salvage'); assert.equal(second.result.success, false);
  assert.equal(w.book.itemFlows.byItem.handPump.destroyed, 2); assert.equal(w.book.itemFlows.byItem.ore.recycled, 3);
  assert.equal(w.agents.get('owner').inventory.get('handPump'), undefined);
}
{
  const w = world(), record = artifacts.sanitizeArtifactRecords([{ id: 'accepted-artifact', typeId: 'spring', itemId: 'artifactSpring',
    tier: 2, recordVersion: artifacts.RECORD_VERSION, stabilized: true, revealed: true, hot: false, seed: 'actual-tier' }], artifactCatalog)[0];
  core.grantItems(w, 'owner', [{ id: record.itemId, qty: 1 }], { source: 'opening',
    drawn: { itemRuntimeRecords: { [record.itemId]: [{ id: record.id, baseId: record.itemId, artifact: record }] } } });
  const expected = artifacts.salvageYields(record, artifactCatalog);
  const target = expected[0].id, accepted = use(w, target, row => row.kind === 'artifactSalvage');
  assert.equal(accepted.result.ok, true); assert.equal(w.book.itemFlows.byItem[record.itemId].destroyed, 1);
  for (const row of expected) assert.equal(w.book.itemFlows.byItem[row.id].recycled, row.qty);
  assert.equal(sources.opportunities(w, 'owner', target).some(row => row.kind === 'artifactSalvage'), false);
}
{
  let w = world({ inventory: [{ id: 'metalBar', qty: 30 }, { id: 'medicine', qty: 8 }, { id: 'chemicals', qty: 8 },
    { id: 'wood', qty: 8 }, { id: 'oil', qty: 4 }, { id: 'culinaryHerbs', qty: 6 }] });
  extra(w, 'baseRights', { outcomeId: 'witness', questCompleted: true });
  extra(w, 'personalBuild', { typeId: 'medical_bench', x: -4, z: 0 });
  extra(w, 'personalBuild', { typeId: 'storage_crate', x: 4, z: 0 });
  const before = w.agents.get('owner').inventory.get('oil'), start = use(w, 'chemicals', row => row.kind === 'baseJobStart');
  assert.equal(start.result.ok, true); assert.equal(start.result.pending, true);
  assert.equal(start.result.readyAt, w.now + baseCatalog.jobs.find(row => row.id === 'filters').durationMs);
  assert.equal(w.agents.get('owner').inventory.get('oil'), before - 2);
  assert.equal(w.activities.bases.owner.inventory.chemicals, undefined);
  const pending = sources.findSource(w, 'owner', 'chemicals'); assert.equal(pending.kind, 'baseJobClaim');
  const snapshot = core.snapshot(w), early = sources.performSource(w, core, 'owner', pending);
  assert.equal(early.ok, false); assert.equal(early.pending, true); assert.deepEqual(core.snapshot(w), snapshot);
  w = core.restart(w); w.now = start.result.readyAt;
  assert.equal(use(w, 'chemicals', row => row.kind === 'baseJobClaim').result.ok, true);
  assert.equal(w.activities.bases.owner.inventory.chemicals, 3); assert.equal(w.activities.itemCustody.chemicals, 3);
  assert.equal(w.agents.get('owner').inventory.get('chemicals'), 4);
  assert.equal(use(w, 'chemicals', row => row.kind === 'baseWithdraw').result.ok, true);
  assert.equal(w.agents.get('owner').inventory.get('chemicals'), 5); assert.equal(w.activities.itemCustody.chemicals, 2);
  assert.equal(w.book.itemFlows.byItem.chemicals.crafted, 3);
  w.agents.get('owner').premium = true;
  const faster = sources.opportunities(w, 'owner', 'chemicals').find(row => row.kind === 'baseJobStart');
  assert.equal(faster.asyncDurationMs, Math.round(baseCatalog.jobs.find(row => row.id === 'filters').durationMs / core.economy.accountSin.premium.baseJobSpeedMultiplier));
  const second = sources.performSource(w, core, 'owner', faster);
  assert.equal(second.readyAt, w.now + faster.asyncDurationMs); core.conservation(w);
  // Resident acquisition remains a scenario prerequisite. The real native
  // recruitment module establishes the assigned/loyal/object-gated fixture.
  const base = w.activities.bases.owner;
  assert.equal(residents.applyResidentAction(base, 'recruit', 'senya_haul', residentCatalog, baseCatalog, w.now).ok, true);
  sources.advanceSources(w, core); const initialized = base.lastResidentProductionAt;
  w.now += 2 * core.HOUR;
  const accrued = sources.advanceSources(w, core); assert.equal(accrued.accepted, 4);
  assert.equal(base.lastResidentProductionAt, initialized + 2 * core.HOUR);
  const produced = w.book.itemFlows.byItem.ore.crafted;
  assert.equal(sources.advanceSources(w, core).accepted, 0); assert.equal(w.book.itemFlows.byItem.ore.crafted, produced);
  assert.equal(w.activities.itemCustody.ore, 4); core.conservation(w);
}
{
  const w = world(), human = Object.values(graph.sources).find(row => row.kind === 'human');
  assert(human); w.options.sourceAssumptions.humanSourceIds = [human.id];
  assert(sources.opportunities(w, 'owner', 'ore').some(row => row.id === human.id));
  w.sources.sharedTargets[human.id] = { reservedBy: 'another-owner', eventId: 'busy', finishAt: w.now + 1000 };
  assert(!sources.opportunities(w, 'owner', 'ore').some(row => row.id === human.id));
  w.sources.sharedTargets[human.id] = { claimedAt: w.now, ownerId: 'another-owner' };
  assert(!sources.opportunities(w, 'owner', 'ore').some(row => row.id === human.id));
  w.sources.sharedTargets[human.id].nextAvailableAt = w.now + 1000;
  assert(!sources.opportunities(w, 'owner', 'ore').some(row => row.id === human.id));
  w.now += 1000; assert(sources.opportunities(w, 'owner', 'ore').some(row => row.id === human.id));
  const operation = sources.findSource(w, 'owner', 'ore'), before = { inventory: [...w.agents.get('owner').inventory], wallet: w.agents.get('owner').wallet };
  const accepted = sources.acceptDelegated(w, core, 'owner', operation, { ok: true, milliseconds: 1500 }, before);
  assert.equal(accepted.ok, true); assert.equal(w.sources.metrics.bySource[human.id].milliseconds, 1500);
  assert.equal(sources.acceptDelegated(w, core, 'owner', operation, { ok: true }, before).replay, true);
  assert.equal(w.sources.metrics.accepted, 1); core.conservation(w);
}
console.log('World sources OK: enabled authored graph and recursive prerequisites, no fictitious water/scrap nodes or disabled loot tables; real finite personal cache/restart, stochastic held-unit destruction/recycling, identified artifact salvage, paid native filters/timer/storage and gated resident production conserve goods/cash. Shared human reservation/claim and delegated completion receipts are covered; full combat/locks/geography remain explicit adapter gaps.');
