'use strict';

// Producer choices are explicit offline assumptions, never game restrictions.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const model = require('./simulate-reward-economy');
const reward = require('../src/server/reward-market');
const ROOT = path.resolve(__dirname, '..'), DEST = path.join(ROOT, '.tmp/reward-economy-sensitivity');
const price = id => model.items.get(id)?.basePrice || 0;
const hash = value => crypto.createHash('sha256').update(value).digest('hex');
const standard = { premiumShare: .5, producerShare: .35, rareProducers: true, seed: 17 };
const pendingCandidate = { speciesMarks: { fold: 12 }, dropChance: .1,
  procurementShares: { supply: .5, common: .15, rare: .35 }, fundingCoverageHours: 2 };
const stamp = { dataSHA256: hash(JSON.stringify({ economy: model.economy, catalogs: model.catalogs })),
  modelSHA256: hash(fs.readFileSync(path.join(ROOT, 'tools/simulate-reward-economy.js'))),
  allocatorSHA256: hash(fs.readFileSync(path.join(ROOT, 'src/server/reward-market.js'))) };

function profitTable() {
  const s = model.createModel({ ...standard, name: 'static-price-pressure', online: [100] });
  // Same actual demand family as the integer allocation reproduction. No
  // new goods are created, and the award recipient receives its real cash.
  for (let i = 0; i < 1000; i++) {
    const event = reward.awardActivity(s.book, s.rewardConfig, { eventId: `policy_static_${i}`,
      baseMarks: 18, tier: 1, mode: 'pve', allowGear: false,
      participants: [{ id: 'fixture', contribution: 1 }], now: s.now });
    s.wallets.hunter += event.awards[0].marks;
  }
  const supply = ['ammo9', 'medkit', 'repairKit'];
  const rare = [...s.book._catalog.values()].filter(row => row.tier >= 4
    && ['weapons', 'armor'].includes(row.category) && row.price <= (() => {
      const route = s.routes[row.tier - 1];
      return Math.max(s.rewardConfig.minBudget, route.baseXp * s.rewardConfig.budgetPerXp)
        * s.rewardConfig.gearTierMoney[row.tier - 1] * s.rewardConfig.dangerMoney[route.mode];
    })()).map(row => row.id);
  const sample = [...supply, 'knifeT5', 'weldedHelmetT5', 'pistolT5', 'leatherT5', 'bootsT5'];
  const record = label => {
    const allocation = reward.backedOrders(s.book, s.rewardConfig, price);
    return { label, futureBacking: s.book.treasury,
      rows: sample.map(id => {
        const quote = model.productionProfitQuote(s, id, allocation, supply.includes(id));
        return { ...quote, profitPerEffortSecond: Number.isFinite(quote.profitPerEffortSecond) ? quote.profitPerEffortSecond : null,
          quotedMarginBeforeBacking: quote.fullBid - quote.unitCost,
          quotedMarginPerGrossCraftSecond: (quote.fullBid - quote.unitCost) / quote.craftSeconds };
      }) };
  };
  for (const id of supply) reward.noteDemand(s.book, s.rewardConfig, id, 10000, s.now);
  for (const id of rare) reward.noteDemand(s.book, s.rewardConfig, id, 10, s.now);
  const initial = record('initial-author-price; current backed offers');
  for (let hour = 1; hour <= 13; hour++) {
    const now = s.now + hour * model.HOUR;
    for (const id of supply) reward.noteDemand(s.book, s.rewardConfig, id, 10000, now);
    for (const id of rare) reward.noteDemand(s.book, s.rewardConfig, id, 10, now);
    reward.tick(s.book, s.rewardConfig, price, now);
  }
  assert.equal(model.conservation(s).difference, 0);
  return { assumptions: ['Gross recursive work/gather effort, baseline0 skills/talents and50/50 owned/guest craft fees.',
    'The bid is executable only when backedQty>0; an unbacked price is not money or a promise.',
    'Supply auction net forecasts only one currently wallet-affordable output batch with actual tax/setup helpers; geographic/user willingness and independent competing producers are absent.',
    '13 hours of repeatedly missing demand moves prices through the real tick; static pressure is not a measured equilibrium.',
    'profit-per-work ranking combines gross craft seconds with10 seconds per weighted gathered input. Actual budgets and random returns are unchanged.'],
    initial, scarcity: record('13h unmet demand; actual maximum-scarcity quotes') };
}

