#!/usr/bin/env node
'use strict';

const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const { isDeepStrictEqual } = require('node:util');
const { performance } = require('node:perf_hooks');
const core = require('./reward-world-model');
const activities = require('./reward-world-activities');
const observation = require('./reward-world-observation');
const scenarios = require('./reward-world-scenarios');
const supplyObservation = require('./reward-world-supply-observation');
const sources = require('./reward-world-sources');
const budgetObservation = require('./reward-world-budget-observation');
const budgetAdapter = require('./reward-world-budget');
const intentObservation = require('./reward-world-intent-observation');
// Close lazy actor demand/native order dependencies before source fingerprinting.
require('./reward-world-player-demand');
const ROOT = path.resolve(__dirname, '..');
const DEST = path.join(ROOT, '.tmp/reward-economy-world');
const hash = value => crypto.createHash('sha256').update(value).digest('hex');

function prepareWorld(scenario) {
  const provisional = core.createWorld(scenario);
  if (scenario.profile !== 'young') return provisional;
  const agents = [...provisional.agents.values()].map(agent => {
    const issued = core.runtime.tutorialEndowment({ traits: [], ownerId: agent.id, now: core.START });
    return { id: agent.id, role: agent.role, tier: 1, premium: agent.premium,
      wallet: issued.wallet, inventory: issued.inventory, stationTier: 1, professionTier: 1,
      ...(scenario.stationAccessMode==='native-plots'?{stationRefs:structuredClone(agent.stationRefs)}:{}) };
  });
  // This is an explicit after-issue tutorial endowment, before practice costs.
  // It is never called again when an existing world is restarted or revisited.
  return core.createWorld({ ...scenario, agents });
}

function progressionSummary(world) {
  const result = { mode: world.options.progressionMode || 'fixed', owners: world.agents.size,
    openingKinds: {}, byProfession: {}, stationTiers: {}, combatTiers: {},
    scope: 'Profession XP/access only; station/combat tier stays declared, character level effects/focus remain unmodeled' };
  if(world.options.stationAccessMode==='native-plots'){
    result.stationAccessMode='native-plots';result.stationPlotTiers={};
    for(const plot of Object.values(world.activities?.plots?.plots||{}))if(plot.station)result.stationPlotTiers[plot.buildingTier]=(result.stationPlotTiers[plot.buildingTier]||0)+1;
    result.scope='Profession XP/access; stationTiers is declared actor metadata only, actual access uses referenced native plots, combat tier stays declared; character level effects/focus remain unmodeled';
  }
  if (result.mode !== 'native') return result;
  for (const agent of world.agents.values()) {
    const source = agent.progressionOpening?.source || 'unspecified-saved';
    result.openingKinds[source] = (result.openingKinds[source] || 0) + 1;
    result.stationTiers[agent.stationTier] = (result.stationTiers[agent.stationTier] || 0) + 1;
    result.combatTiers[agent.tier] = (result.combatTiers[agent.tier] || 0) + 1;
    for (const skill of core.catalogs.config.professions.skills) {
      const row = result.byProfession[skill.id] ||= { xp: 0, ownersByMaxTier: [0, 0, 0, 0, 0] };
      const xp = agent.professionXp[skill.id] || 0; row.xp += xp;
      row.ownersByMaxTier[require('../src/server/kromka-tiers').professionMaxTier(core.catalogs.config, xp) - 1]++;
    }
  }
  return result;
}

function outcomeSummary(events) {
  const kinds = {}, reasons = {};
  for (const event of events) {
    const row = kinds[event.kind] ||= { attempts: 0, applied: 0, rejected: 0, replay: 0 };
    row.attempts++;
    if (event.ok === false) {
      row.rejected++; const reason = event.reason || event.error || 'unspecified';
      reasons[reason] = (reasons[reason] || 0) + 1;
    } else if (event.replay) row.replay++; else row.applied++;
  }
  return { kinds, reasons };
}

