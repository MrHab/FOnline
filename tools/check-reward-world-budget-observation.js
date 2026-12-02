'use strict';

const assert = require('node:assert/strict');
const observer = require('./reward-world-budget-observation');
const core = require('./reward-world-model');
const HOUR = 3600000;
const copy = value => structuredClone(value);
const basis = () => ({ version: 1, scope: 'completed-activity-cash-cost', futureSupplyProven: false,
  usedQty: 2, knownQty: 1, unknownQty: 1, cashBasisMicros: 3000000,
  statisticalUnknownQtyMicros: 0, externalQuoteQty: 1, acceptedEpisodes: 1, rejectedEpisodes: 0 });
function fixture(mode = 'native') {
  return { hour: 0, now: core.START, options: { budgetMode: mode }, events: [], eventsDropped: 0,
    agents: new Map(['owner_1', 'owner_2'].map(id => [id, { id, huntHead: 0 }])),
    ...(mode === 'native' ? { budget: { scope: 'exercised-cohorts', ledger: { lastAudit: {
      at: core.START, gap: 0, reconciled: true, coverageComplete: true, unresolved: [] } } } } : {}) };
}
// These policy packets are observer protocol fixtures, not forged admission
// authority. The controller's own focused check proves its native decisions.
function packet(status = 'active', budget = 50, authoredBudget = 100) {
  const marks = Math.floor(budget * .8);
  return { budget, authoredBudget, marks, budgetPolicy: { version: 1, status, authoredBudget,
    moneyBudget: budget, actualPersonal: marks,
    ...(status === 'authored-fallback' ? { reason: 'accepted-use-missing' } : { cashCostBasis: basis() }) } };
}
function finish(world, packets = []) {
  world.events = packets.map((input, index) => {
    const agentId = input.agentId || 'owner_1', actor = world.agents.get(agentId);
    actor.huntHead++;
    return { kind: 'hunt', agentId, eventId: `world_${agentId}_hunt_${actor.huntHead}`,
      hour: world.hour, txnId: `test_${world.hour}_${index}`, ...input };
  });
  world.lastPhase = { hour: world.hour, eventsDropped: 0 };
  world.hour++; world.now += HOUR;
}

// Actual core hunt + native award receipt. The fixture adds precisely the new
// event metadata contract; it does not change any production/model source.
{
  const world = core.createWorld({ sourceMode: 'legacy-v3', seedProfile: 'none', killsPerHour: 30,
    agents: [{ id: 'actual-owner', tier: 1, role: 'hunter', wallet: 100, inventory: [
      { id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 30 }, { id: 'medkit', qty: 2 }, { id: 'repairKit', qty: 2 }] }] });
  const state = observer.begin(world), actor = world.agents.get('actual-owner');
  actor.timeRemainingMs = HOUR;
  const result = core.hunt(world, actor); assert(result.ok);
  const receipt = world.book.receipts[result.eventId], event = world.events.find(row => row.kind === 'hunt');
  Object.assign(event, { eventId: result.eventId, budget: receipt.budget, authoredBudget: receipt.authoredBudget ?? receipt.budget,
    budgetPolicy: receipt.budgetPolicy ?? null, marks: result.marks });
  world.lastPhase = { hour: world.hour, eventsDropped: 0 }; world.hour++; world.now += HOUR;
  observer.observe(world, state); const summary = observer.summarize(world, state);
  assert.equal(summary.eventsComplete, true); assert.equal(summary.completedHunts, 1);
  assert.equal(summary.policyMeaning, 'none'); assert.equal(summary.totals.noPolicyEvents, 1);
  assert.deepEqual(summary.totals.byStatus, { none: 1 }); assert.deepEqual(summary.totals.byReason, {});
  assert.equal(summary.totals.authoredBudget, receipt.budget); assert.equal(summary.totals.appliedBudget, receipt.budget);
  assert.equal(summary.totals.budgetCuts, 0); assert.equal(summary.totals.personalMarks, result.marks);
  assert.equal(summary.lastScopeAudit, null); assert.equal(summary.fullServerCoverage, false);
  core.conservation(world);
}

