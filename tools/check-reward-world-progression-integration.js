#!/usr/bin/env node
'use strict';

// Accept an unapplied candidate manifest while a long-running source freeze is
// active. Without --candidates this tests the applied real model directly.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const vm = require('node:vm');
const Module = require('node:module');
const native = require('../src/server/kromka-tiers');
const gathering = require('../src/server/gathering');
const reward = require('../src/server/reward-market');
const { createProgressionAdapter } = require('./reward-world-progression');
const ROOT = path.resolve(__dirname, '..');
const hash = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
const candidateArgument = process.argv.find(arg => arg.startsWith('--candidates='))?.slice(13);
const replacements = new Map(), loaded = new Map();
let manifest = null;
if (candidateArgument) {
  manifest = JSON.parse(fs.readFileSync(path.resolve(ROOT, candidateArgument), 'utf8'));
  for (const entry of manifest.files) {
    const real = path.resolve(ROOT, entry.relative), candidate = path.resolve(ROOT, entry.candidate);
    assert.equal(hash(fs.readFileSync(real)), entry.originalSha256, `Frozen input changed: ${entry.relative}`);
    assert.equal(hash(fs.readFileSync(candidate)), entry.candidateSha256, `Candidate changed: ${entry.relative}`);
    replacements.set(real, candidate);
  }
}
function load(real) {
  if (!replacements.has(real)) return require(real);
  if (loaded.has(real)) return loaded.get(real).exports;
  const mod = new Module(real, module); mod.filename = real;
  mod.paths = Module._nodeModulePaths(path.dirname(real)); loaded.set(real, mod);
  const local = request => {
    const resolved = Module._resolveFilename(request, mod);
    return replacements.has(resolved) ? load(resolved) : Module.prototype.require.call(mod, request);
  };
  local.resolve = request => Module._resolveFilename(request, mod); local.cache = require.cache; local.main = require.main;
  const compiled = new vm.Script(Module.wrap(fs.readFileSync(replacements.get(real), 'utf8').replace(/^#![^\n]*(?:\n|$)/, '\n')),
    { filename: real }).runInThisContext();
  compiled.call(mod.exports, mod.exports, local, mod, real, path.dirname(real)); mod.loaded = true;
  return mod.exports;
}
const core = load(path.join(ROOT, 'tools/reward-world-model.js'));
const sources = load(path.join(ROOT, 'tools/reward-world-sources.js'));
const analyzer = load(path.join(ROOT, 'tools/analyze-reward-world.js'));
const config = core.catalogs.config;
const adapter = createProgressionAdapter({ tierConfig: config, items: core.items,
  recipes: core.catalogs.recipeCatalog.recipes, harvestXp: core.runtime.harvestXp });
const clone = value => structuredClone(value);
const qty = (agent, id) => agent.inventory.get(id) || 0;
const stable = world => JSON.stringify(core.snapshot(world));
const economicState = world => {
  const state = core.snapshot(world); delete state.events; delete state.sequence;
  return state;
};
const itemAt = (group, tier) => [...core.items.values()].find(item => item.tierGroup === group && item.tier === tier).id;
function fixture(agent = {}, options = {}) {
  const world = core.createWorld({ sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none',
    progressionMode: 'native', profile: 'established', agents: [{ id: 'owner', tier: 1, role: 'producer',
      premium: false, wallet: 10000, professionXp: {}, inventory: [], ...agent }], ...options });
  for (const owner of world.agents.values()) owner.timeRemainingMs = core.HOUR;
  return world;
}
function node(world, id, mode = 'pve', number = 100) {
  const item = core.items.get(id), family = config.families.find(row => row.raw.ids.includes(id));
  const definition = core.runtime.resourceDefs[family.resourceType];
  const row = { id: `progression_${id}`, itemId: id, tier: item.tier, type: family.resourceType,
    toolId: definition.toolId, locationId: 'focused-native-gather-state', mode,
    charges: number, maxCharges: number, respawnMs: core.runtime.resourceRespawnMs };
  world.resources.push(row); return row;
}
function addOpening(world, agent, rows) {
  assert.equal(core.grantItems(world, agent, rows, { source: 'opening' }).ok, true);
}
function pendingPhase(world, agent) {
  world.phaseState = { hour: world.hour, from: world.now, through: world.now + core.HOUR,
    activeIds: [agent.id], reservedIds: [], queue: [], order: 0 };
}
function schedulePending(world, agent) {
  const pending = world.pendingActions[agent.id]; assert(pending);
  world.phaseState.queue.push({ at: pending.finishAt, order: ++world.phaseState.order,
    agentId: agent.id, round: world.options.maxActionsPerHour, complete: true });
}
let completedGathers = 0, completedCrafts = 0;

// The unapplied experiment must not alter the old fixed-mode operation result,
// physical/cash state or RNG. Compare actual operations to frozen B in another
// module instance, rather than substituting expected formulas for that control.
if (manifest) {
  const control = require('./reward-world-model');
  const options = { sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none', progressionMode: 'fixed',
    agents: [{ id: 'owner', role: 'producer', tier: 1, wallet: 10000, premium: true,
      inventory: [{ id: 'ore', qty: 20 }, { id: 'pickaxe', qty: 1 }] }] };
  const before = control.createWorld(options), after = core.createWorld(options);
  const normalize = (api, world) => {
    const saved = api.snapshot(world); delete saved.coverage.progressionMode; delete saved.coverage.progression;
    return saved;
  };
  for (const [api, world] of [[control, before], [core, after]]) {
    world.agents.get('owner').timeRemainingMs = core.HOUR; node(world, 'ore');
  }
  assert.deepEqual(normalize(core, after), normalize(control, before));
  for (const [operation, id] of [['craft', 'metalBar'], ['gather', 'ore'], ['craft', 'metalBar'], ['gather', 'ore']]) {
    assert.deepEqual(core[operation](after, 'owner', id), control[operation](before, 'owner', id));
    assert.deepEqual(normalize(core, after), normalize(control, before));
  }
  control.conservation(before); core.conservation(after);
}

// The default retains the old fixed-access experiment. Native opening access
// is explicitly endowed once; restarts never regenerate that endowment.
{
  const fixed = fixture({}, { progressionMode: 'fixed' });
  const implicit = core.createWorld({ sourceMode: 'authored', resourceLocationIds: [], seedProfile: 'none',
    agents: [{ id: 'owner', role: 'producer', tier: 1, premium: false, wallet: 10000, professionXp: {}, inventory: [] }] });
  assert.equal(implicit.options.progressionMode, 'fixed');
  assert.equal(core.createWorld({ population: 1, seedProfile: 'none' }).options.progressionMode, 'fixed');
  assert.deepEqual(core.snapshot(core.restart(fixed)), core.snapshot(fixed));
  assert.throws(() => fixture({}, { sourceMode: 'legacy-v3' }), /authored/);
  const young = fixture({}, { profile: 'young' }).agents.get('owner');
  assert.equal(Object.values(young.professionXp).reduce((a, b) => a + b, 0), 0);
  assert.equal(young.progressionOpening.source, 'young-zero-XP');
  assert.throws(() => fixture({ professionXp: { refineMetal: 2500 } }, { profile: 'young' }), /must be zero/);
  const endowed = fixture({}, { agents: [{ id: 'owner', role: 'producer', tier: 2,
    professionTier: 4, stationTier: 1, wallet: 20, inventory: [] }] });
  const a = endowed.agents.get('owner');
  const minimumXp = native.professionXpForLevel(config, native.tierRow(config, 4).level);
  assert.equal(minimumXp, 75625);
  for (const skill of config.professions.skills) assert.equal(a.professionXp[skill.id], minimumXp);
  assert.deepEqual(a.progressionOpening, { source: 'declared-endowed-access', configuredProfessionTier: 4,
    minimumXpPerProfession: minimumXp });
  assert.equal(a.tier, 2); assert.equal(a.stationTier, 1); assert.equal(a.wallet, 20);
  a.professionXp.refineMetal = 160000;
  const restored = core.restart(endowed);
  assert.equal(restored.agents.get('owner').professionXp.refineMetal, 160000);
  const invalid = core.snapshot(endowed); delete invalid.agents[0].professionXp;
  assert.throws(() => core.restore(invalid), /Missing saved native/);
  const legacy = core.snapshot(fixed); delete legacy.options.progressionMode;
  assert.equal(core.restore(legacy).options.progressionMode, 'fixed');
}

// Actual successful batches award pre-return work once. Scalar access cannot
// open another profession; acquired skill does not grant a station or combat tier.
{
  const w = fixture({ stationTier: 2, professionTier: 5,
    inventory: [{ id: 'ore', qty: 200 }, { id: itemAt('ore', 2), qty: 10 },
      { id: itemAt('metalBar', 2), qty: 5 }, { id: 'weaponParts', qty: 10 }] });
  const a = w.agents.get('owner');
  const refined2 = config.families.find(row => row.id === 'metal').refined.ids[1];
  assert.equal(core.craft(w, a, refined2).reason, 'profession-tier-locked');
  assert.equal(core.craft(w, a, itemAt('pistol', 2)).reason, 'profession-tier-locked');
  const input = core.recipes.get('metalBar'), expected = adapter.craft({ professionXp: {}, recipeId: input.id,
    requirementsByBatch: Array.from({ length: 63 }, () => input.inputs) });
  const beforeXp = a.xp, result = core.craft(w, a, 'metalBar', { batches: 63 });
  assert.equal(result.ok, true); completedCrafts += 63;
  assert.deepEqual(a.professionXp, expected.nextProfessionXp); assert.equal(a.professionXp.refineMetal, 2500);
  assert.equal(result.progression.profession.gained, 2500); assert.equal(result.progression.workUnits, 126);
  assert.equal(a.xp, beforeXp); assert(result.returned.length > 0, 'Need actual native return realization');
  assert.equal(core.craft(w, a, refined2).ok, true); completedCrafts++;
  const beforeRejected = stable(w); assert.equal(core.craft(w, a, itemAt('pistol', 2)).reason, 'profession-tier-locked');
  assert.equal(stable(w), beforeRejected);
  a.stationTier = 1; assert.equal(core.craft(w, a, refined2).reason, 'station-tier-locked');
  assert.equal(a.tier, 1); core.conservation(w);
  const report = analyzer.progressionSummary(w);
  assert.equal(report.mode, 'native'); assert(report.byProfession.refineMetal.xp > 2500);
  assert.deepEqual(report.stationTiers, { 1: 1 }); assert.deepEqual(report.combatTiers, { 1: 1 });
}

// The same final native main quantity drives character/work XP. Premium is
// applied once, herbs never grant another main-resource award, and skill bonus
// from this completion belongs only to the following cycle.
for (const premium of [false, true]) {
  const fiber = config.families.find(row => row.id === 'fiber'), itemId = fiber.raw.ids[0];
  const skill = native.professionForFamily(config, 'gather', fiber.id);
  const w = fixture({ premium, professionTier: 1, professionXp: { [skill.id]: 2400 },
    inventory: [{ id: 'sickle', qty: 1 }] }), a = w.agents.get('owner');
  node(w, itemId);
  let herbsSeen = false;
  for (let i = 0; i < 35; i++) {
    const xpBefore = clone(a.professionXp), characterBefore = a.xp, rng = w.randomState;
    const lot = a.conditions.get('sickle')[0];
    const tool = { id: 'sickle', tier: 1, condition: lot.c, lot };
    let randomState = rng;
    const random = () => { let value = randomState >>> 0; value ^= value << 13; value ^= value >>> 17; value ^= value << 5;
      randomState = value >>> 0; return randomState / 4294967296; };
    const nativeResult = core.runtime.gather(a, core.items.get(itemId), tool, random, { nativeYield: true, mode: 'pve' });
    const result = core.gather(w, a, itemId); assert.equal(result.ok, true); completedGathers++;
    assert.equal(result.qty, nativeResult.qty); assert.equal(w.randomState, randomState);
    const expected = adapter.gather({ professionXp: xpBefore, itemId, actualQty: result.qty,
      premiumGather: premium ? core.economy.accountSin.premium.gatherMultiplier : 1,
      premiumXp: premium ? core.economy.accountSin.premium.xpMultiplier : 1 });
    assert.deepEqual(a.professionXp, expected.nextProfessionXp); assert.equal(a.xp - characterBefore, expected.characterXpAward);
    assert.equal(result.progression.workUnits, expected.workUnits);
    if (result.bonus?.length) herbsSeen = true;
  }
  assert(herbsSeen, 'Fixture must exercise actual herbs byproduct');
  assert.equal(a.professionXp[skill.id], 2500, 'T1 native cap drifted');
  assert.equal(a.professionXp.gatherMetal, undefined); core.conservation(w);
}

// Sources herb-byproduct discovery uses the same per-family skill gate as
// actual gathering. A scalar5 cannot select T3, while fiber XP2500 can.
{
  const family = config.families.find(row => row.id === 'fiber'), id = family.raw.ids[2];
  const skill = native.professionForFamily(config, 'gather', family.id);
  const w = fixture({ professionTier: 5, inventory: [{ id: itemAt('sickle', 3), qty: 1 }] });
  const a = w.agents.get('owner'); node(w, id);
  assert.equal(core.gather(w, a, id).reason, 'profession-tier-locked');
  assert.equal(sources.opportunities(w, a, 'culinaryHerbs', 1).some(row => row.gatherItemId === id), false);
  a.professionXp[skill.id] = 2500;
  assert.equal(sources.opportunities(w, a, 'culinaryHerbs', 1).some(row => row.gatherItemId === id), true);
  assert.equal(core.gather(w, a, id).ok, true); completedGathers++;
  assert.equal(a.professionTier, 5); assert.equal(a.stationTier, 1); assert.equal(a.tier, 1);
  core.conservation(w);
}

// Input/cash/time/skill/station failures grant no XP and leave the entire
// economic state unchanged. Obtain's preflight cannot acquire costly inputs
// before the profession gate; producer enumeration follows the same gate.
{
  const failures = [
    [{ wallet: 0, inventory: [{ id: 'ore', qty: 4 }] }, 'metalBar', 'insufficient-personal-cash'],
    [{ inventory: [] }, 'metalBar', 'insufficient-personal-items'],
    [{ stationTier: 0, inventory: [{ id: 'ore', qty: 4 }] }, 'metalBar', 'station-tier-locked'],
    [{ stationTier: 5, professionTier: 5, inventory: [] }, itemAt('pistol', 2), 'profession-tier-locked']
  ];
  for (const [input, id, reason] of failures) {
    const w = fixture(input), a = w.agents.get('owner'), before = stable(w);
    assert.equal(core.craft(w, a, id).reason, reason); assert.equal(stable(w), before);
    assert.deepEqual(a.professionXp, {}); assert.equal(a.xp, 0); core.conservation(w);
  }
  const w = fixture({ inventory: [{ id: 'ore', qty: 4 }] }), a = w.agents.get('owner');
  a.timeRemainingMs = 0; const before = stable(w);
  assert.equal(core.craft(w, a, 'metalBar').reason, 'insufficient-personal-time'); assert.equal(stable(w), before);
  const locked = fixture({ stationTier: 5, professionTier: 5 }), owner = locked.agents.get('owner');
  const initial = economicState(locked); assert.equal(core.obtain(locked, owner, itemAt('pistol', 2), 1).reason, 'profession-tier-locked');
  assert.deepEqual(economicState(locked), initial);
  reward.noteDemand(locked.book, locked.config, itemAt('pistol', 2), 5, locked.now);
  const xp = clone(owner.professionXp); core.actProducer(locked, owner); assert.deepEqual(owner.professionXp, xp);
}

// Native output-focus bonuses do not invent profession work or character XP.
{
  const id = 'ammo9', recipe = core.recipes.get(id), inputs = Object.entries(recipe.inputs).map(([id, qty]) => ({ id, qty }));
  const w = fixture({ profile: { scienceNorm: 1, talentRanks: { engineer: 3 } }, inventory: inputs });
  const a = w.agents.get('owner'), expected = adapter.craft({ recipeId: recipe.id, professionXp: {}, requirementsByBatch: [recipe.inputs] });
  const result = core.craft(w, a, id); assert.equal(result.ok, true); completedCrafts++;
  assert(result.qty > recipe.output.qty); assert.deepEqual(a.professionXp, expected.nextProfessionXp);
  assert.equal(a.xp, 0); core.conservation(w);
}

// Deferred work carries no XP/output at start. The actual completion and its
// delegated source attribution share one XP commit across JSON restart.
for (const kind of ['gather', 'craft', 'delegated-gather']) {
  const w = fixture({ premium: true, inventory: [{ id: 'ore', qty: 4 }, { id: 'pickaxe', qty: 1 }] });
  const a = w.agents.get('owner'); node(w, 'ore'); pendingPhase(w, a);
  const initialXp = clone(a.professionXp), initialCharacter = a.xp;
  const op = kind === 'craft' ? core.craft(w, a, 'metalBar') : kind === 'gather' ? core.gather(w, a, 'ore')
    : core.sourceAction(w, a, sources.findSource(w, a, 'ore', 1));
  assert.equal(op.pending, true); assert.deepEqual(a.professionXp, initialXp); assert.equal(a.xp, initialCharacter);
  if (kind === 'craft') assert.equal(qty(a, 'metalBar'), 0);
  schedulePending(w, a); const restored = core.restore(JSON.parse(JSON.stringify(core.snapshot(w))));
  assert.deepEqual(core.snapshot(restored), core.snapshot(w));
  core.step(w); core.step(restored); assert.deepEqual(core.snapshot(restored), core.snapshot(w));
  const events = w.events.filter(row => row.kind === (kind === 'craft' ? 'craft' : 'gather'));
  assert.equal(events.length, 1, 'Pending completion repeated native work');
  assert.equal(Object.keys(w.pendingActions).length, 0); assert(events[0].progression);
  const expected = kind === 'craft' ? adapter.craft({ professionXp: {}, recipeId: core.recipes.get('metalBar').id,
    requirementsByBatch: [core.recipes.get('metalBar').inputs] }) : adapter.gather({ professionXp: {}, itemId: 'ore',
    actualQty: events[0].qty, premiumGather: 1.5, premiumXp: 1.5 });
  assert.deepEqual(a.professionXp, expected.nextProfessionXp); assert.equal(a.xp, expected.characterXpAward);
  assert.deepEqual(core.snapshot(core.restart(w)), core.snapshot(w));
  if (kind === 'craft') completedCrafts++; else completedGathers++;
  core.conservation(w); core.conservation(restored);
}

// Existing world COW commits or aborts items/fees/time/RNG/XP together. There
// is no second receipt journal or new XP when an already completed world loads.
{
  const w = fixture({ inventory: [{ id: 'ore', qty: 10 }] }), a = w.agents.get('owner');
  const before = stable(w);
  assert.equal(core.transaction(w, draft => { assert(core.craft(draft, 'owner', 'metalBar').ok); throw new Error('injected-after-XP'); }).ok, false);
  assert.equal(stable(w), before); assert.deepEqual(a.professionXp, {});
  assert.equal(core.transaction(w, draft => core.craft(draft, 'owner', 'metalBar')).ok, true); completedCrafts++;
  assert.equal(w.agents.get('owner'), a); assert.equal(a.professionXp.refineMetal, 40);
  assert.deepEqual(core.snapshot(core.restart(w)), core.snapshot(w)); core.conservation(w);
}

// The analyzer's actual tutorial preparation starts native young XP at zero,
// without granting a station, combat level, money or gear from progression.
{
  const w = analyzer.prepareWorld({ population: 1, profile: 'young', sourceMode: 'authored', resourceLocationIds: [],
    seedProfile: 'none', progressionMode: 'native', premiumShare: 0 });
  const a = [...w.agents.values()][0], opening = core.runtime.tutorialEndowment({ traits: [], ownerId: a.id, now: core.START });
  assert.deepEqual(a.professionXp, {}); assert.equal(a.xp, 0); assert.equal(a.stationTier, 1); assert.equal(a.tier, 1);
  assert.equal(a.wallet, opening.wallet); assert.deepEqual([...a.inventory], opening.inventory.map(row => [row.id, row.qty]));
  assert.equal(analyzer.progressionSummary(w).openingKinds['young-zero-XP'], 1); core.conservation(w);
}
if (manifest) for (const entry of manifest.files) assert.equal(hash(fs.readFileSync(path.join(ROOT, entry.relative))),
  entry.originalSha256, `Test edited frozen source: ${entry.relative}`);
console.log(JSON.stringify({ ok: true, check: 'reward-world-progression-integration', candidateOnly: !!manifest,
  originalSourcesUnchanged: !!manifest, completedGathers, completedCrafts,
  scope: ['opt-in/fixed compatibility', 'explicit endowed opening', 'native per-profession gates/caps',
    'actual final gathered quantity/premium/herbs', 'pre-return batch work', 'failed preflight no XP',
    'pending/delegated completion and restart once', 'existing COW rollback', 'native tutorial opening'],
  limits: ['station/combat tiers remain declared', 'character level effects/focus unmodeled', 'no progression-driven equipment or cash grant'] }));
