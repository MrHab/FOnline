#!/usr/bin/env node
'use strict';

// Fresh, bounded economic A/B only. No historical report is an input; the
// legacy arm disables only new personal loot extras in the current modules.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { performance } = require('node:perf_hooks');
const model = require('./simulate-reward-economy');
const reward = require('../src/server/reward-market');
const tiers = require('../src/server/kromka-tiers');
const { withBoundedRepairObserver } = require('./analyze-item-money-balance');
const ROOT = path.resolve(__dirname, '..');
const directory = path.join(ROOT, '.tmp/reward-economy-sensitivity');
const digest = value => crypto.createHash('sha256').update(value).digest('hex');
const fileHash = file => digest(fs.readFileSync(path.join(ROOT, file)));
const sum = values => values.reduce((total, value) => total + value, 0);
const common = { seed: 17, premiumShare: .5, producerShare: .35, rareProducers: true, productionPriority: 'rotate',
  rewardBudgetControl: { mode: 'simulation', live: true }, t5Diagnostics: true };
const policies = [{ id: 'legacy-personal-loot', premiumLootMultiplier: 1 },
  { id: 'premium-personal-loot', premiumLootMultiplier: 1.5 }];

function summarize(result, online, policy, repairByOwner, milliseconds) {
  assert.equal(result.money.difference, 0); assert.equal(result.items.difference, 0);
  assert.equal(result.restartedWithoutReseed, true); assert.equal(result.budgetControl.ownerSidecars.capacityLosses, 0);
  assert.equal(sum(Object.values(repairByOwner)), result.conditions.repairmanBurned,
    'Bounded actual paid repair callbacks differ from native burn');
  assert.equal(result.t5Procurement.totals.firstDestinationDifference, 0);
  for (let i = 0; i < 5; i++) {
    assert.equal(result.gear[i].wanted, result.premiumLoot.gear.base.wanted[i] + result.premiumLoot.gear.bonus.wanted[i]);
    assert.equal(result.gear[i].received, result.premiumLoot.gear.base.received[i] + result.premiumLoot.gear.bonus.received[i]);
  }
  const basis = { usedQty: 0, knownQty: 0, unknownQty: 0, cashBasisMicros: 0 };
  for (const row of result.budgetControl.costEvidence) for (const key of Object.keys(basis))
    basis[key] += row.cashCostBasis?.[key] || 0;
  assert.equal(basis.usedQty, basis.knownQty + basis.unknownQty);
  basis.unknownFraction = basis.usedQty ? basis.unknownQty / basis.usedQty : 0;
  basis.scope = 'Consumed lots attached to actual completed-activity episodes; not all inventory or hypothetical replacement costs.';
  const manufactured = result.t5Procurement.totals;
  return { online, policy: policy.id, milliseconds, parameters: result.parameters,
    completion: result.completedActivityFraction, kills: result.kills, plannedKills: result.plannedKills,
    money: { ...result.money, netPerOnlineHour: result.money.netMoneyAdded / (online * 24),
      growthVsOpening: result.money.netMoneyAdded / result.money.opening },
    gear: result.gear.map(row => ({ ...row, fulfillment: row.wanted ? row.received / row.wanted : null })),
    premiumLoot: result.premiumLoot,
    naturalTotals: { base: sum(Object.values(result.premiumLoot.natural).map(row => row.base)),
      bonus: sum(Object.values(result.premiumLoot.natural).map(row => row.bonus)) },
    t5: { ...result.gear[4], fulfillment: result.gear[4].wanted ? result.gear[4].received / result.gear[4].wanted : null,
      manufactured: manufactured.manufactured, personalEquippedFromProducer: manufactured.personalEquippedFromProducer,
      acceptedProducer: manufactured.producerAccepted, firstDestinationDifference: manufactured.firstDestinationDifference },
    t5Procurement: result.t5Procurement,
    production: { supplyCrafted: Object.fromEntries(['ammo9', 'medkit', 'repairKit'].map(id => [id, result.crafted[id] || 0])),
      craftWorkUsed: sum(result.series.map(row => row.production.craftWorkBudget - row.production.craftWorkRemaining)),
      gatherUsed: sum(result.series.map(row => row.production.gatherBudget - row.production.gatherRemaining)) },
    repairs: { actualPaidByOwner: repairByOwner, totalNativeBurn: result.conditions.repairmanBurned,
      repairedItems: result.conditions.repairmanItems },
    craftFees: result.craftFeeFlows, recycling: result.recycling, basis,
    control: { acceptedPlans: result.budgetControl.acceptedPlans, reducedActivities: result.budgetControl.reducedActivities,
      fallbacks: result.budgetControl.fallbacks, ownerSidecars: result.budgetControl.ownerSidecars,
      peakTargetShortfall: Math.max(0, ...result.budgetControl.admissions.map(row => row.targetShortfall || 0)) },
    endingSupply: result.series.at(-1).supplies, series: result.series,
    cashGap: result.money.difference, itemGap: result.items.difference, restart: result.restartedWithoutReseed };
}

