'use strict';
const assert = require('node:assert/strict');
const control = require('../src/server/reward-budget-control');
const monetary = require('../src/server/monetary-ledger');
const observation = require('../src/server/economy-observation');
const reward = require('../src/server/reward-market');
const HOUR = 3600000, START = Date.UTC(2026, 9, 14), clone = value => structuredClone(value);
const config = control.normalizeConfig({ mode: 'simulation', windowHours: 2 });
function custody(owned, extra = {}) {
  const rows = { accountMarks: { circulating: owned, frozen: 0, total: owned }, ...extra };
  const circulating = Object.values(rows).reduce((n, r) => n + r.circulating, 0);
  const frozen = Object.values(rows).reduce((n, r) => n + r.frozen, 0);
  return { total: circulating + frozen, circulating, frozen, pending: 0, byCustody: rows, unresolved: [] };
}
function fixture({ issue = 100, burned = 90, npcIssue = 0, cost = 10 } = {}) {
  const opening = custody(1000);
  let ledger = monetary.initialize(opening, { 'reward-market': {}, repair: {}, npc: {} }, START);
  ledger = monetary.audit(ledger, opening, START);
  let observed = observation.sample(null, ledger, observation.normalizeConfig({ windowHours: 2 }), START);
  const proof = now => ({ scope: 'exercised-cohorts', complete: true, from: START, through: now,
    sourceSetHash: control.sourceSetHash(ledger) });
  const supplies = [{ requiredQty: cost, availableQty: 1000, unitPrice: 1,
    makerUnitCostMicros: 500000, makerNetUnitPriceMicros: 1000000 }];
  const viability = at => ({ at, routes: [{ baselineBudget: 10, activityCount: 10, premiumCount: 0, supplies }] });
  const first = control.evaluate({ ledger, observation: observed, custody: opening, coverage: proof(START),
    viability: viability(START), config, now: START });
  ledger = monetary.syncCumulative(ledger, { 'reward-market': { issued: issue }, repair: { burned }, npc: { issued: npcIssue } }, START + HOUR);
  const current = custody(1000 + issue - burned, { npcWallets: { circulating: npcIssue, frozen: 0, total: npcIssue } });
  ledger = monetary.audit(ledger, current, START + HOUR);
  observed = observation.sample(observed, ledger, observation.normalizeConfig({ windowHours: 2 }), START + HOUR);
  return { state: first.state, ledger, observation: observed, custody: current,
    coverage: proof(START + HOUR), viability: viability(START + HOUR), config, now: START + HOUR, first };
}

{
  const f = fixture(), before = clone(f);
  const decision = control.evaluate(f);
  assert.equal(f.first.automaticChanges, false); assert.ok(f.first.reasons.includes('warming-up'));
  assert.equal(decision.status, 'ready'); assert.equal(decision.appliedFactorBps, 9750);
  assert.equal(decision.money.targetAllowance, 180); assert.equal(decision.money.realBurned, 90);
  assert.ok(decision.money.mandatoryPersonalEmissionLower <= 180);
  assert.equal(decision.viabilityPolicy.basis, 'cash-only-policy');
  assert.equal(decision.viabilityPolicy.includesRealizedLootSales, false);
  assert.equal(decision.viabilityPolicy.provesUniversalEconomicInfeasibility, false);
  assert.deepEqual(f, before, 'pure control mutated a ledger/custodian/old promise');
  const next = control.planNewBudget(decision.state, decision, { baselineBudget: 10, activityCount: 20,
    premiumCount: 0, requiredPersonalCash: 10, expectedRevision: decision.state.revision, at: f.now });
  assert.equal(next.ok, true); assert.equal(next.proof.baseBudget, 180);
  assert.equal(next.proof.futureFundingPermissionUpper, 36); assert.equal(next.proof.personalCashLower, 144);
  assert.equal(control.planNewBudget(next.state, decision, { baselineBudget: 10, activityCount: 20,
    expectedRevision: decision.state.revision, at: f.now }).status, 'budget-revision-changed');
  assert.equal(control.planNewBudget(next.state, decision, { baselineBudget: 10, activityCount: 20,
    expectedRevision: next.state.revision, at: f.now }).status, 'prospective-window-exhausted');
  assert.equal(control.planNewBudget(next.state, decision, { baselineBudget: 1, activityCount: 1,
    expectedRevision: next.state.revision, at: decision.validUntil }).status, 'budget-proof-expired');
  assert.equal(control.planNewBudget({ ...next.state, policyRevision: 99 }, decision, { baselineBudget: 1,
    activityCount: 1, expectedRevision: next.state.revision, at: f.now }).status, 'budget-policy-changed');
  const restarted = control.normalizeState(JSON.parse(JSON.stringify(next.state)), f.now);
  assert.deepEqual(restarted, next.state);
  const sameTime = control.evaluate({ ...f, state: decision.state });
  assert.equal(sameTime.state.factorBps, decision.state.factorBps, 'repeated evaluation advanced slew');
  assert.equal(sameTime.state.smoothedTargetBps, decision.state.smoothedTargetBps, 'repeated evaluation advanced EMA');
}

