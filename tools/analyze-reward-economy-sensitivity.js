'use strict';

// Offline direction finding. No authored data or server coefficients change.
// Old 48h cases are reused only as their exact 24h prefix, never extrapolated.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const model = require('./simulate-reward-economy');
const reward = require('../src/server/reward-market');
const ROOT = path.resolve(__dirname, '..'), DEST = path.join(ROOT, '.tmp/reward-economy-sensitivity');
const sum = values => values.reduce((n, x) => n + x, 0), round = n => +n.toFixed(4);
const price = id => model.items.get(id)?.basePrice || 0;
const clone = value => JSON.parse(JSON.stringify(value));
const oldReport = JSON.parse(fs.readFileSync(path.join(ROOT, '.tmp/reward-economy-dynamics/report.json')));
const raw = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json')));
const dataSHA256 = crypto.createHash('sha256').update(JSON.stringify({ raw, catalogs: model.catalogs })).digest('hex');
const historicalRaw = clone(raw);
delete historicalRaw.rewardMarket.monetaryObservation;
const withoutTelemetrySHA256 = crypto.createHash('sha256').update(JSON.stringify({ raw: historicalRaw, catalogs: model.catalogs })).digest('hex');
const telemetryOnlyDifference = dataSHA256 !== oldReport.reproducibility.dataSHA256
  && withoutTelemetrySHA256 === oldReport.reproducibility.dataSHA256;
const referenceMatches = dataSHA256 === oldReport.reproducibility.dataSHA256 || telemetryOnlyDifference;
const rewardMarketSHA256 = crypto.createHash('sha256')
  .update(fs.readFileSync(path.join(ROOT, 'src/server/reward-market.js'))).digest('hex');
// Source recorded by the production rounding reproduction accompanying the
// original report. A new allocator requires a fresh paired calibration control.
const referenceAllocatorMatches = rewardMarketSHA256 === '602c1636b5adaf0db6148c7a22c7396e8936d03a5fc6a58c3c276fd57b9b961e';
const candidates = [
  { id: 'baseline', overrides: {} },
  { id: 'coverage-1', overrides: { fundingCoverageHours: 1 }, rationale: 'Capacity bound only; actual supply reserve is preserved.' },
  { id: 'fold-12', overrides: { speciesMarks: { fold: 12 } }, rationale: 'Preserve T1; cut the high-species cash base while retaining authored tier/danger and premium multipliers.' },
  { id: 'combined', overrides: { speciesMarks: { fold: 12 }, dropChance: .1,
    procurementShares: { supply: .5, common: .15, rare: .35 }, fundingCoverageHours: 2 },
    rationale: 'Less manufactured drop pressure, more rare backing, smaller unused future-issuance capacity; no tax, bootstrap or reserve deletion.' }
];
const standard = { premiumShare: .5, producerShare: .35, rareProducers: true, seed: 17 };
function state(overrides = {}) { return model.createModel({ ...standard, name: 'static', online: [100], rewardConfigOverrides: overrides }); }

