#!/usr/bin/env node
'use strict';

// Validate only the selected authored T5 policy at1000/10000. The already
// completed .02/100 trial is evidence, not a request to repeat that cohort.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { performance } = require('node:perf_hooks');
const reward = require('../src/server/reward-market');
const model = require('./simulate-reward-economy');
const { baselineEconomyCompatibility } = require('./analyze-reward-t5-rarity');

const root = path.resolve(__dirname, '..');
const directory = path.join(root, '.tmp/reward-economy-sensitivity');
const trialFile = path.join(directory, 'live-control-independent-owners-24h100-t5-rarity.json');
const trial = JSON.parse(fs.readFileSync(trialFile, 'utf8'));
assert.equal(trial.status, 'complete');
const reused100 = trial.scenarios.find(row => row.chance === .02);
assert.ok(reused100);
assert.deepEqual(model.config.dropChanceByTier, { 5: .02 }, 'Selected authored T5 policy is not promoted');
const effectiveDropChanceByTier = Object.fromEntries([1, 2, 3, 4, 5]
  .map(tier => [tier, reward.dropChanceForTier(model.config, tier)]));
assert.deepEqual(effectiveDropChanceByTier, { 1: .3, 2: .3, 3: .3, 4: .3, 5: .02 });
const economyCompatibility = baselineEconomyCompatibility(JSON.parse(fs.readFileSync(
  path.join(root, 'data/kromka/economy.json'), 'utf8')), trial.loadedSourceHashes.economySemantic);
assert.equal(economyCompatibility.economyExceptTierOverrideSemanticEqual, true);
assert.equal(model.loadedSourceHashes.catalogSemantic, trial.loadedSourceHashes.catalogSemantic,
  'Items/recipes changed since the selected .02/100 trial');
const loadedModules = Object.keys(require.cache).filter(file => file.startsWith(root + path.sep))
  .map(file => path.relative(root, file).replaceAll(path.sep, '/'));
