'use strict';
const assert = require('node:assert/strict');
const model = require('./simulate-reward-economy');
const args = { name: 'controller-contract', online: Array(3).fill(100), premiumShare: .5,
  producerShare: .35, rareProducers: true, seed: 17 };
const baseline = model.simulate(args);
assert.equal(baseline.budgetControl, undefined, 'ordinary model silently enabled monetary regulation');
assert.equal(baseline.parameters.productionPriority, 'rotate');
const observed = model.simulate({ ...args, rewardBudgetControl: { mode: 'simulation' } });
assert.equal(observed.money.difference, 0);
assert.equal(observed.budgetControl.fullServerCoverage, false);
assert.equal(observed.budgetControl.scope, 'exercised-cohorts');
assert.match(observed.budgetControl.sourceSetHash, /^[a-f0-9]{64}$/);
assert.deepEqual(observed.budgetControl.coveredSources,
  ['auction', 'crafting-plots', 'repair-service', 'reward-market', 'site-crafting']);
assert.equal(observed.budgetControl.acceptedPlans, 0);
assert.ok(observed.budgetControl.decisions.slice(1).every(row =>
  ['infeasible-cash-only-personal-emission-floor', 'infeasible-full-reservation-policy'].includes(row.status)));
for (const row of observed.budgetControl.decisions) {
  assert.equal(row.viabilityPolicy.basis, 'cash-only-policy');
  assert.equal(row.viabilityPolicy.includesRealizedLootSales, false);
  assert.equal(row.viabilityPolicy.provesUniversalEconomicInfeasibility, false);
  assert.ok(row.money.mandatoryPersonalEmissionLower <= row.money.minimumFullReservationLower);
}
assert.deepEqual(observed.money, baseline.money, 'an infeasible proof quietly cut rewards');
assert.deepEqual(observed.series, baseline.series);
assert.deepEqual(observed.crafted, baseline.crafted);

// A separate real self-craft policy can temporarily have a feasible zero-cash
// interval. Actuation then uses actual cash/funding mutators, but returns to
// authored cash if later actual purchases break that proof. It is not used to
// repaint the default model green.
if (!process.argv.includes('--short')) {
  const alternate = { ...args, online: Array(8).fill(1), premiumShare: 0, stationOwnership: { own: 1 } };
  const ownBase = model.simulate(alternate);
  const ownControlled = model.simulate({ ...alternate, rewardBudgetControl: { mode: 'simulation' } });
  assert.equal(ownControlled.kills, ownBase.kills);
  assert.equal(ownControlled.money.difference, 0);
  assert.ok(ownControlled.budgetControl.acceptedPlans > 0);
  assert.ok(ownControlled.budgetControl.decisions.some(row => row.appliedFactorBps < 10000 && row.automaticChanges));
  assert.ok(ownControlled.budgetControl.decisions.some(row =>
    ['infeasible-cash-only-personal-emission-floor', 'infeasible-full-reservation-policy'].includes(row.status)));
  assert.ok(ownControlled.money.issuedPersonal < ownBase.money.issuedPersonal);
  console.log(JSON.stringify({ defaultInfeasibleAndUnchanged: true, sourceScope: observed.budgetControl.scope,
    viableAlternativePlans: ownControlled.budgetControl.acceptedPlans,
    alternativeMoneyGap: ownControlled.money.difference }));
} else console.log(JSON.stringify({ short: true, sourceScope: observed.budgetControl.scope,
  final: observed.budgetControl.decisions.at(-1), moneyGap: observed.money.difference,
  unchangedBaseline: true }));
console.log('Budget cohort adapter OK: explicit opt-in, actual mint/burn/custody scoped ledger, default rotate unchanged, cash-only policy and full future reservation explicitly separated from actual personal emission; no universal infeasibility claim.');
