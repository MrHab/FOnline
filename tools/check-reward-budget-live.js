#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const control = require('../src/server/reward-budget-control');
const telemetry = require('../src/server/reward-budget-telemetry');
const monetary = require('../src/server/monetary-ledger');
const observation = require('../src/server/economy-observation');
const reward = require('../src/server/reward-market');
const START = Date.UTC(2026, 9, 14), HOUR = 3600000, NOW = START + HOUR;
const copy = value => structuredClone(value), plain = value => JSON.parse(JSON.stringify(value));
const cfg = control.normalizeConfig({ mode: 'active', windowHours: 2,
  maxChangeBpsPerHour: 2000, emaHalfLifeMinutes: 1 });
const tcfg = telemetry.normalizeConfig({ profiles: { combat: { version: '1', resources: ['ammo9'],
  minimumQtyMicros: { ammo9: 1000000 } } }, minCompletions: 2, minObservationMinutes: 30 });
function custody(cash, extras = {}) {
  const byCustody = { accountMarks: { circulating: cash, frozen: 0, total: cash }, ...extras };
  const total = Object.values(byCustody).reduce((n, row) => n + row.total, 0);
  const frozen = Object.values(byCustody).reduce((n, row) => n + row.frozen, 0);
  return { total, circulating: total - frozen, frozen, pending: 0, byCustody, unresolved: [] };
}
const assessment = { registryVersion: 1, coverageComplete: true, blockers: [] };
function liveFixture({ issue = 10000, burned = 0, npcIssue = 0 } = {}) {
  const initial = custody(1000);
  let ledger = monetary.initialize(initial, { 'reward-market': {}, repair: {}, npc: {} }, START);
  ledger = monetary.audit(ledger, initial, START, assessment);
  let observed = observation.sample(null, ledger, observation.normalizeConfig(cfg), START);
  const coverage = now => ({ complete: true, manifestHash: 'a'.repeat(64), sourceSetHash: control.sourceSetHash(ledger),
    from: START, through: now, unresolved: [] });
  const first = control.recommendLive({ ledger, observation: observed, custody: initial, coverageAssessment: coverage(START), config: cfg, now: START });
  ledger = monetary.syncCumulative(ledger, { 'reward-market': { issued: issue }, repair: { burned }, npc: { issued: npcIssue } }, NOW);
  const current = custody(1000 + issue - burned, { npcWallets: { circulating: npcIssue, frozen: 0, total: npcIssue } });
  ledger = monetary.audit(ledger, current, NOW, assessment);
  observed = observation.sample(observed, ledger, observation.normalizeConfig(cfg), NOW);
  return { first, ledger, observation: observed, custody: current, coverageAssessment: coverage(NOW), config: cfg, now: NOW,
    controlState: first.controlState };
}
function warmed({ owners = ['character_one'], resources = 100, profileKey = 'combat', eventId = 'live', at = NOW } = {}) {
  let state;
  for (let n = 0; n <= 4; n++) {
    const time = at - HOUR + n * HOUR / 4;
    for (const ownerKey of owners) state = telemetry.recordUse(state, { ownerKey, at: time,
      acceptedOperationId: `shot_${n}`, items: [{ id: 'ammo9', qty: resources }] }, tcfg);
    const result = telemetry.captureActivity(state, { ownerKeys: owners, eventId: n === 4 ? eventId : `warm_${n}`,
      routeKey: 'T1:peaceful', profileKey, now: time }, tcfg);
    state = result.state;
    if (n === 4) return result;
  }
}
function activityArgs({ participants = [{ id: 'character_one', contribution: 1, marksMultiplier: 1.5 }], resources = 100 } = {}) {
  const fixture = liveFixture(), ready = control.recommendLive(fixture), captured = warmed({ owners: participants.map(p => p.id), resources });
  const config = reward.normalizeConfig({ startingTreasury: 0 });
  const book = reward.normalizeState({}, config, START);
  const event = { eventId: 'live', now: NOW, baseMarks: 100, authoredBudget: 100, baseXp: 37,
    economyContext: { routeKey: 'T1:peaceful', profileKey: 'combat', tier: 1, mode: 'peaceful' }, participants,
    allowGear: false };
  return { config, book, event, fixture, captured, ready, args: { controlState: ready.controlState,
    telemetryState: captured.state, decision: ready.decision, event, config: cfg,
    previewMoney: budget => reward.previewActivityMoney(book, config, event, budget),
    viabilitySnapshot: { proof: captured.proof, profileHash: tcfg.profileHash,
      supplies: [{ id: 'ammo9', ownedQty: resources * participants.length, offerQty: 1000, unitAsk: 1,
        makerUnitCostMicros: 500000, makerNetPriceMicros: 1000000,
        sourceId: 'canonical_market', sourceRevision: 1, quoteAt: NOW, quoteExpiresAt: NOW + 60000 }] } } };
}

