'use strict';

// One current 24h control after the allocator fix, compared with the exact
// historical report prefix. No calibration overrides and no full-suite rerun.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const model = require('./simulate-reward-economy');
const sum = values => values.reduce((n, value) => n + value, 0);
const ROOT = path.resolve(__dirname, '..');
const old = JSON.parse(fs.readFileSync(path.join(ROOT, '.tmp/reward-economy-dynamics/report.json')));
const raw = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json')));
const hash = value => crypto.createHash('sha256').update(value).digest('hex');
const dataSHA256 = hash(JSON.stringify({ raw, catalogs: model.catalogs }));
const historical = JSON.parse(JSON.stringify(raw));
delete historical.rewardMarket.monetaryObservation;
const compatibleData = dataSHA256 === old.reproducibility.dataSHA256
  || hash(JSON.stringify({ raw: historical, catalogs: model.catalogs })) === old.reproducibility.dataSHA256;
assert.ok(compatibleData, 'author coefficients changed: old prefix is no longer a same-data comparison');
const row = model.simulate({ name: 'integer-procurement-baseline-100-24h', online: Array(24).fill(100),
  premiumShare: .5, producerShare: .35, rareProducers: true, seed: 17 });
assert.equal(row.money.difference, 0); assert.equal(row.restartedWithoutReseed, true);
const prefix = old.scenarios.find(s => s.name === 'baseline-100').series.slice(0, 24);
const previous = { evidence: 'exact24h prefix of historical48h fractional-procurement baseline; no extrapolation',
  kills: sum(prefix.map(s => s.kills)), plannedKills: sum(prefix.map(s => s.plannedKills)),
  netMoneyAdded: prefix.at(-1).netMoneyAdded, T5: null };
previous.completion = previous.kills / previous.plannedKills;
const result = { schema: 'roa.integerProcurementEvolution.v1', hours: 24, modeledActiveUsers: 100,
  concurrentNetworkTest: false, coefficientsChanged: false, dataSHA256,
  rewardMarketSHA256: hash(fs.readFileSync(path.join(ROOT, 'src/server/reward-market.js'))),
  simulatorSHA256: hash(fs.readFileSync(path.join(ROOT, 'tools/simulate-reward-economy.js'))),
  current: { kills: row.kills, plannedKills: row.plannedKills, completion: row.completedActivityFraction,
    netMoneyAdded: row.money.netMoneyAdded, personalIssued: row.money.issuedPersonal,
    procurementIssued: row.money.issuedProcurement, procurementTransferred: row.money.transferredProcurement,
    burned: row.money.burned, futureFunding: row.money.fundingAvailable,
    T5: row.gear[4], allTiers: row.gear,
    physicalResales: row.recycling.resoldUnits, distinctRewardModels: Object.keys(row.recycling.rewardModels).length,
    moneyGap: row.money.difference, restartWithoutReseed: row.restartedWithoutReseed },
  previous,
  change: { netMoneyAdded: row.money.netMoneyAdded - previous.netMoneyAdded,
    completion: row.completedActivityFraction - previous.completion },
  assumptions: old.assumptions,
  limits: ['Historical24h T5 prefix was not recorded, so no invented before/after T5 figure.',
    'Deterministic pooled cohort, not100 actual online clients or price inflation telemetry.',
    'Allocator fixes funding granularity; positive net issuance is not independently cured by it.',
    'No approved cash/drop/tier/premium/bootstrap/procurement-share tuning in this comparison.'] };
const destination = path.join(ROOT, '.tmp/reward-economy-sensitivity'); fs.mkdirSync(destination, { recursive: true });
fs.writeFileSync(path.join(destination, 'integer-evolution.json'), JSON.stringify(result, null, 2) + '\n');
console.log(JSON.stringify({ current: result.current, previous, change: result.change, report: 'integer-evolution.json' }));
