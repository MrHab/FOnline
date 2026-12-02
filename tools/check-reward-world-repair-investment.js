'use strict';

// New-plan acceptance only. Run in the explicitly prepared physical fixture;
// no old 24h/72h matrices or production accounts/data are used. This file is
// canonical-import compatible after an eventual reviewed promotion.
const assert = require('node:assert/strict');
const fs = require('node:fs'), path = require('node:path'), Module = require('node:module');
const investmentModule = require('./reward-world-station-investment');
const createInvestment = investmentModule.createAdapter;
let investment;
investmentModule.createAdapter = options => (investment = createInvestment(options));
const core = require('./reward-world-model');
const activities = require('./reward-world-activities');
const nativeAuction = require('../src/server/faction-market');
const nativePlots = require('../src/server/crafting-plots');
const tiers = require('../src/server/kromka-tiers');
const { createProgressionAdapter } = require('./reward-world-progression');
const ROOT = path.resolve(__dirname, '..'), HOUR = core.HOUR, POLL = 60000;
const wire = world => JSON.parse(JSON.stringify(core.snapshot(world)));
const owner = world => world.agents.get('founder');
const qty = (world, sku) => owner(world).inventory.get(sku) || 0;
const policy = () => { assert(investment); return investment; };
const TARGETS = ['tool_bench', 'chem_station', 'ammo_bench', 'repair_bench'];
function exact(world) {
  const value = core.conservation(world);
  assert.equal(value.cash.difference, 0); assert.equal(value.items.difference, 0);
  assert.equal(value.runtimeInstances.duplicates, 0); return value;
}
function fixture(input = {}) {
  const plan = Object.hasOwn(input, 'plan') ? input.plan : 'repair-chain-v1';
  const world = core.createWorld({ sourceMode: 'authored', strategyMode: 'maintained', progressionMode: 'native',
    intentMode: 'persistent', clockMode: 'native', referenceMode: 'native', budgetMode: 'native',
    stationAccessMode: 'native-plots', plotBudgetMode: 'native', budgetMarketHubLocationId: 'settlement',
    seedProfile: 'finite', premiumShare: 0, resourceLocationIds: ['settlement'], seed: 17,
    investmentMode: 'bootstrap-t1', ...(plan === undefined ? {} : { investmentPlan: plan }),
    investmentFounderId: 'founder', investmentCityLocationId: 'settlement',
    investmentMaxOwnCash: input.cap ?? 1000, investmentPollMs: POLL,
    agents: [{ id: 'founder', role: 'producer', tier: 1, professionTier: 1, wallet: 1000, premium: false,
      // Finite personal field-repair witness supplies are present at opening;
      // the investment policy cannot buy extra combat supplies through its cap.
      inventory: [{ id: 'pickaxe', qty: 1 }, { id: 'axe', qty: 1 },
        { id: 'pistol', qty: 1, condition: 1 }, { id: 'ammo9', qty: 100 }, { id: 'medkit', qty: 1 }] }] });
  exact(world); return world;
}
function seed(world, bound = 30) {
  const wanted = world.investment.purchases;
  for (let n = 0; n < bound; n++) {
    const result = policy().act(world, 'founder');
    if (!result.ok) return result;
    if (Object.entries(wanted).every(([sku]) => world.investment.purchases[sku].qty === ({ metalBar: 5, chemicals: 16, medicine: 4, electronics: 3 })[sku])) return result;
  }
  assert.fail('Bounded actual seed purchases did not finish');
}
function job(world) { return core.step(world, world.phaseState ? { maxEvents: 1 } : { activeIds: ['founder'], maxEvents: 1 }); }
function until(world, predicate, bound = 20000) {
  for (let n = 0; n < bound; n++) { if (predicate(world)) return world; job(world); }
  assert.fail(`Bounded native actions did not reach target: ${JSON.stringify(policy().summary(world))}`);
}
function unchangedRefs(world, refs) {
  for (const key of ['book', 'budget', 'activities', 'investment', 'pendingActions', 'phaseState']) assert.equal(world[key], refs[key]);
  assert.equal(owner(world), refs.actor); assert.equal(world.phaseState?.queue, refs.queue);
}
function refsOf(world) { return { ...Object.fromEntries(['book', 'budget', 'activities', 'investment', 'pendingActions', 'phaseState'].map(key => [key, world[key]])), actor: owner(world), queue: world.phaseState?.queue }; }
function snapshotExact(world) { const saved = wire(world); assert.deepEqual(wire(core.restore(saved)), saved); return saved; }
function checkpoint(world, name) {
  const arg = process.argv.find(value => value.startsWith('--checkpoint-dir=')); if (!arg) return;
  const dir = path.resolve(arg.slice('--checkpoint-dir='.length));
  assert(dir.startsWith(ROOT + path.sep), 'Checkpoints must be outputs inside this physical fixture');
  assert(/^[a-z0-9-]+$/u.test(name)); fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, name + '.json'), JSON.stringify(wire(world)) + '\n', { flag: 'wx' });
}
function baselineFactory(file) {
  const actual = path.resolve(file), module = new Module(path.join(ROOT, 'tools/reward-world-station-investment.baseline.js'), require.main);
  module.filename = path.join(ROOT, 'tools/reward-world-station-investment.baseline.js');
  module.paths = Module._nodeModulePaths(path.join(ROOT, 'tools'));
  module._compile(fs.readFileSync(actual, 'utf8'), module.filename);
  return module.exports.createAdapter;
}
// This focused helper schedules only already-admitted native pending actions.
// It replaces no accepted child and changes no financial/item state. Ordinary
// automatic producer jobs are excluded after the construction proof, so they
// cannot purchase or sell supplies between the explicit kit/cost witnesses.
function reserveManualPhase(world) {
  assert.equal(Object.keys(world.pendingActions).length, 0);
  if (!world.phaseState) core.step(world, { activeIds: ['founder'], reservedIds: ['founder'], maxEvents: 0 });
  const p = world.phaseState;
  p.queue = p.queue.filter(row => row.agentId !== 'founder' || row.complete);
  if (!p.reservedIds.includes('founder')) p.reservedIds.push('founder');
  p.queue.sort((a, b) => a.at - b.at || a.order - b.order);
}
function nativeAction(world, call) {
  reserveManualPhase(world);
  const result = call();
  assert(result.pending, result.reason || result.error || 'Expected an actual native pending action');
  const child = world.pendingActions.founder;
  world.phaseState.queue.push({ at: child.finishAt, order: ++world.phaseState.order, agentId: 'founder',
    round: world.options.maxActionsPerHour, complete: true });
  world.phaseState.queue.sort((a, b) => a.at - b.at || a.order - b.order);
  return child;
}
function finishManual(world) { until(world, w => !w.pendingActions.founder, 1000); }
function flow(world, sku, head) { return world.book.itemFlows?.byItem?.[sku]?.[head] || 0; }
function run() {
  const groups = [];
  const pass = (name, facts = {}) => { groups.push({ name, ...facts }); console.log(`PASS ${groups.length}: ${name}`); };
  const baselineArg = process.argv.find(value => value.startsWith('--baseline='));
  const resumeArg = process.argv.find(value => value.startsWith('--resume-after='));
  const resumeAfter = resumeArg ? Number(resumeArg.slice('--resume-after='.length)) : 0;
  assert([0, 2, 5].includes(resumeAfter), 'Only the explicitly preserved group continuations are supported');
  let legacy;
  if (!resumeAfter) {
  legacy = fixture({ plan: undefined });
  assert.equal(legacy.investment.targets.length, 3); assert(!Object.hasOwn(legacy.investment, 'planId'));
  assert(!Object.hasOwn(legacy.investment, 'planVersion'));
  if (baselineArg) {
    const factory = baselineFactory(baselineArg.slice('--baseline='.length));
    const old = core.restore(wire(legacy)); delete old.investment;
    const original = factory({ api: core }); original.initialize(old); original.restore(old);
    assert.deepEqual(wire(old), wire(legacy)); assert.deepEqual(original.summary(old), policy().summary(legacy));
  }
  assert(seed(legacy).ok); assert.equal(legacy.investment.grossDebited, 421);
  snapshotExact(legacy); exact(legacy);
  pass('default three-target initialization/strict shape/seed remains unchanged', { actualSeedPaid: 421, preservedBaselineCompared: !!baselineArg });
  }

  const world = fixture(), initial = wire(world), projectId = world.investment.id;
  if (!resumeAfter) {
  assert.notEqual(projectId, legacy.investment.id);
  assert.equal(world.investment.planId, 'repair-chain-v1'); assert.equal(world.investment.planVersion, 1);
  assert.deepEqual(world.investment.targets.map(row => row.station), TARGETS);
  assert.deepEqual(Object.keys(world.investment.purchases), ['metalBar', 'chemicals', 'medicine', 'electronics']);
  snapshotExact(world);
  for (const mutate of [
    s => { s.investment.planId = 'repair-chain-v2'; }, s => { s.investment.planVersion = 2; },
    s => { delete s.investment.planId; }, s => { delete s.options.investmentPlan; },
    s => { s.investment.targets.pop(); }, s => { delete s.investment.purchases.electronics; },
    s => { s.investment.purchases.electronics.qty = 4; }
  ]) { const saved = structuredClone(initial); mutate(saved); assert.throws(() => core.restore(saved), /Investment|investment/); }
  assert.throws(() => fixture({ plan: 'unknown-plan' }), /investment plan/i);
  const upgradedOld = wire(legacy); upgradedOld.options.investmentPlan = 'repair-chain-v1';
  assert.throws(() => core.restore(upgradedOld), /Investment|investment/);
  pass('explicit saved plan/version and separate project identity cannot reopen old plan');
  } else {
    groups.push({ name: 'default three-target initialization/strict shape/seed remains unchanged', reused: true, executedThisAttempt: false },
      { name: 'explicit saved plan/version and separate project identity cannot reopen old plan', reused: true, executedThisAttempt: false });
    console.log('REUSED first 2 preserved groups; current fresh world reconstruction is setup only');
  }

  const opening = world.openingMarks, issued = world.cash.externalIssued, books = Object.keys(world.activities?.plots?.plots || {}).length;
  if (resumeAfter < 3) {
  const electronics = nativeAuction.bookSide(world.auction, 'electronics', 'sell', world.now);
  assert(electronics.some(row => row.ownerCharacterId === 'system_bootstrap' && row.price === 23 && row.qty >= 3));
  assert(seed(world).ok); assert.equal(world.investment.grossDebited, 490); assert.equal(owner(world).wallet, 510);
  assert.equal(world.investment.purchases.electronics.qty, 3); assert.equal(world.investment.purchases.electronics.paid, 69);
  assert.equal(policy().retainedQty(world, 'founder', 'electronics'), 3);
  assert.equal(Object.keys(world.activities?.plots?.plots || {}).length, books);
  assert.equal(owner(world).stationRefs.repair_bench, undefined); assert.equal(world.openingMarks, opening);
  assert.equal(world.cash.externalIssued, issued);
  for (const operation of [
    () => core.list(world, 'founder', 'electronics', 1, 23),
    () => core.consumeItems(world, 'founder', [{ id: 'electronics', qty: 1 }], 'unrelated'),
    () => core.destroyItems(world, 'founder', [{ id: 'electronics', qty: 1 }], 'unrelated')
  ]) {
    const before = wire(world), refs = refsOf(world);
    assert.equal(operation().reason, 'investment-material-reserved'); assert.deepEqual(wire(world), before);
    // The existing ordinary refusal envelope may publish equal COW book and
    // sidecars. Canonical owner/phase refs and the complete wire stay exact.
    assert.equal(owner(world), refs.actor); assert.equal(world.phaseState, refs.phaseState);
    assert.equal(world.phaseState?.queue, refs.queue);
  }
  snapshotExact(world); exact(world);
  pass('actual finite electronics purchase and protection before any construction', { seedPaid: 490, electronicsQty: 3, electronicsPaid: 69 });
  } else {
    const result = seed(world); if (!result.ok) throw Error('Setup seed reconstruction failed: ' + result.reason);
    groups.push({ name: 'actual finite electronics purchase and protection before any construction', reused: true, executedThisAttempt: false });
  }

  if (resumeAfter < 4)
  {
    const missing = fixture();
    assert(core.transaction(missing, draft => {
      for (const order of nativeAuction.bookSide(draft.auction, 'electronics', 'sell', draft.now))
        assert(nativeAuction.cancelOrder(draft.auction, order.id, order.ownerCharacterId, draft.now).ok);
      return { ok: true };
    }).ok);
    assert.equal(nativeAuction.bookSide(missing.auction, 'electronics', 'sell', missing.now).length, 0);
    const result = seed(missing); assert.equal(result.reason, 'investment-missing-offer:electronics');
    assert.equal(missing.investment.grossDebited, 421); assert.equal(qty(missing, 'electronics'), 0);
    assert.equal(missing.investment.metrics.bids, 0); assert.equal(missing.investment.id, projectId);
    snapshotExact(missing); exact(missing);
    const capped = fixture({ cap: 60 }); assert.match(seed(capped).reason, /own-cash-unavailable/);
    assert.equal(capped.investment.grossDebited, 52); assert.equal(qty(capped, 'metalBar'), 4);
    assert.equal(qty(capped, 'electronics'), 0); assert.equal(owner(capped).wallet, 948);
    assert.equal(capped.investment.maxOwnCash, 60); snapshotExact(capped); exact(capped);
    pass('missing finite offer/cash refuse without substitution, issue or cap reset');
  } else {
    groups.push({ name: 'missing finite offer/cash refuse without substitution, issue or cap reset', reused: true, executedThisAttempt: false });
  }

  if (resumeAfter < 5) {
  until(world, w => w.pendingActions.founder?.kind === 'gather');
  const firstChild = world.pendingActions.founder.investment.actionId, savedPending = snapshotExact(world), restarted = core.restore(savedPending);
  until(world, w => w.pendingActions.founder?.investment?.actionId !== firstChild);
  until(restarted, w => w.pendingActions.founder?.investment?.actionId !== firstChild);
  assert.deepEqual(wire(restarted), wire(world)); exact(world);
  const corruptChild = structuredClone(savedPending); corruptChild.pendingActions.founder.investment.projectId = 'another_project';
  assert.throws(() => core.restore(corruptChild), /pending/i);
  pass('new-plan native gather pending JSON completion is exact and owner/project bound');
  } else {
    groups.push({ name: 'new-plan native gather pending JSON completion is exact and owner/project bound', reused: true, executedThisAttempt: false });
    console.log('REUSED groups3-5; seed/gather/tool actions below are necessary setup reconstruction, not a repeated proof');
  }

  until(world, w => w.investment.targets[0].status === 'built');
  checkpoint(world, 'tool-built-before-refine-check');
  assert.equal(world.investment.grossDebited, 590);
  snapshotExact(world);
  {
    const missingRecipe = core.restore(wire(world)), recipe = core.recipes.get('metalBar');
    const beforeCash = owner(missingRecipe).wallet, beforeGoods = [...owner(missingRecipe).inventory];
    core.recipes.delete('metalBar');
    try { assert.equal(policy().act(missingRecipe, 'founder').reason, 'investment-native-refining-recipe-missing'); }
    finally { core.recipes.set('metalBar', recipe); }
    assert.equal(owner(missingRecipe).wallet, beforeCash); assert.deepEqual([...owner(missingRecipe).inventory], beforeGoods);
    assert.equal(missingRecipe.investment.metrics.builds, 1); exact(missingRecipe);
  }
  until(world, w => w.pendingActions.founder?.kind === 'craft');
  checkpoint(world, 'refine-pending');
  const refined = world.pendingActions.founder;
  assert.equal(refined.args.id, 'metalBar'); assert.equal(refined.args.options.batches, 14);
  assert(qty(world, 'ore') >= 28);
  assert.equal(world.investment.metrics.gatheredQty, qty(world, 'ore') + qty(world, 'wood') + 10);
  assert(world.investment.metrics.gatheredQty >= 38, 'Require full gross bill; native bonus yield may overshoot the final needed unit');
  const barRecipe = core.recipes.get('metalBar'), kitRecipe = core.recipes.get('repairKit');
  assert.equal(barRecipe.tier, 1); assert.equal(kitRecipe.tier, 0, 'Repair kit raw recipe is untiered; native access below must still require T1');
  assert.equal(tiers.requiredStationTier(core.catalogs.config, kitRecipe), 1);
  assert.equal(kitRecipe.profession || '', '');
  assert.deepEqual(kitRecipe.inputs, { ore: 2, wood: 2 }); assert.equal(kitRecipe.workSeconds, 2);
  const progression = createProgressionAdapter({ tierConfig: core.catalogs.config, items: core.catalogs.itemCatalog.items,
    recipes: core.catalogs.recipeCatalog.recipes, harvestXp: core.runtime.harvestXp });
  for (const recipe of [barRecipe, kitRecipe]) {
    const access = progression.access({ professionXp: {}, recipeId: recipe.id, stationCraftMaxTier: 1 });
    assert.equal(access.requiredLevel, 0); assert.equal(access.professionAllowed, true); assert.equal(access.allowed, true);
  }
  snapshotExact(world);
  const refineId = refined.investment.actionId;
  until(world, w => w.pendingActions.founder?.investment?.actionId !== refineId);
  assert.equal(world.investment.metrics.craftedQty, 14); assert.equal(world.investment.grossDebited, 590);
  until(world, w => w.investment.targets.slice(1).every(row => row.status === 'bidding'));
  assert.equal(world.investment.metrics.bids, 4); assert.equal(world.investment.grossDebited, 890);
  assert.equal(new Set(world.investment.targets.slice(1).map(row => row.bidAt)).size, 1);
  assert.equal(qty(world, 'electronics'), 3); snapshotExact(world); exact(world);
  checkpoint(world, 'second-wave-bidding');
  pass('one real tool enables 14 bars/28 raw ore and three bids in the second wave', { rawGathered: world.investment.metrics.gatheredQty, minimumRawRequirement: 38, craftedBars: 14, gross: 890,
    repairRecipeRawTier: kitRecipe.tier, effectiveStationTier: 1, requiredProfessionLevel: 0,
    professionNegative: 'not-applicable: T1 native requirement is zero; no existing T2 gate rerun' });

  until(world, w => w.investment.targets.slice(0, 3).every(row => row.status === 'built') && w.investment.targets[3].status === 'leased');
  checkpoint(world, 'repair-leased-before-fourth-build');
  {
    const before = wire(world), refs = refsOf(world), original = activities.applyHour; let reached = false;
    activities.applyHour = function(draft, api, scenario) {
      const result = original(draft, api, scenario);
      if (scenario.worldActivities.events.some(row => row.kind === 'plotBuild' && row.station === 'repair_bench')) {
        reached = true; assert.equal(draft.activities.plots.plots[draft.investment.targets[3].plotId].station, 'repair_bench');
        throw Error('repair-fourth-build-after-native-domain-fault');
      }
      return result;
    };
    try { const failed = policy().act(world, 'founder'); assert.equal(failed.ok, false); assert.match(failed.error, /repair-fourth-build-after-native-domain-fault/); }
    finally { activities.applyHour = original; }
    assert(reached); assert.deepEqual(wire(world), before); unchangedRefs(world, refs);
    const retry = core.restore(before); assert(policy().act(world, 'founder').ok); assert(policy().act(retry, 'founder').ok);
    assert.deepEqual(wire(retry), wire(world));
  }
  until(world, w => w.investment.status === 'completed');
  assert.equal(world.investment.id, projectId); assert.equal(world.investment.metrics.builds, 4);
  assert.equal(world.investment.metrics.bids, 4); assert.equal(world.investment.grossDebited, 890);
  assert.equal(owner(world).wallet, 110); assert.equal(world.openingMarks, opening); assert.equal(world.cash.externalIssued, issued);
  assert.equal(qty(world, 'electronics'), 0); assert(core.resolveStation(world, 'founder', 'repairKit').ok);
  const repair = world.investment.targets[3], nativePlot = world.activities.plots.plots[repair.plotId];
  assert.deepEqual(nativePlot.stationCost, nativePlots.stationBuildCost(world.economy.plots, 'repair_bench'));
  assert(world.activities.receipts[repair.buildReceiptId]); assert.equal(repair.buildReceiptId.startsWith('event:'), true);
  snapshotExact(world); exact(world);
  checkpoint(world, 'four-built');
  const construction = { completedAt: world.now, elapsedMs: world.now - world.investment.openedAt,
    grossDebited: world.investment.grossDebited, originalCap: world.investment.maxOwnCash,
    ownerWallet: owner(world).wallet, targets: world.investment.targets.map(row => ({ station: row.station, bidAt: row.bidAt, builtAt: row.builtAt })) };
  pass('fourth actual native build late fault rolls back; JSON retry consumes exact bill once', construction);

  // The post-project use proof has no fabricated kit/materials. Gather the
  // ordinary recipe inputs from existing shared regenerated native nodes.
  for (const [sku, needed] of Object.entries(kitRecipe.inputs)) while (qty(world, sku) < needed) {
    nativeAction(world, () => core.gather(world, 'founder', sku)); finishManual(world);
  }
  const kitsBefore = qty(world, 'repairKit'), craftedBefore = flow(world, 'repairKit', 'crafted'), workBeforeCraft = owner(world).workedMs;
  checkpoint(world, 'kit-inputs-held');
  const craftChild = nativeAction(world, () => core.craft(world, 'founder', 'repairKit'));
  assert.equal(craftChild.kind, 'craft'); assert.equal(craftChild.milliseconds, 2000); snapshotExact(world); finishManual(world);
  assert.equal(qty(world, 'repairKit'), kitsBefore + 1); assert.equal(flow(world, 'repairKit', 'crafted'), craftedBefore + 1);
  assert.equal(owner(world).workedMs - workBeforeCraft, 2000);
  checkpoint(world, 'kit-crafted-before-hunt');
  const beforeHunt = { ammo: qty(world, 'ammo9'), medkit: qty(world, 'medkit'), kits: qty(world, 'repairKit'),
    worked: owner(world).workedMs, consumed: flow(world, 'repairKit', 'consumed'), head: owner(world).huntHead,
    condition: owner(world).conditions.get('pistol')[0].c };
  assert.equal(beforeHunt.condition, 1); const route = core.runtime.route('dustling', 1, 'pve', 'pistol');
  const child = nativeAction(world, () => core.hunt(world, 'founder', { species: 'dustling', tier: 1, mode: 'pve' }));
  assert.equal(child.kind, 'hunt'); snapshotExact(world); checkpoint(world, 'hunt-pending'); finishManual(world);
  assert.equal(qty(world, 'repairKit'), beforeHunt.kits - 1); assert.equal(flow(world, 'repairKit', 'consumed'), beforeHunt.consumed + 1);
  assert.equal(qty(world, 'ammo9'), beforeHunt.ammo - route.shotsPerKill); assert.equal(qty(world, 'medkit'), beforeHunt.medkit - 1);
  assert.equal(owner(world).workedMs - beforeHunt.worked, Math.ceil(HOUR / world.options.killsPerHour));
  assert.equal(owner(world).huntHead, beforeHunt.head + 1); assert(owner(world).conditions.get('pistol')[0].c > beforeHunt.condition);
  assert.equal(world.cash.bySource['repair-service']?.burned || 0, 0);
  assert.equal(world.investment.grossDebited, 890); snapshotExact(world); exact(world);
  pass('real repairKit crafted then consumed by ordinary native field repair with declared opening hunt supplies', {
    kitCrafted: 1, kitConsumed: 1, ammoConsumed: route.shotsPerKill, medkitConsumed: 1,
    fieldRepair: true, cashRepairServiceUsed: false, huntMilliseconds: child.milliseconds });
  const result = { status: 'pass', groups: groups.length, groupsExecutedThisAttempt: groups.filter(row => !row.reused).length,
    groupsReused: groups.filter(row => row.reused).length, results: groups, cashItemGaps: 0, runtimeDuplicates: 0,
    gameCoefficientsChanged: false, baselineMatricesReusedOrRun: false,
    scope: 'One new explicit same-cap repair construction and physical kit-use proof; finite native opening offers and separate declared opening combat supplies; not sustainability/profit/equilibrium' };
  console.log(JSON.stringify(result)); return result;
}
if (require.main === module) run();
module.exports = { run, fixture };