function collectRequests(total, world) {
  total.complete &&= !world.eventsDropped;
  for (const event of world.events) if (event.kind === 'fulfillment') {
    const tier = world.items.get(event.itemId)?.tier || event.tier;
    const key = `${event.source || 'unclassified'}:T${tier}`;
    const row = total.bySourceTier[key] ||= { requested: 0, fulfilled: 0, stockRequested: 0, stockFulfilled: 0 };
    row.requested += event.requested; row.fulfilled += event.fulfilled;
    if (event.stockRequested !== undefined) {
      row.stockRequested += event.stockRequested; row.stockFulfilled += event.stockFulfilled;
    } else if (['reward', 'supply', 'auction'].includes(event.source)) {
      row.stockRequested += event.requested; row.stockFulfilled += event.fulfilled;
    } else if (event.stockBacked !== false) total.complete = false;
  }
}

function runScenario(scenario, hooks = {}) {
  const started = performance.now();
  let world = prepareWorld(scenario);
  const progressionOpening = progressionSummary(world);
  const supply = supplyObservation.begin(world);
  const budgetObserved = budgetObservation.begin(world);
  const intentObserved = intentObservation.begin(world);
  if (scenario.observation) world.observation = structuredClone(scenario.observation);
  const events = scenarios.schedule(world, scenario);
  let observed = observation.summarize(world), checkpoints = [], outcomes = [];
  const requests = { complete: true, bySourceTier: {},
    meaning: 'Requested units by executed attempt/source/tier; reward, supply and auction units must not be conflated with one another or with players.' };
  for (let hour = 0; hour < scenario.hours; hour++) {
    const online = scenarios.activeIds(world, scenario, hour);
    const reserved = scenarios.reservedIds(events, hour, online);
    core.step(world, { activeIds: online, reservedIds: reserved });
    if (scenario.activities) {
      const applied = activities.applyHour(world, core, { worldActivities: { events, hourIndex: hour } });
      outcomes.push(...applied.events);
    }
    core.conservation(world);
    supplyObservation.observe(world, supply);
    budgetObservation.observe(world, budgetObserved);
    intentObservation.observe(world, intentObserved);
    collectRequests(requests, world);
    observed = observation.summarize(world, observed.history);
    if (world.hour % 24 === 0) {
      const before = core.conservation(world), snapshot = core.snapshot(world);
      const wire = JSON.parse(JSON.stringify(snapshot));
      const restored = core.restore(wire);
      assert.deepEqual(core.conservation(restored), before, 'Checkpoint changed money/items');
      assert.equal(isDeepStrictEqual(JSON.parse(JSON.stringify(core.snapshot(restored))), wire), true,
        'Checkpoint lost owner, instance, receipt or RNG state');
      world = restored;
      if (scenario.observation) world.observation = structuredClone(scenario.observation);
      checkpoints.push({ hour: world.hour, cashGap: before.cash.difference, itemGap: before.items.difference });
    }
    if (hooks.onHour) hooks.onHour(world, observed);
  }
  const custody = core.conservation(world);
  const result = { id: scenario.id, milliseconds: Math.round(performance.now() - started), parameters: scenario,
    opening: { profile: scenario.profile, marks: custody.cash.opening,
      meaning: scenario.profile === 'young'
        ? 'Native tutorial supply issue including actual weapon condition/runtime metadata, before practice consumption; this does not simulate onboarding objectives.'
        : 'Established characters already own their equipment/tools and configured station/profession access.' },
    observation: observed, checkpoints, activities: { scheduled: events.length, ...outcomeSummary(outcomes),
      explicitParticipantLimit: scenario.activityParticipants || 0, coverage: activities.coverage() },
    requests,
    supply: supplyObservation.summarize(world, supply),
    budget: { ...budgetObservation.summarize(world, budgetObserved),
      ...(world.budget ? { coverage: budgetAdapter.coverage(world),
        lastDecision: structuredClone(world.budget.lastDecision) } : {}) },
    conservation: { cash: custody.cash, items: { difference: custody.items.difference,
      productsChecked: Object.keys(custody.items.byItem).length }, treasuryPermission: custody.treasuryPermission,
      runtimeInstances: custody.runtimeInstances },
    stops: [...world.agents.values()].reduce((all, agent) => {
      for (const [reason, count] of Object.entries(agent.stops || {})) all[reason] = (all[reason] || 0) + count;
      return all;
    }, {}),
    completeGameCoverage: false, networkClients: 0, equilibriumProven: false,
    modelCoverage: world.coverage,
    progression: { opening: progressionOpening, final: progressionSummary(world) },
    productionIntents: intentObservation.summarize(world, intentObserved),
    playerDemand: core.playerDemandSummary(world),
    ...(scenario.investmentMode==='bootstrap-t1'?{investment:core.investmentSummary(world)}:{}),
    comparisonToOldCohort: 'Not a paired policy comparison with the old pooled model: individual liquidity, honest component sources, shared node contention and native event order differ. Explicit fresh budget pairs hold these rules fixed.',
    scope: 'Independent wallets/inventories in one modeled market; native operations with explicit scheduled achievements.' };
  const evidenceReasons = [];
  if (!result.requests.complete) evidenceReasons.push('request-events-incomplete');
  if (!result.supply.procurementComplete) evidenceReasons.push('procurement-events-incomplete');
  if (!result.observation.windows['30d'].trade.complete) evidenceReasons.push('executed-trade-events-incomplete');
  if (!result.budget.eventsComplete) evidenceReasons.push('budget-events-incomplete');
  if (result.productionIntents.applicable && !result.productionIntents.eventsComplete)
    evidenceReasons.push('production-intent-events-incomplete');
  if (result.playerDemand.fallback?.observationComplete === false)
    evidenceReasons.push('player-demand-fallback-observation-incomplete');
  result.evidence = { eventsComplete: evidenceReasons.length === 0, reasons: evidenceReasons,
    accountingReconciled: true, meaning: 'Accounting reconciliation does not certify a truncated diagnostic event stream.' };
  if (hooks.returnWorld) result.world = world;
  return result;
}