function budgetAudit() {
  const s = state(), routes = s.routes.map(route => {
    const budget = Math.max(s.rewardConfig.minBudget, route.baseXp * s.rewardConfig.budgetPerXp)
      * s.rewardConfig.gearTierMoney[route.tier - 1] * s.rewardConfig.dangerMoney[route.mode];
    const all = [...model.items.values()].filter(item => item.tier === route.tier && ['weapons', 'armor'].includes(item.category));
    const eligible = all.filter(item => item.basePrice <= budget);
    const perRoute = 30 * route.shotsPerKill;
    const kitRate = perRoute * model.production.weaponShotWear(s.craftProfile)
      / model.production.fieldRepairRestore(s.craftProfile, route.gearId);
    const cost = perRoute * Math.ceil(price('ammo9') * s.rewardConfig.caravanSell[route.mode])
      + Math.ceil(price('medkit') * s.rewardConfig.caravanSell[route.mode])
      + kitRate * Math.ceil(price('repairKit') * s.rewardConfig.caravanSell[route.mode]);
    const rows = eligible.filter(item => model.recipes.has(item.id)).map(item => {
      const cost = model.modeledUnitCost(s, item.id), initialBid = Math.max(s.rewardConfig.minBuyPrice,
        Math.floor(item.basePrice * s.rewardConfig.priceShare));
      return { id: item.id, basePrice: item.basePrice, opportunityAndRepair: round(cost), initialBid,
        initialProfitable: initialBid >= cost, multiplierNeeded: round(cost / (item.basePrice * s.rewardConfig.priceShare)) };
    });
    return { tier: route.tier, species: route.species, baseMarks: route.baseMarks, budget, totalModels: all.length,
      affordable: eligible.length, craftableAffordable: rows.length,
      initiallyProfitable: rows.filter(row => row.initialProfitable).length,
      minBudgetEffective: s.rewardConfig.minBudget > route.baseXp * s.rewardConfig.budgetPerXp,
      nonpremiumCash30: route.cash, steadyShotKitAndMedCost30: round(cost),
      globalCashFloorFraction: round(cost / route.cash),
      t5Rows: route.tier === 5 ? rows : undefined };
  });
  const main = oldReport.scenarios.find(row => row.name === 'baseline-10000');
  return { routes, old48h10k: { personalIssued: main.money.issuedPersonal, procurementIssued: main.money.issuedProcurement,
    procurementTransferred: main.money.transferredProcurement, burned: main.money.burned,
    netMoneyAdded: main.money.netMoneyAdded, fundingRetired: main.money.fundingRetired,
    fundingAvailable: main.money.fundingAvailable, T5: main.gear[4] },
    finding: '74/90 T5 models are affordable and all have recipes; initial procurement bids are below modeled opportunity+repair cost. Rare backing is shared by T4/T5 and per-model quantity is floored. A global 20% cash cut already fails the T1 steady consumable estimate. minBudget changes below 50 do not affect the selected hunting routes.' };
}

function fundingMicrocycles() {
  const out = [];
  for (const pressure of [.02, .3]) for (const coverage of [1, 2, 4]) {
    const cfg = reward.normalizeConfig({ ...model.config, fundingCoverageHours: coverage });
    const book = reward.attachCatalog(reward.normalizeState({}, cfg, model.START), model.catalogs.itemCatalog.items);
    reward.bootstrap(book, cfg, [{ id: 'pistol', qty: 1 }], 'micro', model.START);
    book.supplyReserve.ammo9 = 500; // Actual opening money, never future-issuance backing.
    let personal = 0, producer = 0, heldPistol = 0, fraction = 0;
    for (let hour = 0; hour < 12; hour++) {
      const now = model.START + hour * model.HOUR;
      for (let i = 0; i < 1000; i++) {
        const result = reward.awardActivity(book, cfg, { eventId: `micro_${hour}_${i}`, tier: 1, mode: 'pve',
          baseMarks: 18, baseXp: 25, allowGear: false,
          participants: [{ id: 'hunter', contribution: 1 }], now });
        personal += result.awards[0].marks;
        fraction += pressure;
        if (fraction >= 1 - 1e-9) {
          fraction -= 1;
          const drawn = reward.drawAuthoredLoot(book, cfg, [{ id: 'pistol', qty: 1 }], { now, minCondition: 100 });
          heldPistol += sum(drawn.loot.map(row => row.qty));
        }
        const offer = reward.availableOrder(book, cfg, 'pistol', price('pistol'));
        if (heldPistol && offer.qty) {
          const quote = reward.quoteSale(book, cfg, [{ id: 'pistol', qty: 1, condition: 100 }], price);
          assert.ok(quote.ok);
          const sale = reward.applySale(book, cfg, quote, price, now); assert.ok(sale.ok);
          producer += sale.paid; heldPistol--;
        }
      }
      reward.tick(book, cfg, price, now + model.HOUR);
      assert.equal(book.supplyReserve.ammo9, 500, 'future-backing trim burned actual supply revenue');
      assert.equal(heldPistol + reward.stockCount(book, 'pistol'), 1, 'resale cycle fabricated physical gear');
      assert.equal(book.metrics.issued + book.metrics.procurementIssued, personal + producer, 'micro monetary conservation');
      assert.equal(cfg.startingTreasury + book.metrics.funded - book.metrics.procurementIssued - book.metrics.retiredFunding, book.treasury);
    }
    out.push({ pressure, fundingCoverageHours: coverage, personal, procurementIssued: book.metrics.procurementIssued,
      netMoneyAdded: personal + producer, retiredFutureFunding: book.metrics.retiredFunding,
      futureFunding: book.treasury, actualSupplyReserve: 500, difference: 0 });
  }
  return { assumptions: '12h, 1000 T1 activities/hour, one initial fixed-SKU pistol, actual award/draw/sale/tick mutators. Low/high single-SKU recycling pressure is a controlled capacity probe, not a population or production forecast.', rows: out };
}

