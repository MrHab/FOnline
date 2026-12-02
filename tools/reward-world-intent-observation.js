'use strict';

// Read-only goal observation. Intent costs/proceeds mirror already accepted
// operations; this module never emits, burns, reserves or values money/items.
const intents = require('./reward-world-intents');
const VERSION = 2, HOUR = 3600000;
const DELIVERY_SOURCES = ['procurement', 'auction-buy'];
const METRICS = ['started', 'completed', 'cancelled', 'deliveredQty', 'spent', 'proceeds'];
const SCALARS = ['openingActive', 'started', 'completed', 'cancelled', 'targetUnitsStarted',
  'deliveryUnits', 'grossSpent', 'actualProceeds', 'overdeliveryUnits'];
const LIMITS_MS = [60000, 300000, 900000, HOUR, 4 * HOUR, 12 * HOUR, 24 * HOUR, 48 * HOUR];
const ROLES = new Set(['hunter', 'producer', 'hybrid']);
const copy = value => structuredClone(value);
const valid = value => Number.isSafeInteger(value) && value >= 0;
function whole(value, label) { if (!valid(value)) throw new TypeError(`Invalid intent observation ${label}`); return value; }
function add(a, b) { return whole(a + b, 'sum'); }
function own(object, key) { return Object.prototype.hasOwnProperty.call(object || {}, key); }
function put(object, key, value) { Object.defineProperty(object, key, { value, writable: true, configurable: true, enumerable: true }); }
function increment(object, key, n = 1) { put(object, key, add(own(object, key) ? object[key] : 0, n)); }
function mode(world) {
  const value = world.options?.intentMode ?? 'legacy';
  if (!['legacy', 'persistent'].includes(value)) throw new Error('Unknown production intent observation mode');
  return value;
}
function identifier(value) { return typeof value === 'string' && value.length > 0 && value.length <= 180 && !/[\x00-\x1f]/.test(value); }
function groupOf(actor) {
  if (!ROLES.has(actor.role) || !Number.isSafeInteger(actor.tier) || actor.tier < 1 || actor.tier > 5
    || typeof actor.premium !== 'boolean') throw new Error('Invalid intent owner profile');
  return `${actor.role}:T${actor.tier}:${actor.premium ? 'premium' : 'ordinary'}`;
}
function timing() { return { count: 0, sumMs: 0, minMs: null, maxMs: null, histogram: Array(LIMITS_MS.length + 1).fill(0) }; }
function duration(target, milliseconds) {
  whole(milliseconds, 'goal duration'); target.count = add(target.count, 1); target.sumMs = add(target.sumMs, milliseconds);
  target.minMs = target.minMs === null ? milliseconds : Math.min(target.minMs, milliseconds);
  target.maxMs = target.maxMs === null ? milliseconds : Math.max(target.maxMs, milliseconds);
  const index = LIMITS_MS.findIndex(limit => milliseconds <= limit);
  const bucket = index < 0 ? LIMITS_MS.length : index;
  target.histogram[bucket] = add(target.histogram[bucket], 1);
}
function empty() { return { ...Object.fromEntries(SCALARS.map(key => [key, 0])), completionTime: timing(), cancellationTime: timing(),
  byDeliverySource: Object.fromEntries(DELIVERY_SOURCES.map(source => [source, { events: 0, units: 0, actualProceeds: 0, completedGoals: 0 }])) }; }
