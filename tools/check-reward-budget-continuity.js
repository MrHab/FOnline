#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const control = require('../src/server/reward-budget-control');
const money = require('../src/server/monetary-ledger');
const observation = require('../src/server/economy-observation');
const START = Date.UTC(2026, 9, 14), MINUTE = 60000, HOUR = 3600000;
const config = control.normalizeConfig({ mode: 'simulation' });
const copy = value => structuredClone(value);
let passed = 0;

function custody(marks) {
  return { total: marks, circulating: marks, frozen: 0, pending: 0,
    byCustody: { accountMarks: { circulating: marks, frozen: 0, total: marks } }, unresolved: [] };
}
function harness(api = 'recommendLive') {
  let state, ledger = money.initialize(custody(1000), { 'reward-market': {}, repair: {} }, START);
  ledger = money.audit(ledger, custody(1000), START);
  let observed = observation.sample(null, ledger, observation.normalizeConfig(config), START);
  function tick(elapsed, { admit = true, mutate } = {}) {
    const now = START + elapsed, minutes = Math.floor(elapsed / MINUTE);
    const current = custody(1000 + minutes);
    ledger = money.syncCumulative(ledger, { 'reward-market': { issued: minutes * 10 }, repair: { burned: minutes * 9 } }, now);
    ledger = money.audit(ledger, current, now);
    observed = observation.sample(observed, ledger, observation.normalizeConfig(config), now);
    const coverage = { complete: true, scope: 'exercised-cohorts', manifestHash: 'a'.repeat(64),
      sourceSetHash: control.sourceSetHash(ledger), from: START, through: now, unresolved: [] };
    const input = { ledger, observation: observed, custody: current, config, now,
      ...(api === 'recommendLive' ? { controlState: state, coverageAssessment: coverage }
        : { state, coverage, viability: { at: now, routes: [{ baselineBudget: 100,
          activityCount: 10, premiumCount: 0, supplies: [{ requiredQty: 1, availableQty: 1000,
            unitPrice: 1, makerUnitCostMicros: 500000, makerNetUnitPriceMicros: 1000000 }] }] } }) };
    mutate?.(input);
    if (!admit) return input;
    const before = copy(input), result = control[api](input);
    assert.deepEqual(input, before, 'controller mutated accepted input');
    state = result.controlState || result.state;
    return { input, result, state, reasons: result.decision?.reasons || result.reasons };
  }
  return { tick };
}
function warmed(api = 'recommendLive') {
  const h = harness(api);
  for (let minute = 0; minute <= 55; minute += 5) h.tick(minute * MINUTE + 5000);
  return { h, final: h.tick(HOUR + 10000) };
}
function invoke(api, input, state, mutate) {
  const args = copy(input);
  if (api === 'recommendLive') args.controlState = state; else args.state = state;
  mutate?.(args);
  const before = copy(args), result = control[api](args);
  assert.deepEqual(args, before);
  return { input: args, result, state: result.controlState || result.state,
    reasons: result.decision?.reasons || result.reasons };
}
function check(name, run) {
  try { run(); passed++; } catch (error) { error.message = `${name}: ${error.message}`; throw error; }
}