// A current registry-backed pressure proof ACTUATES, including when the soft
// growth target cannot fit the hard cost floor. No perpetual dry-run fallback.
{
  const f = activityArgs(), before = plain(f.args), plan = control.planActivity(f.args);
  assert.equal(f.ready.decision.canApply, true); assert.equal(f.ready.decision.factorBps, 8000);
  assert.equal(plan.meta.status, 'active-viability-limited'); assert.ok(plan.moneyBudget < 100);
  assert.ok(plan.moneyBudget > 80); assert.ok(plan.meta.targetShortfall > 0);
  assert.equal(plan.meta.balancedClaimed, false); assert.equal(plan.meta.targetIsSoft, true);
  assert.ok(f.args.previewMoney(plan.moneyBudget).awards[0].marks >= 100);
  assert.deepEqual(plain(f.args), before, 'Pure plan changed inputs');
  reward.attachMoneyBudgetPolicy(f.book, ({ previewMoney }) => control.planActivity({ ...f.args, previewMoney }));
  const original = reward.normalizeState({}, f.config, START);
  const baseline = reward.awardActivity(original, f.config, f.event);
  const accepted = reward.awardActivity(f.book, f.config, f.event);
  assert.equal(accepted.budget, plan.moneyBudget); assert.equal(accepted.awards[0].xp, baseline.awards[0].xp);
  assert.equal(accepted.awards[0].marks, Math.floor(accepted.awards[0].baseMarks * 1.5));
  assert.equal(accepted.funding, Math.floor(accepted.budget * .2));
  assert.equal(f.book.budgetControl.window.reserved, accepted.awards[0].marks + accepted.funding);
  assert.equal(f.book.metrics.procurementIssued, 0, 'Future funding was counted as actual issue');
  const stable = plain(f.book);
  reward.attachMoneyBudgetPolicy(f.book, () => { throw new Error('Replay advanced control or consumed telemetry'); });
  assert.equal(reward.awardActivity(f.book, f.config, f.event).replay, true);
  assert.deepEqual(plain(f.book), stable);
  const restarted = reward.normalizeState(stable, f.config, NOW);
  assert.deepEqual(control.normalizeState(restarted.budgetControl, NOW), plan.controlState);
  telemetry.normalizeState(restarted.budgetTelemetry, tcfg);
  reward.attachMoneyBudgetPolicy(restarted, () => { throw new Error('Restart replay invoked policy'); });
  assert.equal(reward.awardActivity(restarted, f.config, f.event).budget, plan.moneyBudget);
  // An abandoned COW stage carries neither cost-head consumption nor reserve.
  const untouched = reward.normalizeState({}, f.config, START), snapshot = plain(untouched);
  reward.attachMoneyBudgetPolicy(untouched, ({ previewMoney }) => control.planActivity({ ...f.args, previewMoney }));
  const abandoned = reward.stageTransaction(untouched, []);
  reward.awardActivity(abandoned, f.config, f.event);
  assert.deepEqual(plain(untouched), snapshot);
}