function summary(row) {
  return { name: row.name, hours: row.series.length, plannedKills: row.plannedKills, kills: row.kills,
    completion: row.completedActivityFraction, netMoneyAdded: row.money.netMoneyAdded,
    netPerKill: round(row.kills ? row.money.netMoneyAdded / row.kills : 0),
    personalIssued: row.money.issuedPersonal, procurementIssued: row.money.issuedProcurement,
    burned: row.money.burned, futureFunding: row.money.fundingAvailable, retiredFutureFunding: row.money.fundingRetired,
    actualSupplyReserve: row.money.heldReplacement, T5: row.gear[4],
    physicalResales: row.recycling.resoldUnits, difference: row.money.difference,
    recipeTiersProduced: [1, 2, 3, 4, 5].map(tier => ({ tier, units: sum(Object.entries(row.crafted)
      .filter(([id]) => model.items.get(id).tier === tier && ['weapons', 'armor'].includes(model.items.get(id).category)).map(([, qty]) => qty)) })) };
}
function screening() {
  const out = [];
  for (const candidate of candidates) {
    const row = model.simulate({ ...standard, online: Array(12).fill(100), name: candidate.id,
      rewardConfigOverrides: candidate.overrides });
    if (candidate.id === 'baseline' && referenceMatches && referenceAllocatorMatches) {
      const old = oldReport.scenarios.find(row => row.name === 'baseline-100');
      assert.equal(row.money.netMoneyAdded, old.series[11].netMoneyAdded, 'reference prefix differs after model adapter change');
      assert.equal(row.kills, sum(old.series.slice(0, 12).map(row => row.kills)));
    }
    out.push({ ...summary(row), overrides: candidate.overrides, rationale: candidate.rationale });
    console.error(`Sensitivity screening completed: ${candidate.id}`);
  }
  return out;
}
function shortlist(candidate) {
  assert.ok(referenceMatches, 'reference authored data changed; fresh paired baseline is required before shortlist');
  assert.ok(referenceAllocatorMatches, 'procurement allocator changed; old prefixes are historical evidence, not a paired calibration baseline');
  const cases = [1, 100, 1000, 10000].map(online => ({ name: `baseline-${online}`, online, premiumShare: online === 1 ? 0 : .5, producerShare: .35 }));
  cases.push({ name: 'premium-0', online: 1000, premiumShare: 0, producerShare: .35 },
    { name: 'premium-100pct', online: 1000, premiumShare: 1, producerShare: .35 },
    { name: 'no-producers-finite-seed', online: 100, premiumShare: 0, producerShare: 0, rareProducers: false });
  return cases.map(input => {
    const old = oldReport.scenarios.find(row => row.name === input.name), prefix = old.series.slice(0, 24);
    const row = model.simulate({ ...standard, ...input, name: `${candidate.id}:${input.name}`,
      online: Array(24).fill(input.online), rewardConfigOverrides: candidate.overrides });
    const reference = { evidence: 'exact 24h prefix of already passed authored-baseline 48h report',
      hours: 24, kills: sum(prefix.map(row => row.kills)), plannedKills: sum(prefix.map(row => row.plannedKills)),
      netMoneyAdded: prefix[23].netMoneyAdded, T5: null };
    reference.completion = round(reference.kills / reference.plannedKills);
    reference.netPerKill = round(reference.kills ? reference.netMoneyAdded / reference.kills : 0);
    console.error(`Sensitivity shortlist completed: ${input.name}`);
    return { ...summary(row), baselinePrefix: reference,
      change: { netMoneyAdded: row.money.netMoneyAdded - reference.netMoneyAdded,
        completedFraction: round(row.completedActivityFraction - reference.completion) } };
  });
}
const stamp = { dataSHA256, simulatorSHA256: crypto.createHash('sha256')
  .update(fs.readFileSync(path.join(ROOT, 'tools/simulate-reward-economy.js'))).digest('hex'),
  rewardMarketSHA256 };
