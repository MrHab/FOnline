#!/usr/bin/env node
'use strict';

// Exactly three bounded, opt-in economic cohorts. No authored configuration is
// written and the stored default-chance result is reused without another run.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { performance } = require('node:perf_hooks');
const reward = require('../src/server/reward-market');
const model = require('./simulate-reward-economy');

function baselineEconomyCompatibility(authored, baselineSemanticHash) {
  const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
  const currentSemanticHash = digest(authored), stripped = structuredClone(authored);
  const hasOverride = Object.hasOwn(stripped.rewardMarket || {}, 'dropChanceByTier');
  const rawOverride = hasOverride ? structuredClone(stripped.rewardMarket.dropChanceByTier) : null;
  const normalizedOverride = hasOverride
    ? reward.normalizeConfig({ dropChanceByTier: rawOverride }).dropChanceByTier || {} : null;
  if (hasOverride) {
    assert.deepEqual(Object.keys(rawOverride || {}), ['5'],
      'Intentional authored promotion requires exactly tier5');
    assert.deepEqual(normalizedOverride, rawOverride, 'Authored tier override is not normalized');
    delete stripped.rewardMarket.dropChanceByTier;
  }
  const withoutTierOverrideSemanticHash = digest(stripped);
  assert.ok(currentSemanticHash === baselineSemanticHash || withoutTierOverrideSemanticHash === baselineSemanticHash,
    'Authored economy changed beyond the intentional dropChanceByTier field');
  return { exactEconomySemanticEqual: currentSemanticHash === baselineSemanticHash,
    economyExceptTierOverrideSemanticEqual: withoutTierOverrideSemanticHash === baselineSemanticHash,
    normalizedAuthoredTierOverride: normalizedOverride, currentSemanticHash, withoutTierOverrideSemanticHash };
}

