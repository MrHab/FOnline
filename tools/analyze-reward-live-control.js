#!/usr/bin/env node
'use strict';
// New active-policy evidence only. Do not rerun or overwrite historical dry-run
// matrices; online population is a scenario input, never a controller signal.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const { performance } = require('node:perf_hooks');
const files = ['tools/analyze-reward-live-control.js', 'tools/check-reward-budget-live-cohort.js',
  'tools/simulate-reward-economy.js', 'src/server/reward-budget-control.js',
  'tools/reward-cohort-cost-basis.js', 'src/server/self-provision-basis.js',
  'src/server/reward-budget-production.js', 'src/server/reward-budget-server-view.js',
  'src/server/reward-budget-telemetry.js', 'src/server/reward-market.js', 'data/kromka/economy.json'];
const sourceHashes = Object.fromEntries(files.map(file => [file, crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex')]));
const model = require('./simulate-reward-economy');
const hours = Number((process.argv.find(arg => arg.startsWith('--hours=')) || '--hours=24').split('=')[1]);
assert.ok(Number.isSafeInteger(hours) && hours >= 3 && hours <= 48);
const populations = (process.argv.find(arg => arg.startsWith('--populations=')) || '--populations=1,100,1000,10000')
  .split('=')[1].split(',').map(Number);
assert.ok(populations.length && populations.every(n => Number.isSafeInteger(n) && n >= 1 && n <= 10000));
const directory = path.resolve('.tmp/reward-economy-sensitivity'); fs.mkdirSync(directory, { recursive: true });
const reportFile = path.join(directory, `live-control-independent-owners-${hours}h.json`);
const report = { version: 3, hours, populations, pairedCurrentBaseline: true, sourceHashes,
  loadedSourceHashes: model.loadedSourceHashes,
  assumptions: [
    'Economic cohorts, not real clients or a combat/network load test. Scope is the five exercised monetary source families and known pooled model custodians.',
    'Actual modeled actors have independent production FIFO sidecars with unchanged128-lot bounds. Committed purchases allocate receipts to upcoming actors before use; all sidecar quantities reconcile to physical communal custody. Shared borrowing, loss and recovery stay unknown. Individual wallet solvency and real-player behavior are not modeled.',
    'Same authored coefficients, premium1.5,80/20, default rotate production, finite seeds and actual craft/repair/death/item/market mutators. No new tax or expanded bootstrap.',
    'Current production control, authored combat profile, same-family monotone tier/danger lattice, self-provision FIFO basis and strict read-only server supply view are used with one-hour cohort samples.',
    'Actual accepted gather/craft/purchase/use commits bind consumed quantities and real cash basis to independent mutation epochs and event heads. Opening/untracked/recovered stock stays unknown; no averaged synthetic service replaces consumed items.',
    'No persistent geographic maker station or external material asks exist in this model. External maker evidence stays unconfirmed; missing quotes cannot be fabricated from own stock or modeled opportunity costs.',
    'Every owner episode is independently validated. Only exact count/premium/resource/cash/wear signatures share a policy calculation; grouped and ungrouped owner probes are behaviorally equivalent. Standard and premium segments cover all five carry phases independently; settlement expands actual counts into individual event arithmetic.',
    'Cash-only safety floor does not deduct resale/opening. Sale money still enters actual wallet and overall issuance/conservation; no unbacked or unsold item is called income.',
    'Pressure/factor is independent of online count; a soft growth target cannot override confirmed viability. Positive remaining net growth and targetShortfall are retained as unresolved economic outcomes.',
    'Each active trace is paired with the same current authored baseline scenario and seed. Historical dry-run and prior live matrices are preserved; positive net growth is not equilibrium proof.'
  ], scenarios: [] };
const started = performance.now();
for (const online of populations) {
  const at = performance.now();
  const args = { online: Array(hours).fill(online), premiumShare: .5,
    producerShare: .35, rareProducers: true, seed: 17 };
  const baseline = model.simulate({ ...args, name: `current-authored:${online}:${hours}h` });
  const result = model.simulate({ ...args, name: `current-live:${online}:${hours}h`,
    rewardBudgetControl: { mode: 'simulation', live: true } });
  assert.equal(result.money.difference, 0);
  assert.equal(baseline.money.difference, 0);
  assert.equal(result.items.difference, 0);
  assert.equal(result.budgetControl.fullServerCoverage, false);
  const throughput = value => ({ kills: value.kills, plannedKills: value.plannedKills,
    acceptedShots: value.conditions.acceptedShots, craftedUnits: Object.values(value.crafted).reduce((n, q) => n + q, 0),
    t5CraftedUnits: Object.entries(value.crafted).filter(([id]) => model.items.get(id)?.tier === 5).reduce((n, [, q]) => n + q, 0),
    t5CraftedGearUnits: Object.entries(value.crafted).filter(([id]) => model.items.get(id)?.tier === 5
      && ['weapons', 'armor'].includes(model.items.get(id)?.category)).reduce((n, [, q]) => n + q, 0),
    t5Reward: value.gear[4], endingSupply: value.series.at(-1).supplies });
  const comparison = { baselineNet: baseline.money.netMoneyAdded, liveNet: result.money.netMoneyAdded,
    netReduction: baseline.money.netMoneyAdded - result.money.netMoneyAdded,
    baselineCompleted: baseline.completedActivityFraction, liveCompleted: result.completedActivityFraction,
    baselineThroughput: throughput(baseline), liveThroughput: throughput(result) };
  report.scenarios.push({ online, milliseconds: performance.now() - at, comparison, baseline, result });
  report.milliseconds = performance.now() - started;
  fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));
  console.log(JSON.stringify({ online, completed: result.completedActivityFraction,
    net: result.money.netMoneyAdded, baselineNet: baseline.money.netMoneyAdded,
    netReduction: comparison.netReduction, personal: result.money.issuedPersonal,
    accepted: result.budgetControl.acceptedPlans, reduced: result.budgetControl.reducedActivities,
    fallback: result.budgetControl.fallbacks,
    minFactor: Math.min(...result.budgetControl.decisions.map(row => row.factorBps)),
    peakTargetShortfall: Math.max(0, ...result.budgetControl.admissions.map(row => row.targetShortfall)),
    cashGap: result.money.difference, itemGap: result.items.difference,
    t5Reward: result.gear[4], t5Crafted: comparison.liveThroughput.t5CraftedUnits,
    t5CraftedGear: comparison.liveThroughput.t5CraftedGearUnits, ownerSidecars: result.budgetControl.ownerSidecars,
    kills: result.kills, plannedKills: result.plannedKills,
    restarted: result.restartedWithoutReseed, milliseconds: performance.now() - at }));
}
report.sourceChangedDuringRun = files.filter(file => sourceHashes[file] !== crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex'));
fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));
console.log(JSON.stringify({ report: reportFile, milliseconds: report.milliseconds,
  fullServerCoverage: false, realClients: 0, equilibriumProven: false }));
