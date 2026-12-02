#!/usr/bin/env node
'use strict';

// Fresh paired cohorts on one loaded model. Historical report files are never
// inputs. Reservations authorize existing backing; no new goods/money/sinks.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { performance } = require('node:perf_hooks');
const model = require('./simulate-reward-economy');
const reward = require('../src/server/reward-market');
const ROOT = path.resolve(__dirname, '..');
const diagnosticOnly = process.argv.includes('--diagnostic');
const populations = (process.argv.find(arg => arg.startsWith('--populations=')) || '--populations=100,1000')
  .split('=')[1].split(',').map(Number);
assert.ok(populations.length > 0 && new Set(populations).size === populations.length
  && populations.every(value => [100, 1000].includes(value)), 'Only the bounded 100/1000-player calibration is authorized here');
const digest = value => crypto.createHash('sha256').update(value).digest('hex');
const fileHash = file => digest(fs.readFileSync(path.join(ROOT, file)));
const authored = ['server.js', 'data/mutants.json', 'data/kromka/economy.json', 'data/kromka/items.json',
  'data/kromka/field-recipes.json', 'data/kromka/tiers.json', 'data/kromka/culinary.json', 'data/kromka/apocalypse-weapons.json'];
const loaded = Object.keys(require.cache).filter(file => file.startsWith(ROOT + path.sep))
  .map(file => path.relative(ROOT, file).replaceAll(path.sep, '/'));
const sourceHashes = Object.fromEntries([...new Set([...authored, ...loaded])].sort().map(file => [file, fileHash(file)]));
const directory = path.join(ROOT, '.tmp/reward-economy-sensitivity'); fs.mkdirSync(directory, { recursive: true });
const reportFile = path.join(directory, `t5-procurement-paired-24h-${populations.join('-')}${diagnosticOnly ? '-diagnostic' : ''}.json`);
const common = { seed: 17, premiumShare: .5, producerShare: .35, rareProducers: true, productionPriority: 'rotate',
  rewardBudgetControl: { mode: 'simulation', live: true }, t5Diagnostics: true };
const policies = [
  { id: 'legacy-funding-unreserved', overrides: { treasuryShareByTier: [.2, .2, .2, .2, .2],
    procurementReservations: null, procurementShares: { supply: .5, common: .35, rare: .15 } } },
  { id: 'authored-tier-funding-reserved', overrides: {} }
];
assert.deepEqual(model.config.treasuryShareByTier, [.2, .2, .2, .3, .4]);
assert.deepEqual(model.config.procurementShares, { supply: .5, common: .35, rare: .05, t5: .1 });
assert.deepEqual(model.config.procurementReservations, { enabled: true, ttlMinutes: 120, maxUnitsPerSku: 2 });
assert.equal(reward.dropChanceForTier(model.config, 5), .02);
const authoredConfig = JSON.stringify(model.config);
const report = { schema: 'roa.t5ProcurementPaired.v1', status: 'in-progress', hours: 24, populations,
  diagnosticOnly, finalEvidence: false,
  sourceHashes, loadedSourceHashes: model.loadedSourceHashes,
  recipeSemanticHash: digest(JSON.stringify(model.catalogs.recipeCatalog)),
  catalogSemanticHash: digest(JSON.stringify(model.catalogs.itemCatalog)),
  actualNetworkClients: 0, equilibriumProven: false, fullServerCoverage: false,
  parameters: common, policies, authoredConfig: model.config, scenarios: [], comparisons: [], sourceChangedDuringRun: [],
  assumptions: [
    'Both A/B scenarios are newly simulated under the same current modules, authored catalog/recipes, seed, starting holdings and actor counts. No old report is read or relabelled as a current baseline.',
    'A explicitly restores the former20% funding at every tier and shared15% T4/T5 rare pool without reservations. B uses current20/20/20/30/40% funding and separate10% T5 reservations, leaving T4 at5%. Supply/common weights stay50/35%.',
    'Current live simulation policy uses independent per-actor bounded FIFO commodity sidecars and actual preview/payout rounding. Shared wallet solvency and actual player decisions remain outside this model; money and physical quantities reconcile every hour.',
    'The exercised income-credit subset is absent: conditioned gear resale is ineligible and natural trophies are not sold. scopedIncomeCredits is omitted, so the actual controller verifies zero credit. Natural commodity sale-to-purchase-to-use attribution is a separate server behavior and is not inferred from communal wallet balances.',
    'Exactly24 hourly phases, half premium,35% producers, default rotating production,90 weighted gathered inputs and900 craft seconds per producer-hour, actual baseline crafted condition, repair, fees, taxes, losses, finite seeds and restart. No recipe, price, crafting skill or T5 eligibility change.',
    'Authoritative procurement maintenance runs before modeled production/market access and on actual hourly tick. Quotes stay pure. T5 hold terms last at most120minutes or until filled; unfilled permission is not emitted money or warehouse stock.',
    'Ready-drop requests use deterministic mean2% T5 eligibility and carry; this is not individual fight variance, real sockets or a claim that unmanufactured gear should drop.',
    'First destination of every newly manufactured T5 gear unit is exact: personal purchase, producer sale accepted into warehouse, recipe consumption or producer stock. Later circulation of opening/reward/recovered units is kept separate in hunter resale counters.',
    'Offer attempts/declines may revisit the same physical units. Reservation offered units count offer generations, including renewal; neither number means unique manufactured items.',
    'Buildings and upgrades have no modeled actual player demand. Their money/item costs are unmodeled and are not replaced by random or fictitious burns.',
    'The fee profile assumes access to established compatible stations at the required recipe tier. It creates no geographic plot or external maker proof; new building availability and tier unlock purchases are outside this cohort.',
    'Positive net money and soft target shortfall remain unresolved outcomes. An improvement in this controlled cohort does not prove equilibrium or future player supply.'
  ] };
