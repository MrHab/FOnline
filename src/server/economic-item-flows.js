'use strict';

const HOUR = 3600000;
const FIELDS = ['opening', 'world', 'crafted', 'recycled', 'consumed', 'destroyed', 'systemConsumed'];
const whole = value => {
  if (!Number.isFinite(Number(value))) return 0;
  const quantity = Math.max(0, Math.floor(Number(value)));
  if (!Number.isSafeInteger(quantity)) throw new RangeError('Item-flow quantity exceeds the safe integer range');
  return quantity;
};
const add = (a, b) => {
  const result = a + b;
  if (!Number.isSafeInteger(result)) throw new RangeError('Item-flow total exceeds the safe integer range');
  return result;
};
const rateValue = value => Number.isFinite(Number(value)) ? Math.max(0, Math.min(1e12, Number(value))) : 0;
const timestamp = (value, now) => Number.isFinite(Number(value))
  ? Math.max(0, Math.min(now, Math.floor(Number(value)))) : now;
const idOf = value => String(value || '').replace(/[^a-zA-Z0-9_-]/g, '').slice(0, 128);
const empty = () => Object.fromEntries(FIELDS.map(key => [key, 0]));
const rowOf = raw => Object.fromEntries(FIELDS.map(key => [key, whole(raw?.[key])]));

function normalize(raw = {}, now = Date.now()) {
  const byItem = {}, hours = {}, rates = {}, remainder = {};
  for (const [id, row] of Object.entries(raw.byItem || {})) if (idOf(id)) byItem[idOf(id)] = rowOf(row);
  const oldest = Math.floor(now / HOUR) - 168;
  for (const [hour, rows] of Object.entries(raw.hours || {})) {
    if (!Number.isInteger(Number(hour)) || Number(hour) < oldest || Number(hour) > Math.floor(now / HOUR)) continue;
    hours[hour] = Object.fromEntries(Object.entries(rows || {}).filter(([id]) => idOf(id))
      .map(([id, row]) => [idOf(id), rowOf(row)]));
  }
  for (const [id, row] of Object.entries(raw.rates || {})) if (idOf(id)) rates[idOf(id)] = {
    supply: rateValue(row.supply), demand: rateValue(row.demand),
    supplySamples: whole(row.supplySamples), demandSamples: whole(row.demandSamples),
    sampledAt: timestamp(row.sampledAt ?? now, now)
  };
  for (const [id, value] of Object.entries(raw.remainder || {})) if (idOf(id))
    remainder[idOf(id)] = Math.max(0, Math.min(.999999999999, Number(value) || 0));
  return { version: 1, startedAt: timestamp(raw.startedAt ?? now, now), byItem, hours, rates, remainder };
}

function aggregate(rows = []) {
  const totals = new Map();
  for (const row of rows) {
    const id = idOf(row?.id), qty = whole(row?.qty);
    if (id && qty) totals.set(id, add(totals.get(id) || 0, qty));
  }
  return totals;
}

function netConsumed(inputs = [], returned = []) {
  const refunds = aggregate(returned);
  return [...aggregate(inputs)].map(([id, qty]) => ({ id, qty: Math.max(0, qty - (refunds.get(id) || 0)) }))
    .filter(row => row.qty > 0);
}

// Each change copies only the touched SKU and hour, preserving staged transactions.
// Inventory transfers are deliberately absent from this API.
function record(raw, catalog, input = {}, now = Date.now()) {
  const previous = raw || normalize({}, now), hour = Math.floor(now / HOUR);
  const next = { ...previous, byItem: { ...previous.byItem }, hours: { ...previous.hours },
    rates: { ...previous.rates }, remainder: { ...previous.remainder } };
  const changes = new Map();
  for (const field of FIELDS) for (const [id, qty] of aggregate(input[field])) {
    if (!catalog.has(id)) continue;
    const row = changes.get(id) || empty(); row[field] = add(row[field], qty); changes.set(id, row);
  }
  if (!changes.size) return { state: previous, changed: false, consumed: [] };
  const bucket = next.hours[hour] = { ...(previous.hours[hour] || {}) };
  for (const [id, change] of changes) {
    const total = next.byItem[id] = { ...(previous.byItem[id] || empty()) };
    const sample = bucket[id] = { ...(bucket[id] || empty()) };
    for (const field of FIELDS) {
      total[field] = add(total[field], change[field]); sample[field] = add(sample[field], change[field]);
    }
    const rate = next.rates[id] = { ...(previous.rates[id] || {
      supply: 0, demand: 0, supplySamples: 0, demandSamples: 0, sampledAt: now }) };
    rate.supplySamples = add(rate.supplySamples, add(add(change.world, change.crafted), change.recycled));
    rate.demandSamples = add(rate.demandSamples, add(change.consumed, change.destroyed));
  }
  for (const key of Object.keys(next.hours)) if (Number(key) < hour - 168) delete next.hours[key];
  return { state: next, changed: true,
    consumed: [...changes].filter(([, row]) => row.consumed > 0).map(([id, row]) => ({ id, qty: row.consumed })) };
}

function tick(raw, smoothingHours, now = Date.now()) {
  const next = { ...raw, rates: { ...raw.rates } };
  for (const [id, old] of Object.entries(raw.rates)) {
    const elapsed = Math.max(0, now - old.sampledAt) / HOUR;
    if (elapsed < 1 / 60) continue;
    const alpha = 1 - Math.exp(-elapsed / smoothingHours);
    next.rates[id] = { supply: old.supply * (1 - alpha) + old.supplySamples / elapsed * alpha,
      demand: old.demand * (1 - alpha) + old.demandSamples / elapsed * alpha,
      supplySamples: 0, demandSamples: 0, sampledAt: now };
  }
  return next;
}

function naturalInput(item = {}) {
  return item.id === 'trophy' || item.category === 'materials' && item.materialKind !== 'refined' && item.materialKind !== 'cooked'
    || item.materialKind === 'trophy';
}

module.exports = { normalize, record, tick, netConsumed, naturalInput };