const reportPath = path.join(DEST, 'report.json');
const action = process.argv.includes('--shortlist') ? 'shortlist' : 'screen';
let report;
if (action === 'shortlist') {
  report = JSON.parse(fs.readFileSync(reportPath)); assert.deepEqual(report.stamp, stamp, 'screen cache is stale');
  report.referenceMatches = referenceMatches; report.telemetryOnlyDifference = telemetryOnlyDifference;
  report.withoutTelemetrySHA256 = withoutTelemetrySHA256;
  assert.deepEqual(report.screening.map(row => ({ id: row.name, overrides: row.overrides })),
    candidates.map(row => ({ id: row.id, overrides: row.overrides })), 'candidate screen cache is stale');
  if (referenceAllocatorMatches) {
    const control = report.screening.find(row => row.name === 'baseline');
    const old = oldReport.scenarios.find(row => row.name === 'baseline-100');
    assert.equal(control.netMoneyAdded, old.series[11].netMoneyAdded, 'current-data baseline prefix differs');
    assert.equal(control.kills, sum(old.series.slice(0, 12).map(row => row.kills)));
  }
  const selected = (process.argv.find(arg => arg.startsWith('--candidate=')) || '--candidate=combined').split('=')[1];
  const candidate = candidates.find(row => row.id === selected); assert.ok(candidate && candidate.id !== 'baseline');
  report.shortlist = { candidate, rows: shortlist(candidate) };
} else {
  const canon = clone(model.config);
  report = { schema: 'roa.rewardEconomySensitivity.v1', stamp, referenceMatches, telemetryOnlyDifference, referenceAllocatorMatches,
    withoutTelemetrySHA256, productionCalibrationApproved: false,
    concurrentNetworkTest: false, budgets: budgetAudit(), microcycles: fundingMicrocycles(), screening: screening(),
    assumptions: [
      'Current author prices, recipes, stock, tier/danger multipliers, 80/20 funding and premium1.5 unchanged.',
      'Sensitivity configs live only in each simulation; no server/data writes or module-global swaps.',
      '12h screening and one 24h candidate shortlist are direction finding, not 48h extrapolations.',
      'Cohorts use existing fixed pistol routes, perfect pooled liquidity, 90 weighted inputs/900 craft seconds per producer-hour; tool wear/travel/resource contention and other live monetary services are excluded.',
      'Mortality/recovery/resale/med-use are stated model assumptions, not measured actual players.',
      'Solo currently reserves self-produced supplies and does not deliver producer inventory to procurement; surplus gear production is a model policy, not a production server restriction.',
      'A positive procurement sale emits only backed future funding or transfers actual replacement reserves; reducing virtual capacity never deletes physical reserves.',
      'Without producers the unchanged finite stock must eventually run out; extending bootstrap is not a permanent solution.',
      'A smaller net balance is not automatically a better patch if activity fails. Liquidity growth and price inflation are different measurements.'
    ] };
  assert.deepEqual(clone(model.config), canon);
}
fs.mkdirSync(DEST, { recursive: true }); fs.writeFileSync(reportPath, JSON.stringify(report, null, 2) + '\n');
const rows = report.shortlist?.rows || report.screening;
const lines = ['# Offline reward-economy parameter sensitivity', '',
  'Candidate exploration only. No production calibration is approved; this is not an online load test.', '',
  '| Case | Hours | Completed activity | Net added marks | T5 supplied/requested |',
  '| --- | ---: | ---: | ---: | ---: |',
  ...rows.map(row => `| ${row.name} | ${row.hours} | ${(row.completion * 100).toFixed(2)}% | ${row.netMoneyAdded} | ${row.T5.received}/${row.T5.wanted} |`), '',
  '## Assumptions and limits', '', ...report.assumptions.map(row => `- ${row}`), ''];
fs.writeFileSync(path.join(DEST, 'report.md'), lines.join('\n'));
console.log(JSON.stringify({ report: reportPath, microcycles: report.microcycles.rows, cases: rows.map(row => ({ name: row.name,
  completion: row.completion, net: row.netMoneyAdded, T5: row.T5, change: row.change })) }));