// Compare actual mandatory cash and separate prospective reservation to the
// real80/20/premium mutator. An unfilled procurement permission emits no cash.
{
  const cfg = reward.normalizeConfig({ startingTreasury: 0 });
  for (const budget of [0, 1, 2, 7, 22, 100, 437]) for (const premiumCount of [0, 5, 10]) for (const remainder of [0, .2, .8, .999999]) {
    const book = reward.normalizeState({ treasury: 0, fundingRemainder: remainder }, cfg, START);
    for (let i = 0; i < 10; i++) reward.awardActivity(book, cfg, { eventId: `bound_${i}`, baseMarks: budget,
      tier: 1, mode: 'peaceful', allowGear: false, baseXp: 3,
      participants: [{ id: 'fixture', contribution: 1, marksMultiplier: i < premiumCount ? 1.5 : 1 }] });
    const proof = control.budgetProof({ baselineBudget: budget, activityCount: 10, premiumCount });
    assert.ok(book.metrics.issued >= proof.mandatoryPersonalEmissionLower);
    assert.ok(book.metrics.issued <= proof.mandatoryPersonalEmissionUpper);
    assert.ok(book.metrics.issued + book.metrics.funded <= proof.maxNewPermissionReservation);
    assert.ok(book.metrics.issued + book.metrics.funded >= proof.fullReservationLower);
    assert.ok(book.metrics.funded <= proof.futureFundingPermissionUpper);
    assert.equal(book.metrics.procurementIssued, 0);
    assert.equal(proof.personalCashLower, proof.basePersonalCashLower + proof.premiumBonusLower);
    assert.equal(proof.personalCashUpper, proof.basePersonalCashUpper + proof.premiumBonusUpper);
    assert.equal(book.metrics.activities, 10);
  }
  const premium = control.budgetProof({ baselineBudget: 100, activityCount: 2, premiumCount: 2 });
  assert.equal(premium.personalCashLower, 240); assert.equal(premium.basePersonalCashLower, 160);
  assert.equal(premium.mandatoryPersonalEmissionLower, 240);
  assert.equal(premium.maxNewPermissionReservation, 280);
  assert.equal(premium.futureFundingPermissionUpper, 40);
  const zero = control.budgetProof({ baselineBudget: 0, activityCount: 100, premiumCount: 100 });
  assert.equal(zero.mandatoryPersonalEmissionUpper, 0); assert.equal(zero.maxNewPermissionReservation, 0);
}

// Distinguish cash-only personal-income policy from the stricter policy of
// reserving all future procurement. Neither rules out actual sold-loot income.
{
  const f = fixture({ cost: 80, burned: 70 }), before = clone(f);
  const d = control.evaluate(f);
  assert.equal(d.status, 'infeasible-cash-only-personal-emission-floor'); assert.equal(d.automaticChanges, false);
  assert.equal(d.state.factorBps, 10000); assert.ok(d.money.mandatoryPersonalEmissionLower > d.money.targetAllowance);
  assert.equal(control.planNewBudget(d.state, d, { baselineBudget: 10, activityCount: 10 }).ok, false);
  assert.deepEqual(f, before);
  const reserved = control.evaluate(fixture({ cost: 80 }));
  assert.equal(reserved.status, 'infeasible-full-reservation-policy');
  assert.equal(reserved.money.mandatoryPersonalEmissionLower, 160);
  assert.equal(reserved.money.minimumFullReservationLower, 200);
  assert.ok(reserved.money.mandatoryPersonalEmissionLower <= reserved.money.targetAllowance);
  assert.ok(reserved.money.minimumFullReservationLower > reserved.money.targetAllowance);
  const old = control.evaluate({ ...fixture(), commitments: { pendingPersonal: 150, futureProcurement: 50 } });
  assert.equal(old.status, 'infeasible-cash-only-personal-emission-floor'); assert.equal(old.money.oldPromises, 200);
}