for (const api of ['recommendLive', 'evaluate']) {
  check(`${api}: fresh state starts ordinary warm-up`, () => {
    const first = harness(api).tick(5000);
    assert.ok(first.reasons.includes('custody-warming-up'));
    assert.equal(first.reasons.includes('custody-continuity-unconfirmed'), false);
    assert.equal(first.state.custodyContinuity.lastValidAt, START + 5000);
    assert.equal(first.state.samples.length, 1);
  });
  check(`${api}: 60:05 hourly spacing with frequent valid admissions keeps history`, () => {
    const { final } = warmed(api);
    assert.equal(final.reasons.includes('custody-gap'), false);
    assert.equal(final.reasons.includes('custody-warming-up'), false);
    assert.equal(final.state.samples.length, 2);
    assert.equal(final.state.samples[1].at - final.state.samples[0].at, HOUR + 5000);
    assert.equal(final.state.custodyContinuity.lastValidAt, START + HOUR + 10000);
    assert.equal(final.input.ledger.lastAudit.gap, 0);
  });
  check(`${api}: real 16h admission gap survives continuous monetary observations`, () => {
    const { h } = warmed(api), last = HOUR + 10000;
    // These are actual native monetary audit/sample calls without a policy
    // admission. Their existence must not manufacture custody continuity.
    for (let offset = MINUTE; offset < 16 * HOUR; offset += MINUTE) h.tick(last + offset, { admit: false });
    const after = h.tick(last + 16 * HOUR);
    assert.ok(after.reasons.includes('custody-gap'));
    assert.ok(after.reasons.includes('custody-warming-up'));
    assert.equal(after.reasons.includes('observation-gap'), false);
    assert.equal(after.state.samples.length, 1);
    assert.equal(after.result.decision?.canApply ?? after.result.automaticChanges, false);
    assert.equal(after.input.ledger.lastAudit.gap, 0);
  });
  check(`${api}: exact native 60m threshold, no tolerance extension`, () => {
    for (const extra of [0, 1]) {
      const { h } = warmed(api), last = HOUR + 10000;
      for (let offset = MINUTE; offset < HOUR; offset += MINUTE) h.tick(last + offset, { admit: false });
      const after = h.tick(last + HOUR + extra);
      assert.equal(after.reasons.includes('custody-gap'), extra === 1);
    }
  });
  check(`${api}: legacy samples without continuity metadata require new warm-up`, () => {
    const { final } = warmed(api), legacy = copy(final.state); delete legacy.custodyContinuity;
    const after = invoke(api, final.input, legacy);
    assert.ok(after.reasons.includes('custody-continuity-unconfirmed'));
    assert.ok(after.reasons.includes('custody-warming-up'));
    assert.equal(after.state.samples.length, 1);
    assert.equal(after.result.decision?.canApply ?? after.result.automaticChanges, false);
  });
  for (const [label, mutate, reason] of [
    ['incomplete coverage', input => { (input.coverageAssessment || input.coverage).complete = false; }, 'coverage-incomplete'],
    ['custody mismatch', input => { input.custody.byCustody.accountMarks.circulating--; }, 'custody-unconfirmed'],
    ['unconfirmed custody', input => { input.custody.unresolved.push({ reason: 'unconfirmed-owner' }); }, 'custody-unconfirmed'],
    ['monetary discrepancy', input => { input.ledger.lastAudit.gap = 1; input.ledger.lastAudit.reconciled = false; }, 'accounting-unresolved'],
    ['unsampled transfer', input => { input.ledger = money.record(input.ledger, 'actual-transfer', { transferred: 1 }, input.now); }, 'observation-pending'],
    ['coarse observation', input => { input.observation.buckets.at(-1).coarse = true; }, 'observation-gap']
  ]) check(`${api}: ${label} interrupts continuity`, () => {
    const { final } = warmed(api), invalid = invoke(api, final.input, final.state, mutate);
    assert.ok(invalid.reasons.includes(reason));
    assert.deepEqual(invalid.state.samples, []);
    assert.equal(invalid.state.custodyContinuity.lastValidAt, null);
    assert.equal(invalid.result.decision?.canApply ?? invalid.result.automaticChanges, false);
    const recovered = invoke(api, final.input, invalid.state);
    assert.ok(recovered.reasons.includes('custody-warming-up'));
    assert.equal(recovered.state.samples.length, 1);
  });
  check(`${api}: audit freshness equals the existing observation contract`, () => {
    const { final } = warmed(api), limit = config.maxAuditAgeMinutes * MINUTE;
    for (const extra of [0, 1]) {
      const after = invoke(api, final.input, final.state, input => {
        input.now += limit + extra;
        (input.coverageAssessment || input.coverage).through = input.now;
        if (input.viability) input.viability.at = input.now;
        input.observation = observation.sample(input.observation, input.ledger, observation.normalizeConfig(config), input.now);
      });
      assert.equal(after.reasons.includes('audit-stale'), extra === 1);
      assert.equal(after.state.custodyContinuity.lastValidAt === null, extra === 1);
    }
  });
  check(`${api}: invalid calls also enforce monotonic checkedAt`, () => {
    const { h, final } = warmed(api);
    const invalid = h.tick(HOUR + MINUTE, { mutate: input => { (input.coverageAssessment || input.coverage).complete = false; } });
    assert.equal(invalid.state.custodyContinuity.checkedAt, START + HOUR + MINUTE);
    assert.throws(() => invoke(api, final.input, invalid.state), /time moved backwards/);
  });
  check(`${api}: normalize/restart and same-time calls preserve EMA and history`, () => {
    const { final } = warmed(api), wire = JSON.parse(JSON.stringify(final.state)), before = copy(wire);
    const restored = control.normalizeState(wire, final.input.now + 16 * HOUR);
    assert.deepEqual(wire, before); assert.deepEqual(restored, wire);
    const repeat = invoke(api, final.input, restored);
    for (const key of ['factorBps', 'smoothedTargetBps', 'evaluatedAt', 'revision', 'policyRevision', 'samples', 'custodyContinuity'])
      assert.deepEqual(repeat.state[key], restored[key]);
  });
}
check('malformed/versioned/future/inconsistent metadata is rejected', () => {
  const { final } = warmed();
  for (const edit of [meta => { meta.version = 2; }, meta => { meta.checkedAt++; },
    meta => { meta.lastValidAt = START; }, meta => { meta.lastValidAt = null; },
    meta => { meta.extraQueue = []; }, meta => { meta.scopeKey = 'unconfirmed'; }]) {
    const broken = copy(final.state); edit(broken.custodyContinuity);
    assert.throws(() => control.normalizeState(broken, final.input.now));
  }
});
check('evaluate and recommendLive do not share continuity histories', () => {
  for (const [from, to] of [['evaluate', 'recommendLive'], ['recommendLive', 'evaluate']]) {
    const source = warmed(from).final, target = warmed(to).final;
    const after = invoke(to, target.input, source.state);
    assert.ok(after.reasons.includes('custody-continuity-unconfirmed'));
    assert.ok(after.reasons.includes('custody-warming-up'));
    assert.equal(after.state.samples.length, 1);
  }
});
check('new scope/source set/controller mode requires new warm-up', () => {
  for (const mutate of [
    input => { input.coverageAssessment.manifestHash = 'b'.repeat(64); },
    input => { input.ledger = money.syncCumulative(input.ledger, { extra: {} }, input.now);
      input.coverageAssessment.sourceSetHash = control.sourceSetHash(input.ledger); },
    input => { input.config = control.normalizeConfig({ ...input.config, mode: 'active' });
      input.ledger.lastAudit.coverageComplete = true; input.coverageAssessment.scope = 'global'; }
  ]) {
    const { final } = warmed(), after = invoke('recommendLive', final.input, final.state, mutate);
    assert.ok(after.reasons.includes('custody-continuity-unconfirmed'));
    assert.ok(after.reasons.includes('custody-warming-up'));
  }
});

console.log(`Reward budget continuity: PASS (${passed} behavioral scenarios)`);
