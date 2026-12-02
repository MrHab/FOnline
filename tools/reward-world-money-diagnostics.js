'use strict';

// Observation of accepted event metadata only. No policy, wallet, quote,
// provenance capability, source reconstruction or model import lives here.
const VERSION = 1, MAX_CATALOG = 2048;
const BASIS = ['usedQty', 'knownQty', 'unknownQty', 'cashBasisMicros',
  'statisticalUnknownQtyMicros', 'externalQuoteQty', 'acceptedEpisodes', 'rejectedEpisodes'];
const CASH = ['issued', 'funded', 'procurementIssued', 'procurementTransferred', 'paid', 'burned', 'retiredFunding'];
const MONEY = ['personalIssued', 'procurementIssued', 'auctionIssued', 'externalIssued', 'activitiesIssued',
  'rewardSupplyBurned', 'auctionBurned', 'externalBurned', 'activitiesBurned', 'procurementTransferred'];
const ACTIVE = new Set(['active', 'active-viability-limited']);
const copy = value => structuredClone(value);
const own = (o, k) => Object.hasOwn(o, k);
const valid = n => Number.isSafeInteger(n) && n >= 0;
function whole(n, label) { if (!valid(n)) throw new TypeError(`Invalid money diagnostics ${label}`); return n; }
function add(a, b) { return whole(a + b, 'sum'); }
function put(o, k, v) { Object.defineProperty(o, k, { value: v, writable: true, configurable: true, enumerable: true }); }
function inc(o, k, n = 1) { put(o, k, add(own(o, k) ? o[k] : 0, n)); }
function boundedInc(o, k, limit, state) {
  if (!own(o, k) && Object.keys(o).length >= limit) { k = '__other__'; state.reasonRowsTruncated = true; }
  inc(o, k);
}
function id(v) { return typeof v === 'string' && v.length > 0 && v.length <= 180 && !/[\x00-\x1f]/u.test(v); }
function range() { return { count: 0, sum: 0, min: null, max: null }; }
function measure(row, n) { whole(n, 'measurement'); row.count++; row.sum = add(row.sum, n); row.min = row.min === null ? n : Math.min(row.min, n); row.max = row.max === null ? n : Math.max(row.max, n); }
function amountRow() { return { events: 0, personalIssued: 0, fundingPermission: 0, authoredBudget: 0, appliedBudget: 0, budgetCuts: 0 }; }
function amounts(row, e, funding) {
  row.events++; row.personalIssued = add(row.personalIssued, e.marks); row.fundingPermission = add(row.fundingPermission, funding);
  row.authoredBudget = add(row.authoredBudget, e.authoredBudget); row.appliedBudget = add(row.appliedBudget, e.budget);
  row.budgetCuts = add(row.budgetCuts, e.authoredBudget - e.budget);
}
function procureRow() { return { events: 0, qty: 0, paid: 0 }; }
function procure(row, e) { row.events++; row.qty = add(row.qty, e.qty); row.paid = add(row.paid, e.paid); }
function empty() {
  return { hunts: amountRow(), byStatus: {}, byFallbackReason: {}, byFloorEquality: {},
    reportedViabilityLimited: 0, targetShortfallPositive: 0,
    requestedFactorBps: { ...range(), upperBounds: [0, 1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000, 9000, 10000], histogram: Array(11).fill(0) },
    routeFloorBudget: range(), monotoneMinimumBudget: range(), targetShortfall: range(),
    cashCostBasis: { withEvidence: 0, withoutEvidence: 0, ...Object.fromEntries(BASIS.map(k => [k, 0])) },
    verifiedIncomeCredit: 0, incomeAttributionUsedEvents: 0,
    procurement: { ...procureRow(), bySku: {}, bySkuCraftObservation: {}, matchingParentCraftAssociation: procureRow() },
    cashHeads: Object.fromEntries(CASH.map(k => [k, 0])), moneySources: Object.fromEntries(MONEY.map(k => [k, 0])) };
}
function heads(world) {
  if (world.phaseState || !(world.agents instanceof Map) || !(world.items instanceof Map) || world.items.size > MAX_CATALOG)
    throw new TypeError('Money diagnostics require a completed-hour individual world/catalog');
  const hunts = {}, crafted = {};
  for (const [key, actor] of world.agents) {
    if (!id(key) || actor.id !== key) throw new TypeError('Money diagnostics owner identity differs');
    put(hunts, key, whole(actor.huntHead, 'hunt head'));
  }
  for (const [key, item] of world.items) {
    if (!id(key) || item.id !== key) throw new TypeError('Money diagnostics catalog identity differs');
    put(crafted, key, whole(world.book.itemFlows.byItem[key]?.crafted ?? 0, 'crafted head'));
  }
  const money = { personalIssued: world.book.metrics.issued || 0, procurementIssued: world.book.metrics.procurementIssued || 0,
    auctionIssued: world.auction?.metrics?.issued || 0, externalIssued: world.cash?.externalIssued || 0,
    activitiesIssued: world.activities?.monetary?.issued || 0, rewardSupplyBurned: world.book.metrics.burned || 0,
    auctionBurned: world.auction?.metrics?.burned || 0, externalBurned: world.cash?.externalBurned || 0,
    activitiesBurned: world.activities?.monetary?.burned || 0, procurementTransferred: world.book.metrics.procurementTransferred || 0 };
  for (const [key, n] of Object.entries(money)) whole(n, `money source ${key}`);
  return { hour: whole(world.hour, 'hour'), at: whole(world.now, 'time'), sequence: whole(world.sequence, 'sequence'), hunts, crafted, money,
    cash: Object.fromEntries(CASH.map(k => [k, whole(world.book.metrics[k] || 0, `cash head ${k}`)])) };
}
function same(a, b) { return JSON.stringify(a) === JSON.stringify(b); }
function begin(world, options = {}) {
  const bounds = { maxHours: options.maxHours ?? 72, maxSkuRows: options.maxSkuRows ?? 128, maxReasonRows: options.maxReasonRows ?? 64 };
  for (const [k, n] of Object.entries(bounds)) if (!valid(n) || n < 1 || n > (k === 'maxHours' ? 720 : k === 'maxSkuRows' ? MAX_CATALOG : 128))
    throw new TypeError(`Invalid money diagnostics bound ${k}`);
  const current = heads(world), mode = world.options?.budgetMode || 'authored';
  if (mode !== 'native') throw new TypeError('Money diagnostics require native budget mode');
  return { version: VERSION, mode, bounds, fromHour: current.hour, hours: 0, previous: current,
    eventsComplete: true, incompleteHours: 0, diagnostics: {}, reasonRowsTruncated: false,
    observed: empty(), openingCrafted: copy(current.crafted), hourly: [], parentCraft: {}, lastHour: null };
}
function bucket(dict, key, limit, state) {
  if (!own(dict, key) && Object.keys(dict).length >= limit) { state.reasonRowsTruncated = true; key = '__other__'; }
  if (!own(dict, key)) put(dict, key, amountRow());
  return dict[key];
}
function policy(e, mode) {
  if (![e.marks, e.budget, e.authoredBudget].every(valid) || e.budget > e.authoredBudget) return null;
  const p = e.budgetPolicy;
  if (mode === 'authored') return p == null && e.budget === e.authoredBudget
    ? { status: 'authored-no-policy', reason: null, funding: null, raw: null } : null;
  if (!p || p.version !== 1 || ![...ACTIVE, 'authored-fallback'].includes(p.status)
    || p.moneyBudget !== e.budget || p.authoredBudget !== e.authoredBudget || p.actualPersonal !== e.marks || !valid(p.fundingPermission)) return null;
  if (p.status === 'authored-fallback' && (!id(p.reason) || e.budget !== e.authoredBudget)) return null;
  if (ACTIVE.has(p.status) && (![p.factorBps, p.routeFloorBudget, p.monotoneMinimumBudget, p.targetShortfall, p.verifiedIncomeCredit].every(valid) || p.factorBps > 10000)) return null;
  if (p.cashCostBasis !== undefined) {
    const b = p.cashCostBasis;
    if (!b || b.version !== 1 || b.scope !== 'completed-activity-cash-cost' || b.futureSupplyProven !== false
      || BASIS.some(k => !valid(b[k])) || b.usedQty !== b.knownQty + b.unknownQty || !b.knownQty && b.cashBasisMicros) return null;
  } else if (ACTIVE.has(p.status)) return null;
  return { status: p.status, reason: p.reason || null, funding: p.fundingPermission, raw: p };
}
function floorEquality(p, money) {
  if (!p || !ACTIVE.has(p.status)) return 'not-applicable';
  const route = p.routeFloorBudget === money, monotone = p.monotoneMinimumBudget === money;
  return route && monotone ? 'route-and-monotone-equal-applied' : route ? 'route-equals-applied'
    : monotone ? 'monotone-equals-applied' : 'neither-equals-applied';
}
function sumKeys(o, key) { return Object.values(o).reduce((n, row) => add(n, row[key] || 0), 0); }
function observe(world, state) {
  if (state?.version !== VERSION) throw new TypeError('Unknown money diagnostics state');
  if (state.hours >= state.bounds.maxHours) throw new Error('Money diagnostics declared hour cap reached');
  const current = heads(world), old = state.previous;
  if (current.hour !== old.hour + 1 || world.lastPhase?.hour !== old.hour || current.at <= old.at) throw new Error('Observe each completed hour once');
  if (!same(Object.keys(current.hunts), Object.keys(old.hunts)) || !same(Object.keys(current.crafted), Object.keys(old.crafted))) throw new Error('Money diagnostics owner/catalog set changed');
  const next = copy(state), total = next.observed, reasons = new Set(), hour = { hour: current.hour, hunts: 0, personalIssued: 0, fundingPermission: 0,
    procurementPaid: 0, byStatus: {}, byFallbackReason: {}, byFloorEquality: {}, factorBps: range(), cash: {}, moneySources: {}, eventsComplete: false };
  const expected = {}, seenHunts = {}, crafts = copy(old.crafted);
  let lastSequence = old.sequence;
  if ((world.options?.budgetMode || 'authored') !== state.mode) reasons.add('budget-mode-changed');
  const dropped = Math.max(whole(world.eventsDropped || 0, 'dropped'), whole(world.lastPhase.eventsDropped || 0, 'phase dropped'));
  if (dropped) reasons.add('events-dropped');
  for (const [key, n] of Object.entries(current.hunts)) {
    if (n < old.hunts[key]) throw new Error('Money diagnostics hunt head regressed');
    put(expected, key, n - old.hunts[key]);
  }
  for (const k of CASH) {
    const delta = current.cash[k] - old.cash[k]; if (delta < 0) throw new Error('Money diagnostics cash head regressed');
    hour.cash[k] = delta; total.cashHeads[k] = add(total.cashHeads[k], delta);
  }
  for (const k of MONEY) {
    const delta = current.money[k] - old.money[k]; if (delta < 0) throw new Error('Money diagnostics source head regressed');
    hour.moneySources[k] = delta; total.moneySources[k] = add(total.moneySources[k], delta);
  }
  if (!Array.isArray(world.events)) throw new TypeError('Money diagnostics need actual events');
  const seenIds = new Set(), seenHuntIds = new Set();
  for (const e of world.events) {
    const m = /^world_tx_([1-9]\d*)$/u.exec(e.txnId || ''), seq = m ? Number(m[1]) : NaN;
    if (!valid(seq) || seq !== lastSequence + 1 || seenIds.has(e.txnId)) reasons.add('event-sequence-unconfirmed');
    else lastSequence = seq;
    seenIds.add(e.txnId);
    if (e.hour !== old.hour || e.at < old.at || e.at > current.at || e.ok === false || e.replay === true || e.completed === false) { reasons.add('event-not-current-accepted'); continue; }
    if (e.kind === 'production-intent' && e.action === 'started' && own(current.hunts, e.agentId)) delete next.parentCraft[e.agentId];
    if (e.kind === 'craft') {
      if (!own(crafts, e.itemId) || !valid(e.qty) || !e.qty || !own(current.hunts, e.agentId)) { reasons.add('craft-output-unconfirmed'); continue; }
      crafts[e.itemId] = add(crafts[e.itemId], e.qty);
      if (id(e.intentId)) put(next.parentCraft, e.agentId, { intentId: e.intentId, itemId: e.itemId });
    }
    if (e.kind === 'hunt') {
      const prefix = `world_${e.agentId}_hunt_`, suffix = typeof e.eventId === 'string' && e.eventId.startsWith(prefix) ? e.eventId.slice(prefix.length) : '';
      const head = /^\d+$/u.test(suffix) ? Number(suffix) : NaN;
      if (!own(current.hunts, e.agentId) || !valid(head) || String(head) !== suffix || head <= old.hunts[e.agentId] || head > current.hunts[e.agentId]) { reasons.add('hunt-head-unconfirmed'); continue; }
      if (seenHuntIds.has(e.eventId)) { reasons.add('duplicate-hunt-event'); continue; } seenHuntIds.add(e.eventId);
      inc(seenHunts, e.agentId);
      const p = policy(e, state.mode); if (!p) { reasons.add('hunt-policy-unconfirmed'); continue; }
      // Authored mode cannot supply exact per-receipt funding here; this paired
      // experiment requires native mode, while authored remains explicit null.
      const funding = p.funding ?? 0;
      amounts(total.hunts, e, funding); hour.hunts++; hour.personalIssued = add(hour.personalIssued, e.marks); hour.fundingPermission = add(hour.fundingPermission, funding);
      amounts(bucket(total.byStatus, p.status, 8, next), e, funding); inc(hour.byStatus, p.status);
      if (p.reason) { amounts(bucket(total.byFallbackReason, p.reason, state.bounds.maxReasonRows, next), e, funding); boundedInc(hour.byFallbackReason, p.reason, state.bounds.maxReasonRows, next); }
      const equality = floorEquality(p.raw, e.budget);
      amounts(bucket(total.byFloorEquality, equality, 8, next), e, funding); inc(hour.byFloorEquality, equality);
      const b = p.raw?.cashCostBasis;
      if (b) { total.cashCostBasis.withEvidence++; for (const k of BASIS) total.cashCostBasis[k] = add(total.cashCostBasis[k], b[k]); }
      else total.cashCostBasis.withoutEvidence++;
      if (p.raw && ACTIVE.has(p.status)) {
        for (const k of ['routeFloorBudget', 'monotoneMinimumBudget', 'targetShortfall']) measure(total[k], p.raw[k]);
        measure(total.requestedFactorBps, p.raw.factorBps); measure(hour.factorBps, p.raw.factorBps);
        const i = total.requestedFactorBps.upperBounds.findIndex(n => p.raw.factorBps <= n); total.requestedFactorBps.histogram[i]++;
        if (p.raw.targetShortfall) total.targetShortfallPositive++;
        if (p.status === 'active-viability-limited') total.reportedViabilityLimited++;
        total.verifiedIncomeCredit = add(total.verifiedIncomeCredit, p.raw.verifiedIncomeCredit);
        if (p.raw.incomeAttributionUsed === true) total.incomeAttributionUsedEvents++;
      }
    }
    if (e.kind === 'procurement') {
      if (e.source !== 'reward-market' || !own(current.hunts, e.sellerId) || !own(crafts, e.itemId) || !valid(e.qty) || !e.qty || !valid(e.paid)) { reasons.add('procurement-event-unconfirmed'); continue; }
      procure(total.procurement, e); hour.procurementPaid = add(hour.procurementPaid, e.paid);
      if (!own(total.procurement.bySku, e.itemId)) put(total.procurement.bySku, e.itemId, { ...procureRow(), craftedOutputBeforeBegin: state.openingCrafted[e.itemId], observedCraftedOutput: 0,
        observationClasses: {}, matchingParentCraftAssociation: procureRow() });
      const row = total.procurement.bySku[e.itemId], item = world.items.get(e.itemId), gear = ['weapons', 'armor'].includes(item.category);
      procure(row, e);
      const classification = gear ? crafts[e.itemId] === 0 ? 'gear-no-recorded-craft-sku' : 'gear-with-recorded-craft-sku' : 'nongear-unresolved';
      for (const dict of [total.procurement.bySkuCraftObservation, row.observationClasses]) {
        if (!own(dict, classification)) put(dict, classification, procureRow()); procure(dict[classification], e);
      }
      const association = next.parentCraft[e.sellerId];
      if (id(e.intentId) && association?.intentId === e.intentId && association.itemId === e.itemId) {
        procure(total.procurement.matchingParentCraftAssociation, e); procure(row.matchingParentCraftAssociation, e);
      }
    }
  }
  if (lastSequence !== current.sequence) reasons.add('final-event-sequence-differs');
  if (Object.entries(expected).some(([key, n]) => n !== (seenHunts[key] || 0))) reasons.add('hunt-event-count-differs');
  if (Object.entries(current.crafted).some(([key, n]) => n !== crafts[key])) reasons.add('crafted-flow-head-differs');
  if (hour.personalIssued !== hour.cash.issued) reasons.add('personal-issued-head-differs');
  if (state.mode === 'native' && hour.fundingPermission !== hour.cash.funded) reasons.add('funding-permission-head-differs');
  if (hour.procurementPaid !== add(hour.cash.procurementIssued, hour.cash.procurementTransferred) || hour.procurementPaid !== hour.cash.paid) reasons.add('procurement-payment-head-differs');
  for (const [key, row] of Object.entries(total.procurement.bySku)) row.observedCraftedOutput = current.crafted[key] - row.craftedOutputBeforeBegin;
  hour.eventsComplete = reasons.size === 0; hour.reasons = [...reasons].sort();
  next.previous = current; next.hours++; next.eventsComplete &&= hour.eventsComplete;
  if (!hour.eventsComplete) next.incompleteHours++;
  for (const reason of reasons) inc(next.diagnostics, reason);
  next.lastHour = hour; next.hourly.push(hour); Object.assign(state, next); return state;
}
function restore(world, raw) {
  if (raw?.version !== VERSION || !valid(raw.hours) || raw.hours > raw.bounds?.maxHours || raw.hourly?.length !== raw.hours
    || !same(raw.previous, heads(world)) || raw.previous.hour !== raw.fromHour + raw.hours) throw new TypeError('Money diagnostics saved boundary differs');
  const saved = copy(raw); begin(world, saved.bounds); return saved;
}
function summarize(world, state) {
  if (state?.version !== VERSION || !same(state.previous, heads(world))) throw new Error('Money diagnostics summary needs observed boundary');
  const totals = copy(state.observed), allSku = Object.entries(totals.procurement.bySku).sort(([a], [b]) => a.localeCompare(b));
  const omitted = allSku.slice(state.bounds.maxSkuRows);
  totals.procurement.bySku = Object.fromEntries(allSku.slice(0, state.bounds.maxSkuRows));
  totals.procurement.omittedSkuRows = omitted.length;
  totals.procurement.omittedSkuTotals = Object.fromEntries(['events', 'qty', 'paid'].map(k => [k, sumKeys(Object.fromEntries(omitted), k)]));
  return { version: VERSION, scope: 'accepted-hunt-and-reward-procurement-metadata', mode: state.mode,
    fromHour: state.fromHour, throughHour: state.previous.hour, observedHours: state.hours, bounds: copy(state.bounds),
    eventsComplete: state.eventsComplete, incompleteHours: state.incompleteHours, diagnostics: copy(state.diagnostics), reasonRowsTruncated: state.reasonRowsTruncated,
    totals: state.eventsComplete ? totals : null, observedPartial: state.eventsComplete ? null : totals, hourly: copy(state.hourly),
    unavailable: { causalBindingProven: false, unknownManufacturerFloorMicros: null,
      unknownManufacturerFloorBindingReasons: null, exactNewlyManufacturedProcurementPaid: null, exactOpeningGearProcurementPaid: null,
      perSkuProcurementIssued: null, perSkuProcurementTransferred: null },
    semantics: [
      'Personal issued values and funding permission are separate actual admission scalars; permission is not money already issued.',
      'Route/monotone equality-to-applied is not a causal binding certificate, especially on ties or target shortfall.',
      'No-recorded-craft gear is a cumulative SKU observation, not exact opening physical lineage; craft-associated parent is goal metadata only.',
      'Cash-cost known quantities concern attached evidence only; absent evidence does not prove unknown manufactured input.',
      'Procurement payment reconciles total issued+reserve transfer; no per-SKU financial leg allocation is inferred.',
      'cashHeads are reward-book metrics. moneySources adds actual auction/external/activity monetary heads once; transfers remain separate.',
      'Unknown manufacturer monetary floor and exact sold-lot origin are not present in current receipts/events and remain null.' ] };
}
module.exports = { VERSION, begin, observe, restore, summarize, sourceFiles: () => [__filename] };