// A shared factor is more restrictive than independent route budgets. Never
// turn that policy restriction into a universal monetary impossibility claim.
{
  const supplies = cost => [{ requiredQty: cost, availableQty: 1000, unitPrice: 1,
    makerUnitCostMicros: 500000, makerNetUnitPriceMicros: 1000000 }];
  const proof = control.viabilityProof([{ baselineBudget: 10, activityCount: 10, supplies: supplies(80) },
    { baselineBudget: 100, activityCount: 10, supplies: supplies(10) }]);
  assert.equal(proof.mandatoryPersonalEmissionLower, 96);
  assert.equal(proof.minimumFullReservationLower, 120);
  assert.equal(proof.uniformMinimumFullReservationLower, 1100);
  const actual = control.viabilityProof([{ baselineBudget: 100, activityCount: 1, premiumCount: 1,
    supplies: supplies(100) }]);
  const nonpremium = control.viabilityProof([{ baselineBudget: 100, activityCount: 1, premiumCount: 1,
    supplies: supplies(100), cashOnlyIncomePolicy: 'nonpremium' }]);
  assert.equal(actual.complete, true); assert.ok(actual.floorBps < 10000);
  assert.equal(nonpremium.complete, false);
  assert.ok(nonpremium.reasons.includes('author-budget-below-cash-only-policy'));
  assert.equal(actual.provesUniversalEconomicInfeasibility, false);
  assert.throws(() => control.viabilityProof([{ baselineBudget: 10, activityCount: 1,
    supplies: supplies(1), cashOnlyIncomePolicy: 'unbounded-unsold-gear' }]), /income policy/);
}

// NPC-only or frozen-only growth cannot cut a player's reward. Human escrow
// transfers preserve the owner aggregate and are not economic consumption.
{
  const f = fixture({ issue: 0, burned: 0, npcIssue: 1000000 });
  const d = control.evaluate(f);
  assert.equal(d.appliedFactorBps, 10000); assert.equal(d.money.excess, 0);
  const frozen = clone(f); frozen.custody.byCustody.npcWallets = { circulating: 0, frozen: 1000000, total: 1000000 };
  assert.equal(control.evaluate(frozen).money.excess, 0);
  assert.deepEqual(control.humanCustody(custody(500, { marketEscrow: { circulating: 500, frozen: 0, total: 500 } })),
    { liquid: 500, owned: 1000 });
}

// All weak proof states freeze automatic policy; no gap0=>global proof shortcut.
{
  const base = fixture();
  const mutate = change => { const f = clone(base); change(f); const d = control.evaluate(f); assert.equal(d.automaticChanges, false); assert.equal(d.state.factorBps, 10000); return d; };
  assert.ok(mutate(f => { f.coverage.scope = 'global'; }).reasons.includes('coverage-incomplete'));
  assert.ok(mutate(f => { f.coverage.sourceSetHash = 'unproven'; }).reasons.includes('coverage-incomplete'));
  assert.ok(mutate(f => { f.ledger.lastAudit.gap = 1; }).reasons.includes('accounting-unresolved'));
  assert.ok(mutate(f => { f.now += 180000; f.coverage.through = f.now; }).reasons.includes('audit-stale'));
  assert.ok(mutate(f => { f.ledger.lastAudit.unresolved = [{}]; }).reasons.includes('accounting-unresolved'));
  assert.ok(mutate(f => { f.observation.head = { issued: 0, burned: 0, transferred: 0 };
    f.observation.buckets = []; }).reasons.includes('observation-pending'));
  assert.ok(mutate(f => { f.viability.routes[0].supplies[0].availableQty = 0; }).reasons.includes('supply-unavailable'));
  assert.ok(mutate(f => { f.viability.routes[0].supplies[0].makerNetUnitPriceMicros = 0; }).reasons.includes('supply-maker-unprofitable'));
  const dry = control.evaluate({ ...base, config: control.normalizeConfig({ mode: 'dry-run', windowHours: 2 }) });
  assert.equal(dry.automaticChanges, false);
  const unsafe = clone(base); unsafe.viability.routes[0].activityCount = Number.MAX_SAFE_INTEGER;
  assert.throws(() => control.evaluate(unsafe), /safe range/);
  const bad = clone(base); bad.custody.byCustody.accountMarks.circulating = .5;
  assert.throws(() => control.evaluate(bad), /Invalid/);
  assert.throws(() => control.normalizeState({ version: 1, samples: Array(339).fill({}) }, START), /unbounded/);
  assert.throws(() => control.normalizeConfig({ mode: 'automatic-production' }), /explicit simulation/);
}
console.log('Reward budget control OK: actual mandatory personal cash including premium is separate from full future permission, unfilled orders never imply cash issuance, scoped cash-only viability is not universal economic necessity, reservation-policy/status distinction, weak-proof freeze, EMA/restart/revision; default dry-run.');