// Route failures are local. Quote/cost/premium proofs are exact, current and
// physically available; no seed liquidity or unsold loot is claimed as income.
{
  const f = activityArgs();
  const fallback = mutate => { const a = { ...f.args, event: copy(f.event), viabilitySnapshot: copy(f.args.viabilitySnapshot) };
    mutate(a); const plan = control.planActivity(a); assert.equal(plan.moneyBudget, 100); assert.equal(plan.meta.status, 'authored-fallback'); return plan.meta.reason; };
  assert.equal(fallback(a => { a.viabilitySnapshot.proof.complete = false; a.viabilitySnapshot.proof.reasons = ['profile-unregistered']; }), 'profile-unregistered');
  assert.equal(control.planActivity(f.args).meta.status, 'active-viability-limited');
  assert.equal(fallback(a => { a.viabilitySnapshot.supplies[0].quoteExpiresAt = NOW; }), 'supply-quote-unconfirmed');
  assert.equal(fallback(a => { a.viabilitySnapshot.supplies[0].makerNetPriceMicros = 0; }), 'supply-maker-unprofitable');
  assert.equal(fallback(a => { a.viabilitySnapshot.supplies[0].offerQty = 0; a.viabilitySnapshot.supplies[0].ownedQty = 0; }), 'supply-unavailable');
  assert.equal(fallback(a => { a.viabilitySnapshot.proof.current[0].cashServiceCost = 500; }), 'author-budget-below-confirmed-cost');
  assert.equal(fallback(a => { a.event.participants.push(copy(a.event.participants[0])); }), 'participants-unconfirmed');
  assert.equal(fallback(a => { a.viabilitySnapshot.profileHash = 'other'; }), 'profile-version-mismatch');
  assert.equal(fallback(a => { a.event.now = NOW + 120000; }), 'policy-stale');
  const mixed = activityArgs({ participants: [{ id: 'character_one', contribution: 1 },
    { id: 'character_two', contribution: 2, marksMultiplier: 1.5 }], resources: 10 });
  const plan = control.planActivity(mixed.args), preview = mixed.args.previewMoney(plan.moneyBudget);
  assert.ok(plan.moneyBudget < 100); assert.ok(preview.awards.every(a => a.marks >= 10));
  const credited = { ...f.args, viabilitySnapshot: copy(f.args.viabilitySnapshot) };
  credited.viabilitySnapshot.proof.current[0].confirmedNetIncomeConsumed = 100;
  assert.equal(control.planActivity(credited).moneyBudget, control.planActivity(f.args).moneyBudget,
    'Money-ledger coverage silently certified all income attribution adapters');
  credited.viabilitySnapshot.incomeAttributionComplete = true;
  assert.equal(control.planActivity(credited).moneyBudget, control.planActivity(f.args).moneyBudget,
    'An unverified global completeness flag granted owner income credit');
}

// Weak global accounting freezes auto, but NPC/frozen-only growth cannot cut a
// player's reward. These fixtures explicitly assert the accepted registry.
{
  const f = liveFixture();
  const weak = mutate => { const x = copy(f); mutate(x); const d = control.recommendLive(x).decision;
    assert.equal(d.canApply, false); return d.reasons; };
  assert.ok(weak(x => { x.coverageAssessment.complete = false; }).includes('coverage-incomplete'));
  assert.ok(weak(x => { x.ledger.lastAudit.coverageComplete = false; }).includes('coverage-incomplete'));
  assert.ok(weak(x => { x.coverageAssessment.from = '0'; }).includes('coverage-incomplete'));
  assert.ok(weak(x => { x.ledger.lastAudit.gap = 1; }).includes('accounting-unresolved'));
  assert.ok(weak(x => { x.now += 180000; x.coverageAssessment.through = x.now; }).includes('audit-stale'));
  assert.equal(f.first.decision.canApply, false);
  const npc = control.recommendLive(liveFixture({ issue: 0, burned: 0, npcIssue: 1000000 }));
  assert.equal(npc.decision.factorBps, 10000); assert.equal(npc.decision.money.excess, 0);
  const dry = control.recommendLive({ ...f, config: control.normalizeConfig({ mode: 'dry-run', windowHours: 2 }) });
  assert.equal(dry.decision.canApply, false);
  const repeat = control.recommendLive({ ...f, controlState: control.recommendLive(f).controlState });
  assert.equal(repeat.decision.factorBps, 8000, 'Repeated refresh advanced slew');
}

