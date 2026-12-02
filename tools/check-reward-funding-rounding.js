'use strict';

// Production fund behavior plus a narrow historical-floor comparison, not a
// source-string check and not a repetition of the population model.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const crypto = require('node:crypto');
const market = require('../src/server/reward-market');
const controller = require('../src/server/reward-budget-control');
const model = require('./simulate-reward-economy');
const cfg = model.config, NOW = model.START, clone = value => structuredClone(value);
const create = raw => market.normalizeState(raw || { treasury: 0 }, cfg, NOW);

{
  const book = create(); let personal = 0;
  for (let i = 0; i < 5; i++) personal += market.fund(book, cfg, 1);
  assert.equal(book.metrics.funded, 1); assert.equal(book.treasury, 1); assert.equal(personal, 4);
  assert.equal(book.fundingRemainder, 0);
}
for (const budget of [0, 5]) {
  const book = create({ treasury: 0, fundingRemainder: .999999999999 });
  const result = market.awardActivity(book, cfg, { eventId: `legacy_${budget}`, baseMarks: budget,
    baseXp: 7, tier: 1, mode: 'peaceful', allowGear: false,
    participants: [{ id: 'fixture', contribution: 1 }] });
  assert.equal(result.funding, budget / 5); assert.equal(result.awards[0].marks, budget * .8);
  assert.ok(book.fundingRemainder >= 0 && book.fundingRemainder < 1);
  assert.equal(book.metrics.issued + book.metrics.funded, budget);
  const bounds = controller.budgetProof({ baselineBudget: budget, activityCount: 1 });
  assert.ok(book.metrics.funded <= bounds.futureFundingPermissionUpper);
}

// Restart and receipt replay keep the already frozen grant unchanged.
{
  const book = create(); let issued = 0, total = 0;
  for (let i = 0; i < 2; i++) {
    const result = market.awardActivity(book, cfg, { eventId: `restart_${i}`, baseMarks: 1,
      tier: 1, mode: 'peaceful', allowGear: false, participants: [{ id: 'fixture', contribution: 1 }] });
    issued += result.awards[0].marks; total++;
  }
  const restored = create(clone(book)), before = clone(restored);
  assert.equal(market.awardActivity(restored, cfg, { eventId: 'restart_0' }).replay, true);
  assert.deepEqual(restored, before);
  for (let i = 2; i < 5; i++) {
    const input = { eventId: `restart_${i}`, baseMarks: 1, tier: 1, mode: 'peaceful', allowGear: false,
      participants: [{ id: 'fixture', contribution: 1 }] };
    const a = market.awardActivity(book, cfg, input), b = market.awardActivity(restored, cfg, input);
    assert.deepEqual(a, b); issued += b.awards[0].marks; total++;
  }
  assert.deepEqual(restored, book); assert.equal(issued + restored.treasury, total);
  assert.equal(restored.metrics.funded, 1);
}

const source = fs.readFileSync('src/server/reward-market.js', 'utf8');
const start = source.indexOf('function fund('), end = source.indexOf('\n}', start);
const helperStart = source.indexOf('const number ='), helperEnd = source.indexOf('const clean =', helperStart);
const oldFunction = source.slice(start, end + 2).replace('Math.floor(exact)', 'Math.floor(exact + 1e-9)');
const context = vm.createContext({ Math, Number, treasuryShareForTier: market.treasuryShareForTier });
vm.runInContext(source.slice(helperStart, helperEnd) + '\n' + oldFunction + '\nglobalThis.oldFund = fund;', context);
assert.equal(context.oldFund(create({ treasury: 0, fundingRemainder: .999999999999 }), cfg, 0), -1,
  'historical trace no longer reproduces the actual prior epsilon behavior');
const values = model.routeProfiles.map(route => Math.floor(route.baseMarks * cfg.tierMoney[route.tier - 1] * cfg.dangerMoney[route.mode]));
const traces = [];
for (const input of [...values.map(value => ({ label: `route_${value}`, values: [value], count: 1000 })),
  { label: 'mixed_production_routes', values, count: 10000 }]) {
  const old = create(), current = create(); let oldIssued = 0, newIssued = 0, differingEvents = 0;
  for (let i = 0; i < input.count; i++) {
    const amount = input.values[i % input.values.length], premium = i % 2 ? 1.5 : 1;
    const a = context.oldFund(old, cfg, amount), b = market.fund(current, cfg, amount);
    oldIssued += Math.floor(a * premium); newIssued += Math.floor(b * premium);
    if (a !== b) differingEvents++;
    assert.ok(b >= 0); assert.ok(current.fundingRemainder >= 0 && current.fundingRemainder < 1);
  }
  traces.push({ label: input.label, events: input.count, differingEvents,
    oldPersonal: oldIssued, newPersonal: newIssued,
    oldFunding: old.metrics.funded, newFunding: current.metrics.funded });
}
console.log(JSON.stringify({ sourceSHA256: crypto.createHash('sha256').update(source).digest('hex'),
  boundaryAndRestart: true, traces,
  scope: 'Canonical fixture traces at current route budgets. Previous population runs used the pre-fix SHA; this is not a new population simulation.' }));
console.log('Reward funding rounding OK: exact small canonical cycle, legacy near-one zero/nonnegative and base5 boundary, promise conservation, restart/replay, bounded production-value prior/new traces.');