function sourceHashes(options = {}) {
  const sourceFiles = [...sources.sourceFiles(), ...budgetAdapter.sourceFiles(), ...(options.nativePlots ? core.stationSourceFiles() : [])];
  // Native tutorial issuance lazily loads its VM helper dependencies. Close
  // that read graph before fingerprinting, without issuing any world goods.
  core.runtime.tutorialEndowment({ ownerId: 'source_manifest', now: core.START });
  // Materialize lazy native terrain/resource inputs before taking the first
  // fingerprint. require.cache cannot see data loaded directly with fs.
  if (options.authoredResources) sourceFiles.push(...core.getResourceManifest().sourceFiles);
  const code = Object.keys(require.cache).filter(file => file.startsWith(ROOT + path.sep)
    && !file.includes(`${path.sep}node_modules${path.sep}`));
  const authored = ['server.js', 'package-lock.json', 'data/mutants.json', 'data/artifacts.json', 'data/loot-tables.json',
    'data/economy-recipes.json', 'data/kromka/economy.json', 'data/kromka/items.json',
    'data/kromka/field-recipes.json', 'data/kromka/apocalypse-weapons.json', 'data/kromka/tiers.json',
    'data/kromka/onboarding.json', 'data/generated/kromka/weapon-modifications.json',
    'data/kromka/culinary.json', 'data/kromka/quests.json', 'data/kromka/base-building.json',
    'data/kromka/building-tiers.json', 'data/kromka/clan-bases.json', 'data/kromka/public-events.json',
    'data/kromka/character-progression.json'];
  // Only authored location definitions, never users/saves or simulation files.
  authored.push(...fs.readdirSync(path.join(ROOT, 'data/locations')).filter(file => file.endsWith('.json'))
    .map(file => `data/locations/${file}`));
  const relative = file => path.isAbsolute(file) ? path.relative(ROOT, file).replaceAll(path.sep, '/') : file.replaceAll('\\', '/');
  return Object.fromEntries([...new Set([...code.map(relative), ...sourceFiles.map(relative),
    ...authored])].filter(file => fs.existsSync(path.join(ROOT, file))).sort()
    .map(file => [file, hash(fs.readFileSync(path.join(ROOT, file)))]));
}