function main() {
  const populations = [100, 1000], hours = 24;
  if (!process.argv.includes('--run')) {
    console.log(JSON.stringify({ runRequired: '--run', populations, hours, parameters: common, policies,
      note: 'Run only after root confirms the final runtime/data source freeze.' })); return;
  }
  const outputArg = process.argv.find(arg => arg.startsWith('--out='));
  const output = outputArg ? outputArg.slice(6) : 'premium-pve-loot-paired-24h-100-1000.json';
  assert.ok(/^[a-zA-Z0-9_-]+\.json$/.test(output), 'Output must be a report filename, not a path');
  fs.mkdirSync(directory, { recursive: true });
  const reportFile = path.join(directory, output);
  assert.ok(!fs.existsSync(reportFile), 'Retain completed/partial evidence; use a new --out filename');
  assert.equal(reward.dropChanceForTier(model.config, 5), .02);
  assert.deepEqual(model.config.treasuryShareByTier, [.2, .2, .2, .3, .4]);
  assert.deepEqual(model.config.procurementShares, { supply: .5, common: .35, rare: .05, t5: .1 });
  assert.deepEqual(model.config.procurementReservations, { enabled: true, ttlMinutes: 120, maxUnitsPerSku: 2 });
  // Load the real initial policy/FIFO path before recording the dependency set.
  const opening = model.createModel({ ...common, ...policies[0], online: [100] });
  assert.equal(opening.kills, 0);
  const authored = ['server.js', 'data/mutants.json', 'data/kromka/economy.json', 'data/kromka/items.json',
    'data/kromka/field-recipes.json', 'data/kromka/tiers.json', 'data/kromka/culinary.json', 'data/kromka/apocalypse-weapons.json'];
  const loaded = Object.keys(require.cache).filter(file => file.startsWith(ROOT + path.sep))
    .map(file => path.relative(ROOT, file).replaceAll(path.sep, '/'));
  const sourceHashes = Object.fromEntries([...new Set([...authored, ...loaded])].sort().map(file => [file, fileHash(file)]));
  assert.equal(sourceHashes['server.js'], model.loadedSourceHashes.serverCombatSnapshot, 'Server snapshot changed during model import');
  assert.equal(digest(JSON.stringify(JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json'))))),
    model.loadedSourceHashes.economySemantic, 'Economy changed during model import');
  assert.equal(digest(JSON.stringify(tiers.readTieredCatalogs(path.join(ROOT, 'data')))),
    model.loadedSourceHashes.catalogSemantic, 'Catalog changed during model import');
  const authoredConfig = JSON.stringify(model.config);
  const report = { schema: 'roa.premiumPveLootPaired.v1', status: 'in-progress', finalEvidence: false, hours, populations,
    actualNetworkClients: 0, fullServerCoverage: false, individualWalletsProven: false, equilibriumProven: false,
    sourceHashes, loadedSourceHashes: model.loadedSourceHashes,
    configSemanticHash: digest(authoredConfig), catalogSemanticHash: digest(JSON.stringify(model.catalogs.itemCatalog)),
    recipeSemanticHash: digest(JSON.stringify(model.catalogs.recipeCatalog)), config: model.config,
    parameters: common, policies, scenarios: [], comparisons: [], sourceChangedDuringRun: [],
    openingEndowment: { marksPerEstablishedAccount: 1000, hunterGear: 'One tier pistol, leather armor and boots per existing hunter.',
      producerTools: ['pickaxe', 'axe', 'handPump', 'sickle', 'skinningKnife'], finiteBootstrap: model.config.bootstrap,
      meaning: 'Initial wallets and physical goods are explicit endowment, not earned reward income. No opening or unsold item valuation is deducted from the controller cash requirement.' },
    assumptions: [
      'Every A/B arm is freshly simulated under one frozen source/data/catalog set, seed 17, half premium, 35% producers and 24 hourly phases. No historical report is an input.',
      'Only premiumLootMultiplier changes 1 to 1.5. Cash/XP, tier funding, T5 reservations, prices, recipes, production priority, deaths, cash protection, seed stocks and tax policies stay identical.',
      'Gather capacity already includes 1.5 for premium producers in both arms. It is applied once and is not changed by the new loot multiplier. Commerce supplies are actual purchases, not premium reward grants.',
      'Shared base ready-gear mean requests remain unchanged. New personal requests use the native bonusChance helper; all-premium T5 expectation is 2% base + 1% bonus = 3%, half-premium 2.5%. Base and bonus each retain fractional mean carry.',
      'Actual takeLoot owns affordable same-tier finite stock and demand. Empty stock creates no manufactured items. The model groups SKU/condition custody and uses an independent bonus RNG, not native individual event-hash selection variance. Each route-hour processes its base batch then its bonus batch.',
      'Natural loot deliberately retains the prior exercised culinary.trophyLoot qty 1 subset in both arms. Actual server species trophyQty/fallback natural remnants and disabled random loot tables are outside this model. Fold has no culinary trophy in this subset. Personal natural extras use native deterministic per-event whole quantities and world flow exactly once.',
      'Native supply/authored quest/cache rewards and group participation splits are not exercised by this cohort. Focused module/server tests cover those boundaries; this report makes no whole-server premium economy claim.',
      'Current controller uses independent bounded owner commodity FIFO sidecars. Sum of private commodity custody equals the communal inventory; cash solvency/logistics remain pooled. Unknown borrowing/recovery costs remain unknown and are reported separately.',
      'No scoped income credit is supplied: conditioned resale is ineligible and natural trophies are unsold. Bootstrap/manufactured/unknown sources cannot masquerade as verified PvE income.',
      'Actual paid repair callbacks are observed in three bounded owner totals, with full per-event trace disabled; their sum must equal native repair burn. No unbounded ledger or additional sinks are introduced.',
      'Established characters already own compatible station access/tools and gear. Buildings/training/onboarding/geographic availability/tool wear and physical network concurrency remain unmodeled.',
      'Market, auction, ownership sidecars and modeled counters pass the 24h JSON normalization/restart checkpoint without reseeding. Money and physical quantities reconcile each hour. Positive net issue or unfilled demand is reported as observed, never as equilibrium.'
    ] };
  const save = () => fs.writeFileSync(reportFile, JSON.stringify(report, null, 2) + '\n');
  function stable() {
    const changed = Object.keys(sourceHashes).filter(file => fileHash(file) !== sourceHashes[file]);
    if (changed.length) { report.status = 'source-changed'; report.sourceChangedDuringRun = changed; save();
      throw new Error(`Calibration sources changed: ${changed.join(', ')}`); }
    assert.equal(JSON.stringify(model.config), authoredConfig, 'A/B option mutated authored singleton');
  }
  save(); const started = performance.now();
  try {
    for (const online of populations) {
      for (const policy of policies) {
        stable(); console.log(JSON.stringify({ started: policy.id, online, hours }));
        const at = performance.now();
        const observed = withBoundedRepairObserver(() => model.simulate({ ...common,
          name: `${policy.id}:${online}:24h`, online: Array(hours).fill(online), premiumLootMultiplier: policy.premiumLootMultiplier }));
        stable();
        const row = summarize(observed.result, online, policy, observed.repairByOwner, performance.now() - at);
        report.scenarios.push(row); report.milliseconds = performance.now() - started; save();
        console.log(JSON.stringify({ completed: policy.id, online, completion: row.completion, netMoney: row.money.netMoneyAdded,
          t5: row.t5, natural: row.naturalTotals, cashGap: row.cashGap, itemGap: row.itemGap, restart: row.restart,
          milliseconds: row.milliseconds }));
      }
      const [a, b] = report.scenarios.filter(row => row.online === online);
      report.comparisons.push({ online, baseline: a.policy, candidate: b.policy,
        completion: { baseline: a.completion, candidate: b.completion, difference: b.completion - a.completion },
        netMoney: { baseline: a.money.netMoneyAdded, candidate: b.money.netMoneyAdded,
          difference: b.money.netMoneyAdded - a.money.netMoneyAdded,
          relativeChange: a.money.netMoneyAdded ? b.money.netMoneyAdded / a.money.netMoneyAdded - 1 : null },
        t5: { baseline: a.t5, candidate: b.t5 }, natural: { baseline: a.naturalTotals, candidate: b.naturalTotals },
        gear: { baseline: a.gear, candidate: b.gear }, unknownCost: { baseline: a.basis, candidate: b.basis } }); save();
    }
    stable(); report.status = 'complete'; report.finalEvidence = true; save();
  } catch (error) { report.status = report.status === 'source-changed' ? report.status : 'failed';
    report.error = error.message; report.milliseconds = performance.now() - started; save(); throw error; }
  console.log(JSON.stringify({ report: reportFile, status: report.status, finalEvidence: report.finalEvidence,
    milliseconds: report.milliseconds, comparisons: report.comparisons, sourceChangedDuringRun: report.sourceChangedDuringRun }));
}
if (require.main === module) main();
module.exports = { summarize, main };