const save = () => fs.writeFileSync(reportFile, JSON.stringify(report, null, 2) + '\n');
function requireStable() {
  const changed = Object.keys(sourceHashes).filter(file => fileHash(file) !== sourceHashes[file]);
  if (changed.length) { report.status = 'source-changed'; report.sourceChangedDuringRun = changed; save();
    throw new Error(`Calibration inputs changed: ${changed.join(', ')}`); }
  assert.equal(JSON.stringify(model.config), authoredConfig, 'A/B override mutated authored singleton');
}
const sum = rows => rows.reduce((n, value) => n + value, 0);
function summarize(result, online, policy, milliseconds) {
  assert.equal(result.money.difference, 0); assert.equal(result.items.difference, 0);
  assert.equal(result.restartedWithoutReseed, true); assert.equal(result.budgetControl.ownerSidecars.capacityLosses, 0);
  const trace = result.t5Procurement, rows = Object.values(trace.byItem);
  assert.equal(trace.totals.firstDestinationDifference, 0);
  const demanded = rows.filter(row => row.current && row.current.target > row.current.warehouse);
  const materialStops = {};
  for (const row of rows) for (const [reason, calls] of Object.entries(row.craftFailures))
    materialStops[reason] = (materialStops[reason] || 0) + calls;
  const declines = {};
  for (const row of rows) for (const [reason, counters] of Object.entries(row.declines)) {
    const total = declines[reason] ||= { calls: 0, unitAttempts: 0 };
    total.calls += counters.calls; total.unitAttempts += counters.unitAttempts;
  }
  const top = rows.map((row, index) => ({ id: Object.keys(trace.byItem)[index], row }))
    .filter(({ row }) => row.manufactured || row.producerAttemptCalls || row.personalPurchased)
    .sort((a, b) => b.row.manufactured - a.row.manufactured).slice(0, 12).map(({ id, row }) => ({ id, ...row }));
  return { online, policy: policy.id, milliseconds, parameters: result.parameters,
    completion: result.completedActivityFraction, kills: result.kills, plannedKills: result.plannedKills,
    money: { ...result.money, netPerOnlineHour: result.money.netMoneyAdded / (online * 24),
      growthVsOpening: result.money.netMoneyAdded / result.money.opening },
    t5: { ...result.gear[4], fulfillment: result.gear[4].wanted ? result.gear[4].received / result.gear[4].wanted : null,
      totals: trace.totals, declines, craftFailures: materialStops, topManufactured: top,
      endingDemandDiagnosis: { requestedSKUs: demanded.length,
        neverManufactured: demanded.filter(row => !row.manufactured).length,
        producerPhysicalSurplus: demanded.filter(row => row.producerStock > 0).length,
        surplusButNoFundedOffer: demanded.filter(row => row.producerStock > 0 && !row.current.offered).length,
        profitableButNoFundedOffer: demanded.filter(row => row.current.fullPrice >= row.unitCostAtEnd && !row.current.offered).length,
        belowRepairedOpportunityCost: demanded.filter(row => row.current.fullPrice < row.unitCostAtEnd).length } },
    t5Procurement: trace, otherTiers: result.gear.slice(0, 4),
    production: { supplyCrafted: Object.fromEntries(['ammo9', 'medkit', 'repairKit'].map(id => [id, result.crafted[id] || 0])),
      craftWorkUsed: sum(result.series.map(row => row.production.craftWorkBudget - row.production.craftWorkRemaining)),
      gatherUsed: sum(result.series.map(row => row.production.gatherBudget - row.production.gatherRemaining)) },
    control: { acceptedPlans: result.budgetControl.acceptedPlans, reducedActivities: result.budgetControl.reducedActivities,
      fallbacks: result.budgetControl.fallbacks, ownerSidecars: result.budgetControl.ownerSidecars,
      peakTargetShortfall: Math.max(0, ...result.budgetControl.admissions.map(row => row.targetShortfall)) },
    endingSupply: result.series.at(-1).supplies, series: result.series, restartedWithoutReseed: result.restartedWithoutReseed,
    itemGap: result.items.difference, cashGap: result.money.difference };
}
save();
const started = performance.now();
for (const online of populations) {
  for (const policy of policies) {
    requireStable(); console.log(JSON.stringify({ started: policy.id, online, hours: 24 }));
    const at = performance.now();
    const result = model.simulate({ ...common, name: `${policy.id}:${online}:24h`, online: Array(24).fill(online),
      rewardConfigOverrides: policy.overrides });
    requireStable();
    const row = summarize(result, online, policy, performance.now() - at); report.scenarios.push(row);
    report.milliseconds = performance.now() - started; save();
    console.log(JSON.stringify({ completed: policy.id, online, milliseconds: row.milliseconds,
      netMoney: row.money.netMoneyAdded, completion: row.completion,
      t5: { wanted: row.t5.wanted, received: row.t5.received, manufactured: row.t5.totals.manufactured,
        personalUse: row.t5.totals.personalEquippedFromProducer, acceptedProducer: row.t5.totals.producerAccepted,
        endingDemandDiagnosis: row.t5.endingDemandDiagnosis }, cashGap: row.cashGap, itemGap: row.itemGap }));
  }
  const [a, b] = report.scenarios.filter(row => row.online === online);
  report.comparisons.push({ online, baseline: a.policy, candidate: b.policy,
    netMoney: { baseline: a.money.netMoneyAdded, candidate: b.money.netMoneyAdded,
      reduction: a.money.netMoneyAdded - b.money.netMoneyAdded,
      relativeReduction: a.money.netMoneyAdded ? 1 - b.money.netMoneyAdded / a.money.netMoneyAdded : null },
    completion: { baseline: a.completion, candidate: b.completion },
    t5Fulfillment: { baseline: a.t5.fulfillment, candidate: b.t5.fulfillment },
    t5Manufactured: { baseline: a.t5.totals.manufactured, candidate: b.t5.totals.manufactured },
    t5AcceptedProducer: { baseline: a.t5.totals.producerAccepted, candidate: b.t5.totals.producerAccepted } });
  save();
}
requireStable(); report.status = diagnosticOnly ? 'diagnostic-complete' : 'complete'; report.finalEvidence = !diagnosticOnly; save();
console.log(JSON.stringify({ report: reportFile, status: report.status, milliseconds: report.milliseconds,
  comparisons: report.comparisons, sourceChangedDuringRun: report.sourceChangedDuringRun }));