function summary(row) {
  const sum = rows => rows.reduce((n, v) => n + v, 0);
  return { name: row.name, hours: row.series.length, parameters: row.parameters, kills: row.kills,
    plannedKills: row.plannedKills, completion: row.completedActivityFraction,
    netMoneyAdded: row.money.netMoneyAdded, netPerKill: row.kills ? row.money.netMoneyAdded / row.kills : 0,
    personalIssued: row.money.issuedPersonal, procurementIssued: row.money.issuedProcurement,
    procurementTransferred: row.money.transferredProcurement, burned: row.money.burned,
    reserve: row.money.heldReplacement, futureBacking: row.money.fundingAvailable,
    T5: row.gear[4], conservation: row.money.difference, restarted: row.restartedWithoutReseed,
    manufacturedGearByTier: [1, 2, 3, 4, 5].map(tier => sum(Object.entries(row.crafted)
      .filter(([id]) => model.items.get(id).tier === tier && ['weapons', 'armor'].includes(model.items.get(id).category)).map(([, q]) => q))),
    supplyManufactured: Object.fromEntries(['ammo9', 'medkit', 'repairKit'].map(id => [id, row.crafted[id] || 0])) };
}

let report;
const reportPath = path.join(DEST, 'production-priority.json');
if (process.argv.includes('--shortlist')) {
  report = JSON.parse(fs.readFileSync(reportPath)); assert.deepEqual(report.stamp, stamp, 'policy screen cache stale');
  const policy = (process.argv.find(arg => arg.startsWith('--policy=')) || '--policy=supply-cover').split('=')[1];
  assert.ok(['supply-cover', 'profit-per-work'].includes(policy));
  const configs = [{ id: 'current', overrides: {} }, { id: 'candidate', overrides: pendingCandidate }];
  // Paired current/candidate comparison after the allocator change. Old
  // fractional prefixes cannot stand in for a current calibration control.
  report.shortlist = [];
  for (const online of [1, 100, 1000, 10000]) for (const cfg of configs) {
    const name = `${policy}:${cfg.id}:${online}:24h`;
    const row = model.simulate({ ...standard, premiumShare: online === 1 ? 0 : .5, name,
      online: Array(24).fill(online), productionPriority: policy, rewardConfigOverrides: cfg.overrides });
    assert.equal(row.money.difference, 0); assert.equal(row.restartedWithoutReseed, true);
    report.shortlist.push(summary(row)); console.error(`Policy shortlist completed: ${name}`);
  }
} else {
  report = { schema: 'roa.rewardProducerPolicies.v1', stamp, concurrentNetworkTest: false,
    productionCalibrationApproved: false, defaultPolicyChanged: false,
    pendingCandidate, profit: profitTable(), screening: [],
    assumptions: ['Current producer defaults rotate the complete supply/gear list. Alternative policies are scenario choices, never production AI or enforced user behavior.',
      'supply-cover finishes the same existing upper supply targets before gear; it may overforecast kit needs and does not grant free materials/work/currency.',
      'profit-per-work ranks a quoted funded bid or stated pooled supply-auction opportunity. Actual transactions still require physical goods, full repair and cash/backing.',
      'Both resource budgets remain90 weighted inputs/900craft seconds per producer-hour, with existing premium gathering; scores do not add capacity.',
      'Same actual server formula/item/money/fees/wear/death paths. Mortality/recovery/fixed pistol routes and pooled liquidity remain assumptions.',
      'Pending coefficient candidate is a local test only: premium1.5, tier/danger and80/20 personal/procurement split remain unchanged.'] };
  for (const policy of ['rotate', 'supply-cover', 'profit-per-work']) for (const cfg of [
    { id: 'current', overrides: {} }, { id: 'candidate', overrides: pendingCandidate }]) {
    const name = `${policy}:${cfg.id}:100:12h`;
    const row = model.simulate({ ...standard, name, online: Array(12).fill(100),
      productionPriority: policy, rewardConfigOverrides: cfg.overrides });
    assert.equal(row.money.difference, 0);
    report.screening.push(summary(row)); console.error(`Policy screening completed: ${name}`);
  }
}
fs.mkdirSync(DEST, { recursive: true }); fs.writeFileSync(reportPath, JSON.stringify(report, null, 2) + '\n');
const rows = report.shortlist || report.screening;
const lines = ['# Producer policy sensitivity', '', 'Offline assumptions; no production coefficients or default policy changed.', '',
  '| Scenario | Hours | Activity completed | Net new marks | Net/kill | T5 received/requested |',
  '| --- | ---: | ---: | ---: | ---: | ---: |',
  ...rows.map(r => `| ${r.name} | ${r.hours} | ${(r.completion * 100).toFixed(2)}% | ${r.netMoneyAdded} | ${r.netPerKill.toFixed(2)} | ${r.T5.received}/${r.T5.wanted} |`),
  '', ...report.assumptions.map(value => `- ${value}`), ''];
fs.writeFileSync(path.join(DEST, 'production-priority.md'), lines.join('\n'));
console.log(JSON.stringify({ report: reportPath, rows: rows.map(row => ({ name: row.name, completion: row.completion,
  net: row.netMoneyAdded, T5: row.T5, conservation: row.conservation, restart: row.restarted })) }));
