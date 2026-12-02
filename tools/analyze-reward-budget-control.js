'use strict';
// Closed-loop proof inside the exercised economic cohort, not the full server.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const model = require('./simulate-reward-economy');
const ROOT = path.resolve(__dirname, '..'), DEST = path.join(ROOT, '.tmp/reward-economy-sensitivity');
const hash = file => crypto.createHash('sha256').update(fs.readFileSync(path.join(ROOT, file))).digest('hex');
const standard = { producerShare: .35, rareProducers: true, seed: 17 };
const hours = Number((process.argv.find(arg => arg.startsWith('--hours=')) || '--hours=24').split('=')[1]);
assert.ok(Number.isInteger(hours) && hours >= 2 && hours <= 48);
const report = { schema: 'roa.rewardBudgetControlCohorts.v2', concurrentNetworkTest: false,
  productionEnabled: false, defaultProductionPriority: 'rotate', monetaryTargetGrowthBps: 0,
  hashes: { controller: hash('src/server/reward-budget-control.js'), model: hash('tools/simulate-reward-economy.js'),
    allocator: hash('src/server/reward-market.js'), authorEconomy: hash('data/kromka/economy.json') },
  assumptions: ['Only exercised-cohorts source/custody coverage is proven; global ledger coverage remainsfalse.',
    'Only new permissions can be reserved. Existing pending rewards, old future procurement promises, supply reserves and receipts are not modified.',
    'Viability is conditional on personal cash alone covering supplies, using the actual cohort premium fraction. Realized gear sales and opening liquidity are not attributed by route and are not credited. No result proves universal economic infeasibility.',
    'Mandatory personal emission bounds exclude future procurement permission. A full-reservation-policy failure means the chosen prospective reservation policy cannot fit, not that unfilled orders emitted cash.',
    'Viability uses actual preceding consumed quantities and the cheapest modeled producer quote covering actual fees/repair/material opportunity cost. Repeating that fulfilled throughput next interval is a stated assumption, not guaranteed stock.',
    'Solo self-provision uses actual outgoing crafting/service/market cash, not an invented payment to oneself; its default owned/guest mix remains unchanged.',
    'Zero monetary-growth target is an offline control scenario, not an approved production setting. Default rotation, XP, drop chance, premium1.5 and80/20 split are unchanged.',
    'An infeasible cash-only/reservation policy preserves authored new payouts and reports its conditional limit. It does not silently meet a cap by starving PvE.'], rows: [] };
for (const online of [1, 100, 1000, 10000]) {
  const row = model.simulate({ ...standard, name: `control-current:${online}:${hours}h`,
    online: Array(hours).fill(online), premiumShare: online === 1 ? 0 : .5,
    rewardBudgetControl: { mode: 'simulation', targetGrowthBps: 0 } });
  assert.equal(row.money.difference, 0);
  if (hours >= 24) assert.equal(row.restartedWithoutReseed, true);
  const last = row.budgetControl.decisions.at(-1);
  const statuses = {};
  for (const d of row.budgetControl.decisions) statuses[d.status] = (statuses[d.status] || 0) + 1;
  report.rows.push({ online, hours, completion: row.completedActivityFraction,
    netMoneyAdded: row.money.netMoneyAdded, moneyGap: row.money.difference,
    restartedWithoutReseed: row.restartedWithoutReseed, T5: row.gear[4],
    acceptedPlans: row.budgetControl.acceptedPlans, fallbacks: row.budgetControl.fallbacks,
    statusCounts: statuses, final: last, budgetControl: row.budgetControl });
  console.error(`Closed-loop cohort completed: ${online}:${hours}h`);
}
fs.mkdirSync(DEST, { recursive: true });
fs.writeFileSync(path.join(DEST, 'budget-control.json'), JSON.stringify(report, null, 2) + '\n');
console.log(JSON.stringify({ report: path.join(DEST, 'budget-control.json'), rows: report.rows.map(row => ({
  online: row.online, completion: row.completion, net: row.netMoneyAdded, status: row.final.status,
  mandatoryPersonalEmissionLower: row.final.money.mandatoryPersonalEmissionLower,
  minimumFullReservationLower: row.final.money.minimumFullReservationLower, targetAllowance: row.final.money.targetAllowance,
  realBurned: row.final.money.realBurned, acceptedPlans: row.acceptedPlans, moneyGap: row.moneyGap })) }));