function main() {
const directory = path.resolve('.tmp/reward-economy-sensitivity');
const baselineFile = path.join(directory, 'live-control-independent-owners-24h.json');
const stored = JSON.parse(fs.readFileSync(baselineFile, 'utf8'));
const baseline = stored.scenarios.find(row => row.online === 100).result;
const reportFile = path.join(directory, 'live-control-independent-owners-24h100-t5-rarity.json');
const root = path.resolve(__dirname, '..');
const loadedModules = Object.keys(require.cache).filter(file => file.startsWith(root + path.sep))
  .map(file => path.relative(root, file).replaceAll(path.sep, '/'));
const files = [...new Set([...Object.keys(stored.sourceHashes), ...loadedModules, 'server.js',
  'data/mutants.json', 'data/kromka/apocalypse-weapons.json', 'data/kromka/items.json',
  'data/kromka/field-recipes.json', 'data/kromka/tiers.json', 'data/kromka/culinary.json'])];
const hash = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const sourceHashes = Object.fromEntries(files.map(file => [file, hash(file)]));
const differences = () => files.filter(file => sourceHashes[file] !== hash(file));
assert.equal(stored.hours, 24);
assert.equal(baseline.parameters.productionPriority, 'rotate');
assert.deepEqual(baseline.parameters.rewardConfigOverrides, {});
assert.equal(model.config.dropChance, .3);
const economyCompatibility = baselineEconomyCompatibility(JSON.parse(fs.readFileSync(
  path.join(root, 'data/kromka/economy.json'), 'utf8')), stored.loadedSourceHashes.economySemantic);
assert.equal(model.loadedSourceHashes.catalogSemantic, stored.loadedSourceHashes.catalogSemantic,
  'Authored items/recipes changed since the stored baseline');

function summarize(result, chance) {
  const t5Activities = result.budgetControl.costEvidence.filter(row => row.tier === 5)
    .reduce((n, row) => n + row.activities, 0);
  const t5 = result.gear[4];
  assert.equal(t5.wanted, Math.floor(t5Activities * chance + 1e-9), 'T5 deterministic mean carry was lost');
  const t5Gear = Object.entries(result.crafted).filter(([id]) => model.items.get(id)?.tier === 5
    && ['weapons', 'armor'].includes(model.items.get(id)?.category)).reduce((n, [, qty]) => n + qty, 0);
  const production = result.series.reduce((totals, row) => {
    for (const key of ['gatherBudget', 'gatherRemaining', 'craftWorkBudget', 'craftWorkRemaining'])
      totals[key] = (totals[key] || 0) + row.production[key];
    return totals;
  }, {});
  const use = result.budgetControl.costEvidence.reduce((totals, row) => {
    for (const key of ['usedQty', 'knownQty', 'unknownQty', 'acceptedEpisodes', 'rejectedEpisodes'])
      totals[key] = (totals[key] || 0) + row.cashCostBasis[key];
    return totals;
  }, {});
  return {
    chance, effectiveT1ThroughT4Chance: [1, 2, 3, 4].map(() => model.config.dropChance),
    parameters: result.parameters, completion: result.completedActivityFraction,
    kills: result.kills, plannedKills: result.plannedKills, money: result.money,
    t5: { ...t5, completedActivities: t5Activities, newGearCrafted: t5Gear,
      fulfillment: t5.wanted ? t5.received / t5.wanted : null,
      meanFractionalCarry: +(t5Activities * chance - t5.wanted).toFixed(8) },
    otherTiers: result.gear.slice(0, 4),
    production: { ...production, gatherUsed: production.gatherBudget - production.gatherRemaining,
      workUsed: production.craftWorkBudget - production.craftWorkRemaining,
      craftedSupply: Object.fromEntries(['ammo9', 'medkit', 'repairKit'].map(id => [id, result.crafted[id] || 0])),
      acceptedShots: result.conditions.acceptedShots, endingSupply: result.series.at(-1).supplies },
    fallbacks: result.budgetControl.fallbacks, acceptedPlans: result.budgetControl.acceptedPlans,
    reducedActivities: result.budgetControl.reducedActivities,
    peakAdmissionTargetShortfall: Math.max(0, ...result.budgetControl.admissions.map(row => row.targetShortfall)),
    ownerSidecars: result.budgetControl.ownerSidecars, use,
    cashGap: result.money.difference, itemGap: result.items.difference,
    restartedWithoutReseed: result.restartedWithoutReseed
  };
}

const report = {
  version: 1, status: 'in-progress', hours: 24, online: 100,
  parameters: { seed: 17, premiumShare: .5, producerShare: .35, rareProducers: true,
    productionPriority: 'rotate', rewardBudgetControl: { mode: 'simulation', live: true } },
  sourceHashes, loadedSourceHashes: model.loadedSourceHashes,
  storedBaselineFile: baselineFile,
  storedBaselineSourceHashes: stored.sourceHashes,
  storedBaselineSourceDifferences: Object.keys(stored.sourceHashes)
    .filter(file => stored.sourceHashes[file] !== sourceHashes[file]),
  baselineComparison: {
    exactLiteralSourcesEqual: false,
    authoredEconomySemanticEqual: economyCompatibility.exactEconomySemanticEqual,
    authoredEconomyExceptTierOverrideSemanticEqual: economyCompatibility.economyExceptTierOverrideSemanticEqual,
    normalizedAuthoredTierOverride: economyCompatibility.normalizedAuthoredTierOverride,
    authoredCatalogAndRecipesSemanticEqual: true,
    intendedChanges: ['Default-preserving production tier chance API and model/helper-based tier overrides.',
      'Focused model test proves omitted-tier fallback and unchanged T1–T4 threshold/mean behavior.'],
    behavioralProof: 'tools/check-reward-budget-live-cohort.js; tools/check-reward-tier-drop-chance.js'
  },
  assumptions: [
    'Exactly three new active economic cohorts, T5 probabilities .01/.02/.03. The stored global .30 row is reused; its literal module/tool hashes differ after the default-preserving tier API addition.',
    'Money, recipes, premium, producer composition, finite stock, default rotate priority and seed remain the same. Only the local T5 ready-drop probability varies; authored files are not written.',
    'T1–T4 configured probability stays .30. Economic feedback and changed RNG call paths may change their realized throughput or deliveries; those are not held fixed artificially.',
    'Gear request counts are deterministic means with retained fractional carry, not individual random fight variance or measured player drop frequencies.',
    'Independent actor commodity custody reconciles to communal money/items. Individual wallet solvency, real network clients and equilibrium are outside these cohorts.'
  ],
  baseline: summarize(baseline, .3), scenarios: [],
  configMutated: false, actualNetworkClients: 0, fullServerCoverage: false, equilibriumProven: false
};
fs.mkdirSync(directory, { recursive: true });
fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));
const started = performance.now();
for (const chance of [.01, .02, .03]) {
  assert.deepEqual(differences(), [], 'Calibration dependencies changed before the next cohort');
  const at = performance.now();
  const result = model.simulate({ name: `active-t5-rarity:${chance}:100:24h`, online: Array(24).fill(100),
    premiumShare: .5, producerShare: .35, rareProducers: true, seed: 17, productionPriority: 'rotate',
    rewardConfigOverrides: { dropChanceByTier: { 5: chance } },
    rewardBudgetControl: { mode: 'simulation', live: true } });
  assert.equal(result.money.difference, 0);
  assert.equal(result.items.difference, 0);
  assert.equal(result.restartedWithoutReseed, true);
  assert.equal(result.budgetControl.ownerSidecars.capacityLosses, 0);
  const summary = summarize(result, chance);
  summary.effectiveT1ThroughT4Chance = [1, 2, 3, 4].map(tier => reward.dropChanceForTier(
    reward.normalizeConfig({ ...model.config, dropChanceByTier: { 5: chance } }), tier));
  assert.deepEqual(summary.effectiveT1ThroughT4Chance, [.3, .3, .3, .3]);
  const comparisonToStoredBaseline = {
    netMoneyChange: summary.money.netMoneyAdded - report.baseline.money.netMoneyAdded,
    completionChange: summary.completion - report.baseline.completion,
    t5RequestChange: summary.t5.wanted - report.baseline.t5.wanted,
    t5DeliveryChange: summary.t5.received - report.baseline.t5.received,
    t5ShortageChange: summary.t5.shortage - report.baseline.t5.shortage,
    t5CraftedChange: summary.t5.newGearCrafted - report.baseline.t5.newGearCrafted
  };
  report.scenarios.push({ milliseconds: performance.now() - at, ...summary, comparisonToStoredBaseline });
  report.sourceChangedDuringRun = differences();
  assert.deepEqual(report.sourceChangedDuringRun, [], 'Calibration dependencies changed during the cohort');
  report.milliseconds = performance.now() - started;
  fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));
  console.log(JSON.stringify({ chance, completed: summary.completion, net: summary.money.netMoneyAdded,
    t5: summary.t5, cashGap: summary.cashGap, itemGap: summary.itemGap,
    restarted: summary.restartedWithoutReseed, capacityLosses: summary.ownerSidecars.capacityLosses,
    comparison: comparisonToStoredBaseline, milliseconds: performance.now() - at }));
}
report.status = 'complete';
fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));
console.log(JSON.stringify({ report: reportFile, storedBaselineSourceDifferences: report.storedBaselineSourceDifferences,
  sourceChangedDuringRun: report.sourceChangedDuringRun, actualNetworkClients: 0, equilibriumProven: false }));
}

if (require.main === module) main();
module.exports = { baselineEconomyCompatibility };
