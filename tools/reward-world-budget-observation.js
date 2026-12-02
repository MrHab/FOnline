'use strict';

// Pure, opt-in observation of completed hunt admissions. This is not a policy,
// wallet, cost-basis authority, full-server coverage or monetary audit.
const VERSION = 1;
const ACTIVE = new Set(['active', 'active-viability-limited']);
const BASIS_FIELDS = ['usedQty', 'knownQty', 'unknownQty', 'cashBasisMicros',
  'statisticalUnknownQtyMicros', 'externalQuoteQty', 'acceptedEpisodes', 'rejectedEpisodes'];
const copy = value => structuredClone(value);
const valid = value => Number.isSafeInteger(value) && value >= 0;
function integer(value, label) {
  if (!valid(value)) throw new TypeError(`Invalid budget observation ${label}`);
  return value;
}
function add(a, b) { return integer(a + b, 'sum'); }
function mode(world) {
  const value = world.options?.budgetMode ?? 'authored';
  if (!['authored', 'native'].includes(value)) throw new Error('Unsupported budget observation mode');
  return value;
}
function heads(world) {
  if (!(world.agents instanceof Map)) throw new TypeError('Budget observation needs canonical individual agents');
  return Object.fromEntries([...world.agents].map(([id, actor]) => {
    if (typeof id !== 'string' || !id || actor.id !== id) throw new Error('Budget observation owner identity differs');
    return [id, integer(actor.huntHead, 'hunt head')];
  }));
}
function empty() {
  return { events: 0, nativePolicyEvents: 0, controlledEvents: 0, fallbackEvents: 0, noPolicyEvents: 0,
    reducedEvents: 0, authoredBudget: 0, appliedBudget: 0, budgetCuts: 0, personalMarks: 0,
    byStatus: {}, byReason: {}, cashCostBasis: { withEvidence: 0, withoutEvidence: 0, notApplicable: 0,
      ...Object.fromEntries(BASIS_FIELDS.map(key => [key, 0])) } };
}
function increment(dict, key, n = 1) {
  Object.defineProperty(dict, key, { value: add(Object.hasOwn(dict, key) ? dict[key] : 0, n),
    writable: true, configurable: true, enumerable: true });
}
function merge(left, right) {
  const next = copy(left);
  for (const [key, value] of Object.entries(right)) {
    if (key === 'byStatus' || key === 'byReason') {
      for (const [name, count] of Object.entries(value)) increment(next[key], name, count);
    } else if (key === 'cashCostBasis') {
      for (const [field, count] of Object.entries(value)) next[key][field] = add(next[key][field], count);
    } else next[key] = add(next[key], value);
  }
  return next;
}
function basisEvidence(value) {
  if (!value || value.version !== 1 || value.scope !== 'completed-activity-cash-cost' || value.futureSupplyProven !== false
    || BASIS_FIELDS.some(key => !valid(value[key])) || value.usedQty !== value.knownQty + value.unknownQty
    || !value.knownQty && value.cashBasisMicros) return null;
  return Object.fromEntries(BASIS_FIELDS.map(key => [key, value[key]]));
}
function eventPolicy(event, policyMode) {
  if (![event.budget, event.authoredBudget, event.marks].every(valid) || event.budget > event.authoredBudget)
    return { reason: 'invalid-hunt-budget-values' };
  const policy = event.budgetPolicy;
  if (policyMode === 'authored') {
    if (policy != null || event.budget !== event.authoredBudget) return { reason: 'unexpected-policy-in-authored-mode' };
    return { status: 'none', evidence: null };
  }
  if (!policy || policy.version !== 1 || ![...ACTIVE, 'authored-fallback'].includes(policy.status))
    return { reason: 'native-policy-missing-or-invalid' };
  if (policy.authoredBudget !== event.authoredBudget || policy.moneyBudget !== event.budget || policy.actualPersonal !== event.marks)
    return { reason: 'policy-result-values-differ' };
  if (policy.status === 'authored-fallback' && (typeof policy.reason !== 'string' || !policy.reason || policy.reason.length > 160
    || event.budget !== event.authoredBudget)) return { reason: 'invalid-authored-fallback' };
  const evidence = policy.cashCostBasis === undefined ? null : basisEvidence(policy.cashCostBasis);
  if (policy.cashCostBasis !== undefined && !evidence || ACTIVE.has(policy.status) && !evidence)
    return { reason: 'cash-cost-evidence-invalid' };
  return { status: policy.status, reasonCode: policy.reason || null, evidence };
}
function accumulate(total, event, classified) {
  total.events++;
  for (const [field, value] of Object.entries({ authoredBudget: event.authoredBudget, appliedBudget: event.budget,
    budgetCuts: event.authoredBudget - event.budget, personalMarks: event.marks })) total[field] = add(total[field], value);
  increment(total.byStatus, classified.status);
  if (classified.reasonCode) increment(total.byReason, classified.reasonCode);
  if (classified.status === 'none') { total.noPolicyEvents++; total.cashCostBasis.notApplicable++; }
  else {
    total.nativePolicyEvents++;
    if (ACTIVE.has(classified.status)) total.controlledEvents++; else total.fallbackEvents++;
    if (classified.evidence) {
      total.cashCostBasis.withEvidence++;
      for (const field of BASIS_FIELDS) total.cashCostBasis[field] = add(total.cashCostBasis[field], classified.evidence[field]);
    } else total.cashCostBasis.withoutEvidence++;
  }
  if (event.budget < event.authoredBudget) total.reducedEvents++;
}
function begin(world) {
  if (world.phaseState) throw new Error('Budget observation must begin at a completed-hour boundary');
  return { version: VERSION, mode: mode(world), fromHour: integer(world.hour, 'hour'), atHour: world.hour,
    fromAt: integer(world.now, 'timestamp'), at: world.now, previousHeads: heads(world), hours: 0,
    completedHunts: 0, observedHuntEvents: 0, classifiedHunts: 0, eventsComplete: true,
    incompleteHours: 0, droppedEvents: 0, diagnostics: {}, observed: empty(), lastHour: null };
}
function observe(world, state) {
  if (state?.version !== VERSION) throw new Error('Unsupported budget observation state');
  if (world.phaseState || world.hour !== state.atHour + 1 || world.lastPhase?.hour !== state.atHour)
    throw new Error('Budget observation requires each completed hour once');
  integer(world.now, 'timestamp');
  if (world.now < state.at) throw new Error('Budget observation clock regressed');
  const current = heads(world), expected = Object.create(null), reasons = new Set();
  if (mode(world) !== state.mode) reasons.add('budget-mode-changed');
  if (Object.keys(current).length !== Object.keys(state.previousHeads).length
    || Object.keys(current).some(id => !Object.hasOwn(state.previousHeads, id))) throw new Error('Budget observation owner set changed');
  let completed = 0;
  for (const [id, head] of Object.entries(current)) {
    const delta = head - state.previousHeads[id];
    if (delta < 0) throw new Error('Budget observation hunt head regressed');
    expected[id] = delta; completed = add(completed, delta);
  }
  const dropped = Math.max(integer(world.eventsDropped ?? 0, 'dropped events'),
    integer(world.lastPhase.eventsDropped ?? 0, 'phase dropped events'));
  if (dropped) reasons.add('events-dropped');
  if (!Array.isArray(world.events)) throw new TypeError('Budget observation needs native event rows');
  const countByOwner = {}, seen = new Set(), observed = empty();
  let observedHunts = 0;
  for (const event of world.events) {
    if (event.kind !== 'hunt') continue;
    if (event.ok === false || event.replay === true || event.completed === false) { reasons.add('hunt-event-not-completed'); continue; }
    if (event.hour !== state.atHour) { reasons.add('hunt-event-hour-differs'); continue; }
    const owner = event.agentId;
    if (!Object.hasOwn(current, owner)) { reasons.add('hunt-event-owner-unconfirmed'); continue; }
    const prefix = `world_${owner}_hunt_`, eventId = event.eventId;
    const suffix = typeof eventId === 'string' && eventId.startsWith(prefix) ? eventId.slice(prefix.length) : '';
    const head = /^\d+$/.test(suffix) ? Number(suffix) : NaN;
    if (!Number.isSafeInteger(head) || String(head) !== suffix || head <= state.previousHeads[owner] || head > current[owner]) {
      reasons.add('hunt-event-head-unconfirmed'); continue;
    }
    if (seen.has(eventId)) { reasons.add('duplicate-hunt-event'); continue; }
    seen.add(eventId); observedHunts++; increment(countByOwner, owner);
    const classified = eventPolicy(event, state.mode);
    if (classified.reason) reasons.add(classified.reason); else accumulate(observed, event, classified);
  }
  if (Object.entries(expected).some(([id, n]) => n !== (countByOwner[id] || 0))) reasons.add('completed-hunt-event-count-differs');
  const complete = reasons.size === 0;
  const next = { ...state, atHour: world.hour, at: world.now, previousHeads: current, hours: state.hours + 1,
    completedHunts: add(state.completedHunts, completed), observedHuntEvents: add(state.observedHuntEvents, observedHunts),
    classifiedHunts: add(state.classifiedHunts, observed.events), eventsComplete: state.eventsComplete && complete,
    incompleteHours: state.incompleteHours + (complete ? 0 : 1), droppedEvents: add(state.droppedEvents, dropped),
    diagnostics: copy(state.diagnostics), observed: merge(state.observed, observed),
    lastHour: { hour: world.hour, completedHunts: completed, observedHuntEvents: observedHunts,
      classifiedHunts: observed.events, eventsComplete: complete, reasons: [...reasons].sort() } };
  for (const reason of reasons) increment(next.diagnostics, reason);
  Object.assign(state, next); return state;
}
function totals(raw) {
  const result = copy(raw), basis = result.cashCostBasis;
  result.budgetCutShare = result.authoredBudget ? result.budgetCuts / result.authoredBudget : null;
  basis.knownQuantityShare = basis.usedQty ? basis.knownQty / basis.usedQty : null;
  basis.evidenceEventShare = basis.withEvidence + basis.withoutEvidence ? basis.withEvidence / (basis.withEvidence + basis.withoutEvidence) : null;
  basis.futureSupplyProven = false; basis.scope = 'completed-activity-cash-cost';
  return result;
}
function scopeAudit(world, policyMode) {
  if (policyMode === 'authored') return null;
  const raw = world.budget?.ledger?.lastAudit;
  if (!raw) return { available: false, scope: 'exercised-cohorts', fullServerCoverage: false };
  const gap = Number.isSafeInteger(raw.gap) ? raw.gap : null, at = valid(raw.at) ? raw.at : null;
  const available = gap !== null && at !== null && at <= world.now;
  return { available, at, gap, reconciled: available && gap === 0 && raw.reconciled === true,
    ageMs: at !== null && world.now >= at ? world.now - at : null, atCurrentBoundary: at === world.now,
    scope: world.budget.scope || 'unconfirmed', fullServerCoverage: false,
    unresolved: Array.isArray(raw.unresolved) ? raw.unresolved.length : null,
    meaning: 'Last explicit modeled custody audit; not a certificate of full game coverage' };
}
function summarize(world, state) {
  if (state?.version !== VERSION || state.atHour !== world.hour || state.at !== world.now || world.phaseState)
    throw new Error('Budget observation summary requires the observed completed-hour boundary');
  return { version: VERSION, mode: state.mode, policyMeaning: state.mode === 'authored' ? 'none' : 'native controller with authored fallbacks',
    fromHour: state.fromHour, throughHour: state.atHour, observedHours: state.hours,
    completedHunts: state.completedHunts, observedHuntEvents: state.observedHuntEvents, classifiedHunts: state.classifiedHunts,
    eventsComplete: state.eventsComplete, incompleteHours: state.incompleteHours, droppedEvents: state.droppedEvents,
    diagnostics: copy(state.diagnostics), lastHour: copy(state.lastHour),
    totals: state.eventsComplete ? totals(state.observed) : null,
    observedPartial: state.eventsComplete ? null : totals(state.observed),
    lastScopeAudit: scopeAudit(world, state.mode), fullServerCoverage: false,
    semantics: ['Only completed hunt counters and matching owner/event heads are observed; attempts, replay and scheduled work are excluded.',
      'Budget cuts are admitted activity budget differences, not a cash burn or a measured counterfactual of whole-world issuance.',
      'Missing cost evidence remains missing. Known consumed-lot quantity does not prove future supply, profit or full coverage.',
      'Any dropped, missing, duplicate or malformed event invalidates complete policy aggregates for the observed interval.'] };
}
module.exports = { VERSION, begin, observe, summarize };