{
  const world = fixture(), state = observer.begin(world);
  finish(world, [packet(), { ...packet('active-viability-limited', 80), agentId: 'owner_2' }, packet('authored-fallback', 100)]);
  observer.observe(world, state);
  const summary = observer.summarize(world, state), total = summary.totals;
  assert.equal(summary.eventsComplete, true); assert.equal(summary.completedHunts, 3);
  assert.deepEqual(total.byStatus, { active: 1, 'active-viability-limited': 1, 'authored-fallback': 1 });
  assert.deepEqual(total.byReason, { 'accepted-use-missing': 1 });
  assert.equal(total.authoredBudget, 300); assert.equal(total.appliedBudget, 230); assert.equal(total.budgetCuts, 70);
  assert.equal(total.personalMarks, 184); assert.equal(total.controlledEvents, 2); assert.equal(total.fallbackEvents, 1);
  assert.equal(total.cashCostBasis.withEvidence, 2); assert.equal(total.cashCostBasis.withoutEvidence, 1);
  assert.equal(total.cashCostBasis.evidenceEventShare, 2 / 3);
  assert.equal(total.cashCostBasis.usedQty, 4); assert.equal(total.cashCostBasis.knownQty, 2);
  assert.equal(total.cashCostBasis.unknownQty, 2); assert.equal(total.cashCostBasis.knownQuantityShare, .5);
  assert.equal(total.cashCostBasis.cashBasisMicros, 6000000); assert.equal(total.cashCostBasis.futureSupplyProven, false);
  assert.equal(summary.lastScopeAudit.ageMs, HOUR); assert.equal(summary.lastScopeAudit.atCurrentBoundary, false);
  assert.equal(summary.lastScopeAudit.fullServerCoverage, false, 'Forwarded native flag asserted full coverage');
  const before = copy(world), again = observer.summarize(world, state); assert.deepEqual(world, before);
  assert.deepEqual(again, summary);
  const saved = JSON.parse(JSON.stringify(state)); finish(world); observer.observe(world, state); observer.observe(world, saved);
  assert.deepEqual(saved, state); assert.deepEqual(observer.summarize(world, state).totals, total, 'Empty next hour repeated cumulative policy');
  const after = copy(state); assert.throws(() => observer.observe(world, state), /each completed hour once/); assert.deepEqual(state, after);
  world.budget.ledger.lastAudit = { at: world.now, gap: -7, reconciled: false, unresolved: [{}] };
  const audit = observer.summarize(world, state).lastScopeAudit;
  assert.equal(audit.gap, -7); assert.equal(audit.reconciled, false); assert.equal(audit.unresolved, 1);
}

for (const [reason, corrupt] of [
  ['events-dropped', w => { w.eventsDropped = 2; w.lastPhase.eventsDropped = 1; }],
  ['hunt-event-not-completed', w => { w.events[0].replay = true; }],
  ['completed-hunt-event-count-differs', w => { w.events = []; }],
  ['duplicate-hunt-event', w => { w.events.push(copy(w.events[0])); }],
  ['hunt-event-head-unconfirmed', w => { w.events[0].eventId = 'world_owner_1_hunt_99'; }],
  ['hunt-event-owner-unconfirmed', w => { w.events[0].agentId = 'foreign-owner'; }],
  ['hunt-event-hour-differs', w => { w.events[0].hour = 99; }],
  ['invalid-hunt-budget-values', w => { w.events[0].budget = 101; }],
  ['native-policy-missing-or-invalid', w => { w.events[0].budgetPolicy = null; }],
  ['policy-result-values-differ', w => { w.events[0].budgetPolicy.actualPersonal++; }],
  ['cash-cost-evidence-invalid', w => { w.events[0].budgetPolicy.cashCostBasis.knownQty++; }],
  ['budget-mode-changed', w => { w.options.budgetMode = 'authored'; }]
]) {
  const world = fixture(), state = observer.begin(world); finish(world, [packet()]); corrupt(world);
  observer.observe(world, state); const result = observer.summarize(world, state);
  assert.equal(result.eventsComplete, false, reason); assert.equal(result.totals, null, reason);
  assert.equal(result.incompleteHours, 1); assert(result.diagnostics[reason], reason);
  assert.equal(result.completedHunts, 1); assert(result.observedPartial); assert.equal(result.fullServerCoverage, false);
  finish(world); observer.observe(world, state); assert.equal(observer.summarize(world, state).totals, null, 'A later empty hour erased the evidence gap');
}

{
  const world = fixture('authored'), state = observer.begin(world); finish(world, [packet()]);
  observer.observe(world, state); assert(observer.summarize(world, state).diagnostics['unexpected-policy-in-authored-mode']);
}
{
  const world = fixture(); world.agents.get('owner_1').huntHead = 10;
  const state = observer.begin(world); finish(world, [packet()]); observer.observe(world, state);
  assert.equal(observer.summarize(world, state).completedHunts, 1, 'Opening hunt history counted again');
  const previousId = world.events[0].eventId; finish(world, [packet()]); world.events[0].eventId = previousId;
  observer.observe(world, state); assert(observer.summarize(world, state).diagnostics['hunt-event-head-unconfirmed']);
}
{
  const world = fixture(), state = observer.begin(world), before = copy(state);
  world.phaseState = {}; assert.throws(() => observer.begin(world), /completed-hour/);
  assert.throws(() => observer.observe(world, state), /each completed hour once/); assert.deepEqual(state, before);
  delete world.phaseState; finish(world); world.agents.get('owner_1').huntHead = -1;
  assert.throws(() => observer.observe(world, state), /hunt head/); assert.deepEqual(state, before);
}
{
  const world = fixture(); world.agents = new Map([['__proto__', { id: '__proto__', huntHead: 0 }]]);
  const state = observer.begin(world); finish(world, [{ ...packet(), agentId: '__proto__' }]); world.events = [];
  observer.observe(world, state);
  assert(observer.summarize(world, state).diagnostics['completed-hunt-event-count-differs'], 'Dictionary-like owner name bypassed missing-event detection');
}
console.log('Budget observation OK: actual native authored hunt, per-owner completed heads/IDs, native vs fallback vs none, exact cuts/cost coverage, signed/stale scoped audit, JSON restart, no duplicate accumulation, dropped/missing/malformed events fail closed.');