const trialInput = path.relative(root, trialFile).replaceAll(path.sep, '/');
const files = [...new Set([...Object.keys(trial.sourceHashes), ...loadedModules, trialInput])];
const hash = file => crypto.createHash('sha256').update(fs.readFileSync(path.join(root, file))).digest('hex');
const sourceHashes = Object.fromEntries(files.map(file => [file, hash(file)]));
const reportFile = path.join(directory, 'live-control-independent-owners-24h-selected-t5-002.json');
const report = {
  version: 1, status: 'in-progress', hours: 24, selectedAuthoredChance: .02,
  effectiveDropChanceByTier, sourceHashes, loadedSourceHashes: model.loadedSourceHashes,
  reused100: { file: trialFile, result: reused100, sourceHashes: trial.sourceHashes,
    reportInputHash: sourceHashes[trialInput],
    originalInRunSourceChanges: trial.sourceChangedDuringRun,
    currentLiteralSourceDifferences: Object.keys(trial.sourceHashes)
      .filter(file => trial.sourceHashes[file] !== sourceHashes[file]),
    economyCompatibility, authoredCatalogAndRecipesSemanticEqual: true },
  assumptions: [
    'Exactly two new active economic cohorts at1000 and10000. The completed .02/100 trial is reused. No .30 baseline or one-player simulation is run.',
    'New cohorts read the selected authored dropChanceByTier {5:.02}; there is no local reward override. T1–T4 retain .30. Money/recipe data match the earlier .02 trial after removing only the intentional authored tier chance field.',
    'Independent actor commodity sidecars reconcile to communal money/items with unchanged finite stock, fees, losses, restart and production rules. Individual wallet solvency and real player behavior are outside this model.',
    'Requests use deterministic mean probabilities and fractional carry. This is not individual random fight variance or a network concurrency/load proof.',
    'Positive net money, actual stopped activities, unfulfilled ready-drop requests and soft targetShortfall are reported; no equilibrium is inferred.'
  ],
  parameters: { seed: 17, premiumShare: .5, producerShare: .35, rareProducers: true,
    productionPriority: 'rotate', rewardBudgetControl: { mode: 'simulation', live: true } },
  scenarios: [], sourceChangedDuringRun: [], configMutated: false,
  fullServerCoverage: false, actualNetworkClients: 0, equilibriumProven: false
};
function save() { fs.writeFileSync(reportFile, JSON.stringify(report, null, 2)); }
function requireStable() {
  const changed = files.filter(file => sourceHashes[file] !== hash(file));
  if (changed.length) {
    report.status = 'source-changed'; report.sourceChangedDuringRun = changed; save();
    throw new Error(`Selected-policy dependencies changed: ${changed.join(', ')}`);
  }
}
function summarize(result, online) {
  const t5Activities = result.budgetControl.costEvidence.filter(row => row.tier === 5)
    .reduce((n, row) => n + row.activities, 0);
  assert.equal(result.gear[4].wanted, Math.floor(t5Activities * .02 + 1e-9));
  const production = result.series.reduce((out, row) => {
    for (const key of ['gatherBudget', 'gatherRemaining', 'craftWorkBudget', 'craftWorkRemaining'])
      out[key] = (out[key] || 0) + row.production[key];
    return out;
  }, {});
  return { online, parameters: result.parameters, completion: result.completedActivityFraction,
    kills: result.kills, plannedKills: result.plannedKills, money: result.money,
    t5: { ...result.gear[4], completedActivities: t5Activities,
      newGearCrafted: Object.entries(result.crafted).filter(([id]) => model.items.get(id)?.tier === 5
        && ['weapons', 'armor'].includes(model.items.get(id)?.category)).reduce((n, [, qty]) => n + qty, 0),
      fulfillment: result.gear[4].wanted ? result.gear[4].received / result.gear[4].wanted : null,
      meanFractionalCarry: +(t5Activities * .02 - result.gear[4].wanted).toFixed(8) },
    otherTiers: result.gear.slice(0, 4), production: { ...production,
      gatherUsed: production.gatherBudget - production.gatherRemaining,
      workUsed: production.craftWorkBudget - production.craftWorkRemaining,
      craftedSupply: Object.fromEntries(['ammo9', 'medkit', 'repairKit'].map(id => [id, result.crafted[id] || 0])),
      acceptedShots: result.conditions.acceptedShots, endingSupply: result.series.at(-1).supplies },
    fallbacks: result.budgetControl.fallbacks, acceptedPlans: result.budgetControl.acceptedPlans,
    reducedActivities: result.budgetControl.reducedActivities,
    peakAdmissionTargetShortfall: Math.max(0, ...result.budgetControl.admissions.map(row => row.targetShortfall)),
    ownerSidecars: result.budgetControl.ownerSidecars, cashGap: result.money.difference,
    itemGap: result.items.difference, restartedWithoutReseed: result.restartedWithoutReseed };
}
save();
const started = performance.now();
for (const online of [1000, 10000]) {
  requireStable(); const at = performance.now();
  const result = model.simulate({ name: `selected-authored-t5-002:${online}:24h`, online: Array(24).fill(online),
    seed: 17, premiumShare: .5, producerShare: .35, rareProducers: true, productionPriority: 'rotate',
    rewardBudgetControl: { mode: 'simulation', live: true } });
  requireStable();
  assert.deepEqual(result.parameters.rewardConfigOverrides, {});
  assert.equal(result.money.difference, 0); assert.equal(result.items.difference, 0);
  assert.equal(result.restartedWithoutReseed, true);
  assert.equal(result.budgetControl.ownerSidecars.capacityLosses, 0);
  const summary = summarize(result, online);
  report.scenarios.push({ milliseconds: performance.now() - at, ...summary });
  report.milliseconds = performance.now() - started; save();
  console.log(JSON.stringify({ online, completion: summary.completion, net: summary.money.netMoneyAdded,
    t5: summary.t5, cashGap: summary.cashGap, itemGap: summary.itemGap,
    restarted: summary.restartedWithoutReseed, ownerSidecars: summary.ownerSidecars,
    milliseconds: performance.now() - at }));
}
requireStable(); report.status = 'complete'; save();
console.log(JSON.stringify({ report: reportFile, sourceChangedDuringRun: report.sourceChangedDuringRun,
  actualNetworkClients: 0, equilibriumProven: false }));