function groupTotals(all, key) { if (!own(all, key)) put(all, key, empty()); return all[key]; }
function count(all, groups, key, field, n = 1) { all[field] = add(all[field], n); const g = groupTotals(groups, key); g[field] = add(g[field], n); }
function latency(all, groups, key, field, ms) { duration(all[field], ms); duration(groupTotals(groups, key)[field], ms); }
function deliveryCount(all, groups, key, source, field, n = 1) {
  for (const total of [all, groupTotals(groups, key)]) total.byDeliverySource[source][field] = add(total.byDeliverySource[source][field], n);
}
function goal(row, group, opening = false) {
  if (!row) return null;
  return { id: row.id, sequence: row.sequence, itemId: row.itemId, qty: row.qty, createdAt: row.createdAt,
    deadline: row.deadline, maxOwnCash: row.maxOwnCash, deliveredQty: row.deliveredQty, spent: row.spent,
    proceeds: row.proceeds, bidKind: row.bid.kind, bidId: row.bid.id,
    status: row.status, cancelling: !!row.cancelRequested, group, opening };
}
function readOwners(world, reasons) {
  if (!(world.agents instanceof Map)) throw new TypeError('Intent observation requires individual agents');
  const rows = {};
  for (const [id, actor] of world.agents) {
    if (!identifier(id) || actor.id !== id) throw new Error('Intent observation owner identity differs');
    try {
      if (!actor.productionIntents) throw new Error('Missing native intent state');
      const native = intents.createState(id, actor.productionIntents), group = groupOf(actor);
      for (const row of [native.active, native.lastClosed].filter(Boolean)) {
        if (row.id !== `production_${id}_${row.sequence}` || row.createdAt > world.now || row.checkedAt > world.now
          || row.closedAt !== undefined && row.closedAt > world.now) throw new Error('Unconfirmed intent identity/time');
      }
      put(rows, id, { sequence: native.sequence, observationSequence: native.observationHead.sequence,
        observationId: native.observationHead.id, metrics: copy(native.metrics), group,
        active: goal(native.active, group), lastClosed: native.lastClosed ? {
          id: native.lastClosed.id, sequence: native.lastClosed.sequence, itemId: native.lastClosed.itemId,
          qty: native.lastClosed.qty, createdAt: native.lastClosed.createdAt, closedAt: native.lastClosed.closedAt,
          spent: native.lastClosed.spent, proceeds: native.lastClosed.proceeds, deliveredQty: native.lastClosed.deliveredQty,
          status: native.lastClosed.status, bidKind: native.lastClosed.bid.kind, bidId: native.lastClosed.bid.id } : null });
    } catch { reasons.add('owner-intent-state-unconfirmed'); put(rows, id, null); }
  }
  return rows;
}
function storedOwner(row, previousActive) {
  if (!row) return null;
  const active = row.active ? { ...row.active, ...(previousActive?.id === row.active.id
    ? { group: previousActive.group, opening: previousActive.opening } : {}) } : null;
  // Closed goals are not retained: sequence/metric heads reject their replay.
  const { lastClosed, ...head } = row; return { ...head, active };
}
function begin(world) {
  if (world.phaseState) throw new Error('Intent observation begins at a completed-hour boundary');
  const policyMode = mode(world), reasons = new Set(), observed = empty(), byGroup = {};
  const owners = policyMode === 'persistent' ? readOwners(world, reasons) : {};
  for (const row of Object.values(owners)) if (row?.active) {
    row.active.opening = true; count(observed, byGroup, row.active.group, 'openingActive');
  }
  return { version: VERSION, mode: policyMode, fromHour: whole(world.hour, 'hour'), atHour: world.hour,
    fromAt: whole(world.now, 'time'), at: world.now, sequence: whole(world.sequence, 'world sequence'), hours: 0,
    eventsComplete: reasons.size === 0, incompleteHours: 0, droppedEvents: 0, verifiedHours: 0,
    diagnostics: Object.fromEntries([...reasons].map(reason => [reason, 1])), observed, byGroup,
    owners: Object.fromEntries(Object.entries(owners).map(([id, row]) => [id, storedOwner(row, row?.active)])), lastHour: null };
}
function eventSequence(event) {
  const suffix = typeof event.txnId === 'string' && event.txnId.startsWith('world_tx_') ? event.txnId.slice(9) : '';
  const sequence = /^\d+$/.test(suffix) ? Number(suffix) : NaN;
  return Number.isSafeInteger(sequence) && sequence > 0 && String(sequence) === suffix && event.id === event.txnId ? sequence : null;
}
function sameGoal(a, b) {
  if (!a || !b) return a === b;
  return ['id', 'sequence', 'itemId', 'qty', 'createdAt', 'deadline', 'maxOwnCash', 'deliveredQty', 'spent', 'proceeds', 'bidKind', 'bidId']
    .every(key => a[key] === b[key]);
}
function observe(world, state) {
  if (state?.version !== VERSION) throw new Error('Unsupported intent observation state');
  if (world.phaseState || world.hour !== state.atHour + 1 || world.lastPhase?.hour !== state.atHour)
    throw new Error('Intent observation requires each completed hour exactly once');
  whole(world.now, 'time'); whole(world.sequence, 'world sequence');
  if (world.lastPhase.from !== state.at || world.lastPhase.through !== world.now || world.now - state.at !== HOUR)
    throw new Error('Intent observation phase clock differs from the completed hour');
  if (world.now < state.at || world.sequence < state.sequence) throw new Error('Intent observation clock/sequence regressed');
  if (!Array.isArray(world.events)) throw new TypeError('Intent observation needs the full hour event stream');
  const reasons = new Set();
  if (mode(world) !== state.mode) reasons.add('intent-mode-changed');
  const dropped = Math.max(whole(world.eventsDropped || 0, 'dropped events'), whole(world.lastPhase.eventsDropped || 0, 'phase dropped events'));
  if (dropped) reasons.add('events-dropped');
  const current = state.mode === 'persistent' ? readOwners(world, reasons) : {};
  if (Object.keys(current).length !== Object.keys(state.owners).length
    || Object.keys(current).some(id => !own(state.owners, id))) throw new Error('Intent observation owner set changed');
  const work = copy(state.owners), observed = copy(state.observed), groups = copy(state.byGroup), closed = {};
  let relevantEvents = 0, previousSequence = state.sequence, previousAt = state.at;
  for (const event of world.events) {
    if (!event || typeof event !== 'object') { reasons.add('malformed-event-row'); continue; }
    const isDelivery = ['procurement', 'trade'].includes(event.kind) && event.intentId != null;
    const relevant = ['production-intent', 'production-cost'].includes(event.kind) || isDelivery;
    if (!relevant) continue;
    relevantEvents++;
    if (state.mode !== 'persistent') { reasons.add('intent-event-in-legacy-mode'); continue; }
    const sequence = eventSequence(event), ownerId = isDelivery ? event.sellerId : event.agentId;
    if (sequence === null || sequence <= previousSequence || sequence > world.sequence) { reasons.add('duplicate-or-unconfirmed-event-sequence'); continue; }
    previousSequence = sequence;
    if (!valid(event.at) || event.at < previousAt || event.at < state.at || event.at > world.now
      || event.hour !== state.atHour || event.ok === false || event.replay === true || event.completed === false) {
      reasons.add('event-clock-or-acceptance-unconfirmed'); continue;
    }
    previousAt = event.at;
    const owner = own(work, ownerId) ? work[ownerId] : null;
    if (!owner || !identifier(event.intentId)) { reasons.add('event-owner-or-goal-unconfirmed'); continue; }
    if (event.kind === 'production-intent' && event.action === 'started') {
      const next = owner.sequence + 1;
      const bidKind = event.bidKind ?? 'procurement';
      if (owner.active || event.intentId !== `production_${ownerId}_${next}` || !identifier(event.itemId)
        || !DELIVERY_SOURCES.includes(bidKind) || !identifier(event.bidId) || !valid(event.qty) || !event.qty || !valid(event.maxOwnCash)
        || !valid(event.deadline) || event.deadline <= event.at || event.scope !== 'model-intent-metadata') {
        reasons.add('goal-start-unconfirmed'); continue;
      }
      owner.sequence = next; owner.metrics.started = add(owner.metrics.started, 1);
      owner.active = { id: event.intentId, sequence: next, itemId: event.itemId, qty: event.qty,
        createdAt: event.at, deadline: event.deadline, maxOwnCash: event.maxOwnCash,
        deliveredQty: 0, spent: 0, proceeds: 0, bidKind, bidId: event.bidId,
        group: current[ownerId]?.group || owner.group, opening: false };
      count(observed, groups, owner.active.group, 'started'); count(observed, groups, owner.active.group, 'targetUnitsStarted', event.qty);
      continue;
    }
    const active = owner.active;
    if (!active || active.id !== event.intentId) { reasons.add('foreign-or-closed-goal-event'); continue; }
    if (event.kind === 'production-cost') {
      if (!valid(event.amount) || !event.amount || !identifier(event.sourceId) || event.scope !== 'model-intent-metadata') {
        reasons.add('goal-cost-unconfirmed'); continue;
      }
      active.spent = add(active.spent, event.amount); owner.metrics.spent = add(owner.metrics.spent, event.amount);
      count(observed, groups, active.group, 'grossSpent', event.amount);
    } else if (isDelivery) {
      const source = event.kind === 'procurement' ? 'procurement' : 'auction-buy';
      let proceeds = event.paid;
      if (event.itemId !== active.itemId || !valid(event.qty) || !event.qty || active.bidKind !== source) {
        reasons.add('native-delivery-unconfirmed'); continue;
      }
      if (source === 'procurement') {
        if (event.source !== 'reward-market' || !valid(proceeds)) { reasons.add('native-delivery-unconfirmed'); continue; }
      } else {
        const buyer = world.agents.get(event.buyerId), seller = world.agents.get(ownerId);
        if (event.source !== 'auction' || event.bidId !== active.bidId || !buyer || buyer.id === ownerId || !seller
          || event.buyerAccountId !== (buyer.accountId || buyer.id) || event.sellerAccountId !== (seller.accountId || seller.id)
          || !valid(event.unitPrice) || !event.unitPrice || !valid(event.tax) || event.fee !== 0 || !valid(event.proceeds)
          || event.system === true) { reasons.add('auction-delivery-unconfirmed'); continue; }
        const gross = BigInt(event.qty) * BigInt(event.unitPrice);
        if (gross > BigInt(Number.MAX_SAFE_INTEGER) || BigInt(event.tax) > gross
          || gross - BigInt(event.tax) !== BigInt(event.proceeds)) { reasons.add('auction-delivery-payment-differs'); continue; }
        proceeds = event.proceeds;
      }
      active.deliveredQty = add(active.deliveredQty, event.qty); active.proceeds = add(active.proceeds, proceeds);
      owner.metrics.deliveredQty = add(owner.metrics.deliveredQty, event.qty); owner.metrics.proceeds = add(owner.metrics.proceeds, proceeds);
      count(observed, groups, active.group, 'deliveryUnits', event.qty); count(observed, groups, active.group, 'actualProceeds', proceeds);
      deliveryCount(observed, groups, active.group, source, 'events');
      deliveryCount(observed, groups, active.group, source, 'units', event.qty);
      deliveryCount(observed, groups, active.group, source, 'actualProceeds', proceeds);
      if (active.deliveredQty >= active.qty) {
        owner.metrics.completed = add(owner.metrics.completed, 1); count(observed, groups, active.group, 'completed');
        deliveryCount(observed, groups, active.group, source, 'completedGoals');
        count(observed, groups, active.group, 'overdeliveryUnits', active.deliveredQty - active.qty);
        latency(observed, groups, active.group, 'completionTime', event.at - active.createdAt);
        put(closed, ownerId, { ...active, closedAt: event.at, status: 'completed' }); owner.active = null;
      }
    } else if (event.kind === 'production-intent' && event.action === 'cancelled') {
      if (event.itemId !== active.itemId || !identifier(event.reason) || event.spent !== active.spent
        || event.deliveredQty !== active.deliveredQty) { reasons.add('goal-cancellation-unconfirmed'); continue; }
      owner.metrics.cancelled = add(owner.metrics.cancelled, 1); count(observed, groups, active.group, 'cancelled');
      latency(observed, groups, active.group, 'cancellationTime', event.at - active.createdAt);
      put(closed, ownerId, { ...active, closedAt: event.at, status: 'cancelled' }); owner.active = null;
      continue;
    } else { reasons.add('unknown-intent-action'); continue; }
    // Native helper observation heads advance only for actual cost/delivery.
    owner.observationSequence = sequence; owner.observationId = event.txnId;
  }
  for (const [id, actual] of Object.entries(current)) {
    const expected = work[id];
    if (!actual || !expected) continue;
    if (actual.group !== expected.group) reasons.add('owner-profile-changed');
    if (actual.sequence !== expected.sequence || actual.observationSequence !== expected.observationSequence
      || actual.observationId !== expected.observationId || METRICS.some(key => actual.metrics[key] !== expected.metrics[key]))
      reasons.add('owner-counter-or-observation-head-differs');
    if (!sameGoal(actual.active, expected.active)) reasons.add('owner-active-goal-differs');
    if (own(closed, id)) {
      const a = actual.lastClosed, b = closed[id];
      if (!a || Object.keys(a).some(key => a[key] !== b[key])) reasons.add('owner-last-closure-differs');
    }
  }
  const complete = reasons.size === 0, accept = state.eventsComplete && complete;
  const owners = Object.fromEntries(Object.entries(current).map(([id, row]) =>
    [id, storedOwner(row, work[id]?.active)]));
  const next = { ...state, owners, at: world.now, atHour: world.hour, sequence: world.sequence,
    hours: state.hours + 1, eventsComplete: state.eventsComplete && complete,
    incompleteHours: state.incompleteHours + (complete ? 0 : 1), droppedEvents: add(state.droppedEvents, dropped),
    verifiedHours: state.verifiedHours + (accept ? 1 : 0),
    observed: accept ? observed : state.observed, byGroup: accept ? groups : state.byGroup,
    diagnostics: copy(state.diagnostics), lastHour: { hour: world.hour, relevantEvents, eventsComplete: complete,
      reasons: [...reasons].sort(), pendingGoals: Object.values(current).filter(row => row?.active).length } };
  for (const reason of reasons) increment(next.diagnostics, reason);
  Object.assign(state, next); return state;
}
function timeView(raw) { return { ...copy(raw), meanMs: raw.count ? raw.sumMs / raw.count : null, upperBoundsMs: [...LIMITS_MS, null] }; }
function totalsView(raw) { return { ...copy(raw), completionTime: timeView(raw.completionTime), cancellationTime: timeView(raw.cancellationTime) }; }
function pendingView(world, state) {
  const pending = { goals: 0, remainingDeliveryUnits: 0, childActionsPending: 0, cancelling: 0,
    calendarAge: timing(), byGroup: {} };
  for (const [id, row] of Object.entries(state.owners)) if (row?.active) {
    const active = row.active; pending.goals++; pending.remainingDeliveryUnits = add(pending.remainingDeliveryUnits, active.qty - active.deliveredQty);
    if (active.cancelling) pending.cancelling++;
    if (world.pendingActions?.[id]?.productionIntentId === active.id) pending.childActionsPending++;
    duration(pending.calendarAge, world.now - active.createdAt); increment(pending.byGroup, active.group);
  }
  pending.calendarAge = timeView(pending.calendarAge); return pending;
}
function summarize(world, state) {
  if (state?.version !== VERSION || world.phaseState || state.atHour !== world.hour || state.at !== world.now)
    throw new Error('Intent observation summary needs the observed completed-hour boundary');
  const applicable = state.mode === 'persistent', finalReasons = new Set();
  if (mode(world) !== state.mode) finalReasons.add('intent-mode-changed');
  if (world.sequence !== state.sequence) finalReasons.add('unobserved-world-sequence');
  if (applicable) {
    const current = readOwners(world, finalReasons);
    if (Object.keys(current).length !== Object.keys(state.owners).length) finalReasons.add('owner-final-state-differs');
    for (const [id, actual] of Object.entries(current)) {
      const expected = own(state.owners, id) ? state.owners[id] : null;
      if (!actual || !expected || actual.sequence !== expected.sequence || actual.group !== expected.group
        || actual.observationSequence !== expected.observationSequence || actual.observationId !== expected.observationId
        || METRICS.some(key => actual.metrics[key] !== expected.metrics[key]) || !sameGoal(actual.active, expected.active)
        || actual.active?.status !== expected.active?.status || actual.active?.cancelling !== expected.active?.cancelling)
        finalReasons.add('owner-final-state-differs');
    }
  }
  const complete = applicable && state.eventsComplete && finalReasons.size === 0;
  const diagnostics = copy(state.diagnostics);
  for (const reason of finalReasons) increment(diagnostics, reason);
  const pending = complete ? pendingView(world, state) : null;
  if (complete && state.observed.openingActive + state.observed.started !== state.observed.completed + state.observed.cancelled + pending.goals)
    throw new Error('Observed goal partition differs from current pending goals');
  return { version: VERSION, mode: state.mode, applicable, notApplicableReason: applicable ? null : 'persistent-intents-disabled',
    fromHour: state.fromHour, throughHour: state.atHour, observedHours: state.hours,
    eventsComplete: applicable ? state.eventsComplete && finalReasons.size === 0 : null,
    incompleteHours: state.incompleteHours, droppedEvents: state.droppedEvents,
    diagnostics, lastHour: copy(state.lastHour), verifiedPrefixHours: state.verifiedHours,
    totals: complete ? totalsView(state.observed) : null,
    byGroup: complete ? Object.fromEntries(Object.entries(state.byGroup).map(([key, row]) => [key, totalsView(row)])) : null,
    pendingAtWindowEnd: pending, rightCensoredGoals: pending?.goals ?? null,
    observedPartial: applicable && !complete ? { meaning: 'Verified prefix only; not complete goal statistics',
      totals: totalsView(state.observed), byGroup: copy(state.byGroup) } : null,
    monetaryMutations: false, productionProfitMeasured: false, playerInterestMeasured: false,
    semantics: ['One goal per owner; canonical goal sequence and actual native helper counter heads reconcile the full ordered hour stream.',
      'Completed means target units delivered through accepted native procurement or an actual funded player buy-order fill; each source is reported separately.',
      'A player fill is the existing native trade event with matching intent/bid/owner heads and exact gross minus native tax equal to actual proceeds; it is not another procurement or money source.',
      'grossSpent and actualProceeds are diagnostic mirrors of native payments, not additional burns, issuance or profit.',
      'Latency uses calendar milliseconds from goal start; open goals are right-censored and excluded from closed-goal latency means.',
      'Opening active goals are left-truncated observations; their earlier expenses are excluded from window payment totals.',
      'Groups use owner role/tier/premium when the goal enters observation; at most 30 groups and one active record per owner.',
      'Any incomplete stream disables complete totals for the entire interval. Only the verified prefix remains diagnostic.'] };
}
module.exports = { VERSION, begin, observe, summarize };