// Inventory origins and paid cash are evidence, not a second wallet. Unknown,
// purchased or recovered quantities cannot become new earned PvE quantities.
{
  let state;
  const op = (fn, input) => { const old = state && plain(state);
    const next = telemetry[fn](state, { ownerKey: 'character_one', cashOwnerKey: 'account_one', at: START, ...input }, tcfg);
    if (state) assert.deepEqual(plain(state), old); state = next; };
  op('recordGoods', { id: 'trophy', beforeQty: 0, afterQty: 11, pveGrantedQty: 1 });
  op('recordSale', { operationId: 'sell_seed', rows: [{ id: 'trophy', beforeQty: 11, qty: 10, paid: 100, issued: 50, transferred: 50 }] });
  op('recordSale', { operationId: 'sell_reward', rows: [{ id: 'trophy', beforeQty: 1, qty: 1, paid: 100, issued: 100, transferred: 0 }] });
  // Another character spending this shared account consumes that cash once.
  op('recordCashSpend', { ownerKey: 'character_two', operationId: 'alt_spend', amount: 20, purpose: 'other' });
  op('recordGoods', { id: 'ammo9', beforeQty: 0, afterQty: 5 });
  op('recordCashSpend', { operationId: 'buy', amount: 30, purpose: 'supplyPurchase',
    resourceRows: [{ id: 'ammo9', qty: 3, totalCost: 30, beforeQty: 5 }] });
  op('recordGoods', { id: 'ammo9', beforeQty: 5, afterQty: 8 });
  op('moveFunding', { operationId: 'reload_seed', id: 'ammo9', qty: 5, fromSlot: 'bag', toSlot: 'mag:gun', fromQty: 8, toQty: 2 });
  op('recordGoods', { id: 'ammo9', beforeQty: 8, afterQty: 3, fundingMoved: true });
  op('recordUse', { acceptedOperationId: 'old_shots', items: [{ id: 'ammo9', qty: 7, slot: 'mag:gun' }] });
  let captured = telemetry.captureActivity(state, { ownerKeys: ['character_one'], eventId: 'old', routeKey: 'T1:peaceful', profileKey: 'combat', now: START }, tcfg);
  assert.equal(captured.proof.current[0].confirmedNetIncomeConsumed, 0, 'Opening/zero-income units lost their FIFO barrier'); state = captured.state;
  op('moveFunding', { operationId: 'reload_reward', id: 'ammo9', qty: 3, fromSlot: 'bag', toSlot: 'mag:gun', fromQty: 3, toQty: 0 });
  op('recordGoods', { id: 'ammo9', beforeQty: 3, afterQty: 0, fundingMoved: true });
  op('recordUse', { acceptedOperationId: 'new_shots', items: [{ id: 'ammo9', qty: 2, slot: 'mag:gun' }] });
  op('recordUse', { acceptedOperationId: 'new_shots', items: [{ id: 'ammo9', qty: 2, slot: 'mag:gun' }] });
  captured = telemetry.captureActivity(state, { ownerKeys: ['character_one'], eventId: 'new', routeKey: 'T1:peaceful', profileKey: 'combat', now: START }, tcfg);
  assert.equal(captured.proof.current[0].confirmedNetIncomeConsumed, 20); assert.equal(captured.proof.current[0].resources.ammo9, 2); state = captured.state;
  op('recordUse', { acceptedOperationId: 'last_shot', items: [{ id: 'ammo9', qty: 1, slot: 'mag:gun' }] });
  op('recordCashSpend', { operationId: 'service', amount: 10, purpose: 'service' });
  captured = telemetry.captureActivity(state, { ownerKeys: ['character_one'], eventId: 'last', routeKey: 'T1:peaceful', profileKey: 'combat', now: START }, tcfg);
  assert.equal(captured.proof.current[0].confirmedNetIncomeConsumed, 20);
  assert.equal(captured.proof.current[0].cashServiceCost, 10);
  assert.deepEqual(telemetry.normalizeState(plain(captured.state), tcfg), captured.state);
  assert.throws(() => telemetry.recordSale(state, { ownerKey: 'character_one', cashOwnerKey: 'account_one', at: START,
    rows: [{ id: 'trophy', beforeQty: 1, qty: 1, paid: 2, issued: 1, transferred: 0 }] }, tcfg), /actual owned/);
}