function main() {
  const suite = process.argv.find(arg => arg.startsWith('--suite='))?.slice(8) || 'standard';
  const budgetMode = process.argv.find(arg => arg.startsWith('--budget='))?.slice(9);
  const progressionMode = process.argv.find(arg => arg.startsWith('--progression='))?.slice(14);
  const clockMode = process.argv.find(arg => arg.startsWith('--clock='))?.slice(8);
  const referenceMode = process.argv.find(arg => arg.startsWith('--reference='))?.slice(12);
  const intentMode = process.argv.find(arg => arg.startsWith('--intents='))?.slice(10);
  const demandMode = process.argv.find(arg => arg.startsWith('--demand='))?.slice(9);
  const demandHours = process.argv.find(arg => arg.startsWith('--demand-hours='))?.slice(15);
  const demandPollSeconds = process.argv.find(arg => arg.startsWith('--demand-poll-seconds='))?.slice(22);
  const fallbackMode = process.argv.find(arg => arg.startsWith('--demand-fallback='))?.slice('--demand-fallback='.length);
  const patienceSeconds = process.argv.find(arg => arg.startsWith('--demand-patience-seconds='))?.slice('--demand-patience-seconds='.length);
  const duration = (value, factor, label) => {
    assert.ok(typeof value === 'string' && /^[1-9]\d*$/.test(value), label);
    const milliseconds = Number(value) * factor;
    assert.ok(Number.isSafeInteger(milliseconds) && milliseconds > 0, label);
    return milliseconds;
  };
  if (demandMode) assert.ok(['legacy', 'funded'].includes(demandMode), 'Unknown player demand mode');
  const demandOptions = {};
  if (demandMode === 'funded') {
    demandOptions.demandBidDurationMs = duration(demandHours, core.HOUR, 'Funded demand requires explicit positive --demand-hours');
    demandOptions.demandPollMs = duration(demandPollSeconds, 1000, 'Funded demand requires explicit positive --demand-poll-seconds');
    assert.ok(core.economy.auctions.rules.durationChoicesMs.includes(demandOptions.demandBidDurationMs), 'Unsupported native demand duration');
    assert.ok(demandOptions.demandPollMs <= core.HOUR, 'Demand poll exceeds personal scheduler horizon');
  } else assert.ok(demandHours === undefined && demandPollSeconds === undefined, 'Demand timing requires --demand=funded');
  if (fallbackMode !== undefined) {
    assert.equal(demandMode, 'funded', 'Fallback policy requires --demand=funded');
    assert.ok(['wait-only', 'self-supply'].includes(fallbackMode), 'Unknown demand fallback mode');
    demandOptions.demandFallbackMode = fallbackMode;
  }
  if (patienceSeconds !== undefined || fallbackMode === 'self-supply') {
    assert.ok(fallbackMode !== undefined, 'Explicit patience requires an explicit fallback policy');
    demandOptions.demandPatienceMs = duration(patienceSeconds, 1000, 'Self supply requires explicit positive --demand-patience-seconds');
    assert.ok(demandOptions.demandPatienceMs <= core.HOUR, 'Demand patience exceeds personal scheduler horizon');
  }
  if (budgetMode) assert.ok(['authored', 'native'].includes(budgetMode), 'Unknown budget mode');
  if (progressionMode) assert.ok(['fixed', 'native'].includes(progressionMode), 'Unknown progression mode');
  if (clockMode) assert.ok(['event-only', 'native'].includes(clockMode), 'Unknown clock mode');
  if (referenceMode) assert.ok(['authored', 'native'].includes(referenceMode), 'Unknown reference mode');
  if (intentMode) assert.ok(['legacy', 'persistent'].includes(intentMode), 'Unknown intent mode');
  const requested = scenarios.definitions(suite).map(row => ({ ...row,
    ...(budgetMode ? { budgetMode } : {}), ...(progressionMode ? { progressionMode } : {}),
    ...(clockMode ? { clockMode } : {}), ...(referenceMode ? { referenceMode } : {}),
    ...(intentMode ? { intentMode } : {}), ...(demandMode ? { demandMode, ...demandOptions } : {}) }));
  if (suite === 'regulation') assert.equal(budgetMode, undefined, 'Preserve both controller comparison modes');
  assert.ok(requested.every(row => row.progressionMode !== 'native' || row.sourceMode === 'authored'),
    'Native progression needs authored sources; sourceMode is not silently changed');
  if (demandMode === 'funded') assert.ok(requested.every(row => row.sourceMode === 'authored'
    && (row.strategyMode ?? 'maintained') === 'maintained' && row.budgetMode === 'native'
    && row.clockMode === 'native' && row.intentMode === 'persistent'),
    'Funded demand requires authored maintained actors, native budget/clock and persistent intents');
  if (!process.argv.includes('--run')) {
    console.log(JSON.stringify({ runRequired: '--run', suite, scenarios: requested,
      assumptions: scenarios.assumptions, activityCoverage: activities.coverage() }, null, 2)); return;
  }
  const output = process.argv.find(arg => arg.startsWith('--out='))?.slice(6)
    || `individual-world-${suite}-${new Date().toISOString().replace(/[:.]/g, '-')}.json`;
  assert.ok(/^[a-zA-Z0-9_.-]+\.json$/.test(output) && !output.includes('..'), 'Use a report filename');
  fs.mkdirSync(DEST, { recursive: true });
  const file = path.join(DEST, output);
  assert.ok(!fs.existsSync(file), 'Preserve previous evidence; choose a new output filename');
  const hashes = sourceHashes({ authoredResources: requested.some(row => row.sourceMode === 'authored'), nativePlots: requested.some(row=>row.stationAccessMode==='native-plots') }), started = performance.now();
  const report = { schema: 'roa.individualWorldEconomy.v3', status: 'running', finalEvidence: false,
    node: process.versions.node, suite, sourceHashes: hashes, scenarios: [], comparisons: [],
    supplyGraph: ['supply', 'calibration', 'strategy', 'regulation'].includes(suite) ? sources.graph() : undefined,
    assumptions: scenarios.assumptions, productionRetuned: false, oldCohortResultsReused: false,
    fullGameCoverage: false, networkClients: 0, equilibriumProven: false };
  const save = () => fs.writeFileSync(file, JSON.stringify(report, null, 2) + '\n');
  function stable() {
    const after = sourceHashes({ authoredResources: requested.some(row => row.sourceMode === 'authored'), nativePlots: requested.some(row=>row.stationAccessMode==='native-plots') });
    const changed = [...new Set([...Object.keys(hashes), ...Object.keys(after)])]
      .filter(name => hashes[name] !== after[name]);
    if (changed.length) { report.sourceChangedDuringRun = changed; throw new Error(`Sources changed: ${changed.join(', ')}`); }
  }
  save();
  try {
    for (const scenario of requested) {
      stable(); console.log(JSON.stringify({ started: scenario.id, population: scenario.population, hours: scenario.hours }));
      const result = runScenario(scenario, process.argv.includes('--progress') ? {
        onHour: world => { if (world.hour % 8 === 0) console.log(JSON.stringify({ progress: scenario.id,
          hour: world.hour, hours: scenario.hours })); }
      } : {}); stable(); report.scenarios.push(result); save();
      console.log(JSON.stringify({ completed: scenario.id, milliseconds: result.milliseconds,
        money: result.conservation.cash, stops: result.stops, activities: result.activities.kinds }));
    }
    const zero = report.scenarios.find(row => row.id === 'ten-premium-zero');
    const all = report.scenarios.find(row => row.id === 'ten-premium-all');
    if (zero && all) report.comparisons.push({ id: 'premium-zero-vs-all',
      ...observation.compare(zero.observation, all.observation),
      meaning: 'Two sensitivity scenarios; role/demographic/attendance assumptions match, realized decisions may diverge.' });
    for (const pairId of new Set(requested.map(row => row.pairId).filter(Boolean))) {
      const baseline = report.scenarios.find(row => row.parameters.pairId === pairId && row.parameters.sourceMode === 'legacy-v3');
      const authored = report.scenarios.find(row => row.parameters.pairId === pairId && row.parameters.sourceMode === 'authored');
      if (baseline && authored) report.comparisons.push({ id: pairId,
        baselineId: baseline.id, authoredId: authored.id,
        ...observation.compare(baseline.observation, authored.observation),
        completedHunts: { baseline: baseline.supply.completedHunts, authored: authored.supply.completedHunts },
        meaning: 'Fresh same-parameter source modes; native resource timing, source adapters and base-XP parity differ. This is model sensitivity, not a policy retune or proof of equilibrium.' });
    }
    for (const group of new Set(requested.map(row => row.comparisonGroup).filter(Boolean))) {
      const rows = report.scenarios.filter(row => row.parameters.comparisonGroup === group);
      const pair = (id, baseline, changed, meaning) => {
        assert.ok(baseline && changed, `Incomplete calibration pair ${id}`);
        report.comparisons.push({ id, baselineId: baseline.id, changedId: changed.id,
          ...observation.compare(baseline.observation, changed.observation),
          completedHunts: { baseline: baseline.supply.completedHunts, changed: changed.supply.completedHunts },
          meaning });
      };
      for (const seedProfile of ['none', 'finite']) pair(`${group}-${seedProfile}-premium`,
        rows.find(row => row.parameters.seedProfile === seedProfile && row.parameters.premiumShare === 0),
        rows.find(row => row.parameters.seedProfile === seedProfile && row.parameters.premiumShare === 1),
        'Same starting market, owners and access; personal premium changes reward/production rules and may change subsequent choices. This is a sensitivity experiment.');
      for (const premiumShare of [0, 1]) pair(`${group}-p${premiumShare}-opening-stock`,
        rows.find(row => row.parameters.seedProfile === 'none' && row.parameters.premiumShare === premiumShare),
        rows.find(row => row.parameters.seedProfile === 'finite' && row.parameters.premiumShare === premiumShare),
        'Only finite initial stock differs. Finite bootstrap is not evidence of a market developed by players or of recurring supply.');
    }
    for (const pairId of new Set(requested.map(row => row.strategyPairId).filter(Boolean))) {
      const rows = report.scenarios.filter(row => row.parameters.strategyPairId === pairId);
      const baseline = rows.find(row => row.parameters.strategyMode === 'baseline');
      const maintained = rows.find(row => row.parameters.strategyMode === 'maintained');
      assert.ok(baseline && maintained, `Incomplete strategy pair ${pairId}`);
      report.comparisons.push({ id: `${pairId}-strategy`, baselineId: baseline.id, changedId: maintained.id,
        ...observation.compare(baseline.observation, maintained.observation),
        completedHunts: { baseline: baseline.supply.completedHunts, maintained: maintained.supply.completedHunts },
        secondDayHunts: Object.fromEntries([['baseline', baseline], ['maintained', maintained]].map(([id, row]) =>
          [id, row.supply.hourly.filter(hour => hour.hour > 24).reduce((sum, hour) => sum + hour.completedHunts, 0)])),
        meaning: 'Fresh same-parameter strategy sensitivity in the current shared native adapter. Opening endowments, data and schedules match; subsequent RNG consumption and choices may diverge. This is not an effect of retuned game coefficients.' });
    }
    for (const pairId of new Set(requested.map(row => row.budgetPairId).filter(Boolean))) {
      const rows = report.scenarios.filter(row => row.parameters.budgetPairId === pairId);
      const authored = rows.find(row => row.parameters.budgetMode === 'authored');
      const native = rows.find(row => row.parameters.budgetMode === 'native');
      assert.ok(authored && native, `Incomplete controller pair ${pairId}`);
      report.comparisons.push({ id: `${pairId}-budget`, baselineId: authored.id, changedId: native.id,
        ...observation.compare(authored.observation, native.observation),
        completedHunts: { authored: authored.supply.completedHunts, native: native.supply.completedHunts },
        meaning: 'Fresh maintained actors with identical profession and station rules; native controller uses accepted costs and the reconciled modeled source set. This does not prove price stability or player retention.' });
    }
    stable(); report.status = 'complete'; report.sourceStable = true;
    report.eventIncompleteScenarios = report.scenarios.filter(row => !row.evidence.eventsComplete).map(row => row.id);
    report.finalEvidence = report.eventIncompleteScenarios.length === 0;
  } catch (error) { report.status = 'failed'; report.error = error.stack; throw error; }
  finally { report.milliseconds = Math.round(performance.now() - started); save(); }
  console.log(JSON.stringify({ report: file, status: report.status, scenarios: report.scenarios.length,
    milliseconds: report.milliseconds, finalEvidence: report.finalEvidence }));
}
if (require.main === module) main();
module.exports = { prepareWorld, runScenario, progressionSummary, outcomeSummary, collectRequests, sourceHashes, main };
