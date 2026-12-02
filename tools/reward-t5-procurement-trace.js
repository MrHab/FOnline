'use strict';

// Optional bounded observation of model operations. One row per authored T5
// weapon/armor, fixed counters and at most twelve examples; no event ledger.
const assert = require('node:assert/strict');
const reward = require('../src/server/reward-market');
const fields = ['manufactured', 'craftInputConsumed', 'personalPurchased', 'personalEquippedFromProducer',
  'producerAttemptCalls', 'producerAttemptUnits', 'producerSubmitted', 'producerAccepted',
  'hunterAttemptCalls', 'hunterAttemptUnits', 'hunterSubmitted', 'hunterAccepted',
  'reservationGenerations', 'reservationOfferedUnits', 'fundedProfitableObservations',
  'unfundedProfitableObservations', 'unprofitableObservations', 'noDemandObservations', 'personalDemandObservations'];
const sum = rows => rows.reduce((n, value) => n + value, 0);
function create(items) {
  return { version: 1, byItem: Object.fromEntries([...items.values()]
    .filter(item => item.tier === 5 && ['weapons', 'armor'].includes(item.category))
    .map(item => [item.id, { ...Object.fromEntries(fields.map(key => [key, 0])),
      declines: {}, craftFailures: {}, lastReservationId: null, peakReservedQty: 0 }])),
  fundingByTier: {}, examples: [], observations: 0 };
}
function add(model, id, field, qty = 1) {
  const row = model.t5Trace?.byItem[id]; if (!row || !qty) return;
  assert.ok(fields.includes(field) && Number.isSafeInteger(qty) && qty >= 0);
  row[field] += qty; assert.ok(Number.isSafeInteger(row[field]));
}
function decline(model, id, owner, reason, qty) {
  const row = model.t5Trace?.byItem[id]; if (!row || !qty) return;
  const key = `${owner}:${reason}`, previous = row.declines[key] || { calls: 0, unitAttempts: 0 };
  row.declines[key] = { calls: previous.calls + 1, unitAttempts: previous.unitAttempts + qty };
  if (model.t5Trace.examples.length < 12) model.t5Trace.examples.push({ hour: model.hour, id, owner, reason, qty });
}
function craftFailure(model, id, reason) {
  if (!model.t5Trace) return false;
  model.lastCraftFailureReason = reason;
  const row = model.t5Trace.byItem[id];
  if (row) row.craftFailures[reason] = (row.craftFailures[reason] || 0) + 1;
  return false;
}
function observe(model) {
  if (!model.t5Trace) return;
  model.t5Trace.observations++;
  for (const [id, held] of Object.entries(model.book.procurementReservations?.byItem || {})) {
    const row = model.t5Trace.byItem[id]; assert.ok(row, 'non-T5 gear reservation');
    row.peakReservedQty = Math.max(row.peakReservedQty, held.remaining);
    if (held.id !== row.lastReservationId) {
      row.lastReservationId = held.id; row.reservationGenerations++; row.reservationOfferedUnits += held.initialQty;
    }
  }
}
function funding(model, tier, activities, before) {
  if (!model.t5Trace) return;
  const row = model.t5Trace.fundingByTier[tier] ||= { activities: 0, personal: 0, premium: 0, funded: 0 };
  row.activities += activities;
  for (const [field, metric] of [['personal', 'issued'], ['premium', 'premium'], ['funded', 'funded']])
    row[field] += model.book.metrics[metric] - before[metric];
}
function report(model, unitCostOf = () => null) {
  if (!model.t5Trace) return undefined;
  observe(model);
  const diagnostics = reward.procurementDiagnostics(model.book, model.rewardConfig,
    id => model.book._catalog.get(id)?.price || 0, model.now);
  const rows = {};
  for (const [id, counters] of Object.entries(model.t5Trace.byItem)) {
    const producer = model.producer.get(id) || 0;
    const difference = counters.manufactured - counters.craftInputConsumed - counters.personalPurchased
      - counters.producerAccepted - producer;
    assert.equal(difference, 0, `${id}: first destination of manufactured T5`);
    rows[id] = { ...structuredClone(counters), producerStock: producer, hunterStock: model.hunter.get(id) || 0,
      unitCostAtEnd: unitCostOf(id),
      equippedNow: sum(model.equipment.flat().map(actor => actor.gear.filter(row => row.id === id).length)),
      firstDestinationDifference: difference, current: diagnostics.byItem[id] || null };
  }
  return { version: 1, observations: model.t5Trace.observations,
    fundingByTier: structuredClone(model.t5Trace.fundingByTier), examples: structuredClone(model.t5Trace.examples),
    totals: Object.fromEntries([...fields, 'producerStock', 'hunterStock', 'equippedNow', 'firstDestinationDifference']
      .map(key => [key, sum(Object.values(rows).map(row => row[key]))])), byItem: rows,
    semantics: [
      'Manufactured first destinations reconcile exactly: personal purchase, accepted producer sale, recipe input consumption or current producer stock. They do not classify subsequent circulation of the same unit.',
      'PersonalEquippedFromProducer counts an actual newly manufactured replacement bought from the producer and equipped in that call; equippedNow also contains opening, reward and recovered equipment.',
      'AttemptUnits and decline unitAttempts may revisit the same physical inventory across calls; submitted and accepted counters count actual quote execution quantities.',
      'ReservationOfferedUnits counts immutable offer generations, including reoffering after expiry; it is permission backed by existing treasury, never manufactured or accepted stock.',
      'Producer profitability uses current modeled material opportunity cost plus actual mandatory repair and station fee assumptions. Declines before submission are model decisions, not executed server refusals.'
    ] };
}
module.exports = { create, add, decline, craftFailure, observe, funding, report };