// Bounded state fails attribution conservatively. Stale credits, ordinary
// recovery and snapshot disagreement never fabricate cheap viability income.
{
  let state = telemetry.recordGoods(null, { ownerKey: 'c', at: START, id: 'trophy', beforeQty: 0, afterQty: 1, pveGrantedQty: 1 }, tcfg);
  state = telemetry.recordGoods(state, { ownerKey: 'c', at: START, id: 'trophy', beforeQty: 1, afterQty: 0 }, tcfg);
  state = telemetry.recordGoods(state, { ownerKey: 'c', at: START, id: 'trophy', beforeQty: 0, afterQty: 1 }, tcfg);
  state = telemetry.recordSale(state, { ownerKey: 'c', cashOwnerKey: 'a', at: START, operationId: 'recovered_sale',
    rows: [{ id: 'trophy', beforeQty: 1, qty: 1, paid: 100, issued: 100, transferred: 0 }] }, tcfg);
  state = telemetry.recordCashSpend(state, { ownerKey: 'c', cashOwnerKey: 'a', at: START, amount: 100, purpose: 'service' }, tcfg);
  let result = telemetry.captureActivity(state, { ownerKeys: ['c'], eventId: 'no_credit', routeKey: 'other', profileKey: 'combat', now: START }, tcfg);
  assert.equal(result.proof.current[0].confirmedNetIncomeConsumed, 0);
  const bad = plain(result.state); Object.values(Object.values(bad.ownerShards)[0])[0].pending.resources = Object.fromEntries(Array.from({ length: 65 }, (_, i) => [`r${i}`, 1]));
  assert.throws(() => telemetry.normalizeState(bad, tcfg), /bounds/);
  assert.throws(() => telemetry.normalizeConfig({ profiles: { wrong: { resources: [], minimumQtyMicros: { missing: 1 } } } }), /registered/);
  const unresolved = telemetry.recordUse(result.state, { ownerKey: 'c', at: START,
    acceptedOperationId: 'missing_wear_quote', items: [{ id: 'ammo9', qty: 1 }], unresolved: ['wear-quote-unconfirmed'] }, tcfg);
  result = telemetry.captureActivity(unresolved, { ownerKeys: ['c'], eventId: 'unconfirmed_wear', routeKey: 'other', profileKey: 'combat', now: START }, tcfg);
  assert.ok(result.proof.reasons.includes('wear-quote-unconfirmed')); assert.equal(result.proof.complete, false);
}
// A paid repair or a real consumed repair kit retires only the matched known
// same-episode wear. It cannot erase another weapon's liability or count the
// same obligation both as unpaid wear and an already-paid service.
{
  const use = (state, input) => telemetry.recordUse(state, { ownerKey: 'wear_owner', at: START,
    acceptedOperationId: input.id, ...input }, tcfg);
  let state = use(null, { id: 'wear_a', wearKey: 'gun_a', wearLiabilityMicros: 5000000 });
  state = use(state, { id: 'wear_b', wearKey: 'gun_b', wearLiabilityMicros: 3000000 });
  state = telemetry.recordCashSpend(state, { ownerKey: 'wear_owner', cashOwnerKey: 'wear_account', at: START,
    operationId: 'repair_paid', amount: 5, purpose: 'service', wearKey: 'gun_a', wearSettledMicros: 7000000 }, tcfg);
  let result = telemetry.captureActivity(state, { ownerKeys: ['wear_owner'], eventId: 'paid_wear',
    routeKey: 'wear', profileKey: 'combat', now: START }, tcfg);
  assert.equal(result.proof.current[0].cashServiceCost, 5);
  assert.equal(result.proof.current[0].wearLiabilityMicros, 3000000);
  state = use(result.state, { id: 'new_wear', wearKey: 'gun_a', wearLiabilityMicros: 2000000 });
  state = use(state, { id: 'kit_repair', wearKey: 'gun_a', wearSettledMicros: 2000000,
    items: [{ id: 'repairKit', qty: 1 }] });
  result = telemetry.captureActivity(state, { ownerKeys: ['wear_owner'], eventId: 'kit_wear',
    routeKey: 'wear', profileKey: 'combat', now: START }, tcfg);
  assert.equal(result.proof.current[0].wearLiabilityMicros, 0);
  assert.equal(result.proof.current[0].resources.repairKit, 1);
  telemetry.normalizeState(result.state, tcfg);
}
console.log('Live reward budget OK: registry-backed bounded actuation, soft growth target with confirmed hard viability, exact production premium/funding, per-route fallbacks, replay/COW/restart, account-shared single-use income, zero-income FIFO and accepted-use provenance; no wallet mutation.');
