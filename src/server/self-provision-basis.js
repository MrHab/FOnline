'use strict';

// Evidence only. Authoritative callers supply committed inventory snapshots,
// cash debits and a durable mutation epoch. This module never owns inventory or
// money, and unknown evidence can only remove eligibility for a budget cut.
const crypto = require('node:crypto');
const MAX_GOODS = 128, MAX_LOTS = 128, MAX_RECENT_OPS = 32, MAX_SNAPSHOT_ROWS = 4096;
const whole = (value, label = 'quantity') => {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid self-provision ${label}`);
  return value;
};
const checked = value => {
  if (value < 0n || value > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError('Self-provision exceeds safe integer range');
  return Number(value);
};
const add = (a, b) => checked(BigInt(whole(a)) + BigInt(whole(b)));
const identifier = value => {
  if (typeof value !== 'string' || !value.length || value.length > 160 || /[\u0000-\u001f\u007f]/u.test(value))
    throw new TypeError('Invalid self-provision identifier');
  return value;
};
const keyOf = row => JSON.stringify([identifier(row.slot || 'bag'), identifier(row.id)]);
const setOwn = (object, key, value) => Object.defineProperty(object, key,
  { value, enumerable: true, configurable: true, writable: true });
const emptyUse = () => ({ usedQty: 0, knownQty: 0, unknownQty: 0, cashBasisMicros: 0, resources: {}, complete: true });
const digest = rows => crypto.createHash('sha256').update(JSON.stringify(rows)).digest('hex');

function snapshot(input) {
  if (!Array.isArray(input) || input.length > MAX_SNAPSHOT_ROWS) throw new Error('Self-provision snapshot exceeds bound');
  const map = new Map();
  for (const row of input) {
    const key = keyOf(row), qty = whole(row.qty);
    if (qty) map.set(key, { id: row.id, slot: row.slot || 'bag', qty: add(map.get(key)?.qty || 0, qty) });
  }
  const rows = [...map].sort(([a], [b]) => a < b ? -1 : a > b ? 1 : 0).map(([, row]) => row);
  return { map, rows, hash: digest(rows) };
}

function create(ownerKey, epoch, inventory) {
  return { version: 1, ownerKey: identifier(ownerKey), epoch: whole(epoch, 'epoch'), snapshotHash: inventory.hash,
    goods: {}, recentOps: [], recentEvents: [], eventHead: 0, consumedEpoch: epoch,
    pending: emptyUse() };
}

function normalizeState(raw) {
  if (!raw || raw.version !== 1) throw new Error('Unsupported self-provision state');
  const state = structuredClone(raw);
  identifier(state.ownerKey); whole(state.epoch, 'epoch'); whole(state.eventHead, 'event head');
  whole(state.consumedEpoch, 'consumed epoch');
  if (state.consumedEpoch > state.epoch || !/^[a-f0-9]{64}$/u.test(state.snapshotHash)) throw new Error('Invalid self-provision head');
  if (!state.goods || Array.isArray(state.goods) || Object.keys(state.goods).length > MAX_GOODS
    || !Array.isArray(state.recentOps) || state.recentOps.length > MAX_RECENT_OPS
    || !Array.isArray(state.recentEvents) || state.recentEvents.length > MAX_RECENT_OPS)
    throw new Error('Self-provision state exceeds bound');
  state.recentOps.forEach(identifier); state.recentEvents.forEach(identifier);
  let count = 0;
  for (const [key, row] of Object.entries(state.goods)) {
    if (keyOf(row) !== key || !Array.isArray(row.lots) || !whole(row.qty) || !row.lots.length)
      throw new Error('Invalid self-provision goods');
    let qty = 0, knownSeen = false;
    for (const lot of row.lots) {
      if (!whole(lot.qty)) throw new Error('Invalid self-provision lot');
      if (lot.cashBasisMicros !== null) { whole(lot.cashBasisMicros, 'cash basis'); knownSeen = true; }
      else if (knownSeen) throw new Error('Unknown self-provision lots must precede known lots');
      qty = add(qty, lot.qty); count++;
    }
    if (qty !== row.qty) throw new Error('Self-provision lot quantity mismatch');
  }
  if (count > MAX_LOTS) throw new Error('Self-provision lots exceed bound');
  validateUse(state.pending);
  return state;
}

function validateUse(use) {
  for (const field of ['usedQty', 'knownQty', 'unknownQty', 'cashBasisMicros']) whole(use[field], field);
  if (use.usedQty !== add(use.knownQty, use.unknownQty) || typeof use.complete !== 'boolean'
    || !use.resources || Array.isArray(use.resources) || Object.keys(use.resources).length > MAX_GOODS)
    throw new Error('Invalid self-provision use');
  const totals = { usedQty: 0, knownQty: 0, unknownQty: 0, cashBasisMicros: 0 };
  for (const [sku, row] of Object.entries(use.resources)) {
    identifier(sku);
    for (const field of Object.keys(totals)) totals[field] = add(totals[field], whole(row[field]));
    if (row.usedQty !== add(row.knownQty, row.unknownQty)) throw new Error('Invalid self-provision resource use');
  }
  // A resource overflow preserves aggregate costs but disables proof admission.
  for (const field of Object.keys(totals)) if ((use.complete && totals[field] !== use[field]) || totals[field] > use[field])
    throw new Error('Self-provision use totals differ');
  if (!use.knownQty && use.cashBasisMicros) throw new Error('Unknown goods cannot carry self-provision basis');
}

function remember(rows, key) {
  rows.push(identifier(key));
  if (rows.length > MAX_RECENT_OPS) rows.shift();
}
function unknown(row) { return { ...row, lots: [{ qty: row.qty, cashBasisMicros: null }] }; }
function getGoods(state, inventory, key) {
  const row = inventory.map.get(key);
  if (!row) return { qty: 0, lots: [] };
  const existing = state.goods[key];
  if (existing?.qty !== row.qty) return unknown(row);
  return existing;
}
function putGoods(state, key, row) {
  if (!row.qty || !row.lots.some(lot => lot.cashBasisMicros !== null)) { delete state.goods[key]; return; }
  let unknownQty = 0; const known = [];
  for (const lot of row.lots) if (lot.qty) {
    if (lot.cashBasisMicros === null) unknownQty = add(unknownQty, lot.qty);
    else known.push(lot);
  }
  row.lots = [...(unknownQty ? [{ qty: unknownQty, cashBasisMicros: null }] : []), ...known];
  state.goods[key] = row;
  const lots = Object.values(state.goods).reduce((n, value) => n + value.lots.length, 0);
  // Capacity never merges distinct FIFO costs or discards physical quantity.
  // Only this custody/SKU loses its proof; the snapshot still binds all goods.
  if (Object.keys(state.goods).length > MAX_GOODS || lots > MAX_LOTS) delete state.goods[key];
}
function take(state, inventory, row) {
  const key = keyOf(row), qty = whole(row.qty), current = getGoods(state, inventory, key);
  if (qty > current.qty) throw new Error('Self-provision use exceeds actual custody');
  const moved = []; let left = qty;
  for (const lot of current.lots) if (left) {
    const n = Math.min(left, lot.qty);
    const cost = lot.cashBasisMicros === null ? null
      : checked(BigInt(lot.cashBasisMicros) * BigInt(n) / BigInt(lot.qty));
    moved.push({ qty: n, cashBasisMicros: cost });
    lot.qty -= n; if (cost !== null) lot.cashBasisMicros -= cost; left -= n;
  }
  if (left) throw new Error('Self-provision lot coverage differs');
  current.qty -= qty; current.lots = current.lots.filter(lot => lot.qty);
  putGoods(state, key, current);
  // Update the local before view so repeated rows consume the same stock once.
  if (current.qty) inventory.map.set(key, { id: row.id, slot: row.slot || 'bag', qty: current.qty });
  else inventory.map.delete(key);
  return moved;
}
function receive(state, inventory, row, lots) {
  const key = keyOf(row), current = getGoods(state, inventory, key);
  const base = inventory.map.get(key) || { id: row.id, slot: row.slot || 'bag', qty: 0 };
  const qty = lots.reduce((n, lot) => add(n, whole(lot.qty)), 0);
  current.id = base.id; current.slot = base.slot; current.qty = add(current.qty, qty);
  current.lots.push(...lots); putGoods(state, key, current);
  inventory.map.set(key, { ...base, qty: current.qty });
}
function addUse(target, row, lots) {
  const part = { usedQty: whole(row.qty), knownQty: 0, unknownQty: 0, cashBasisMicros: 0 };
  for (const lot of lots) if (lot.cashBasisMicros === null) part.unknownQty = add(part.unknownQty, lot.qty);
  else { part.knownQty = add(part.knownQty, lot.qty); part.cashBasisMicros = add(part.cashBasisMicros, lot.cashBasisMicros); }
  for (const field of Object.keys(part)) target[field] = add(target[field], part[field]);
  if (Object.hasOwn(target.resources, row.id) || Object.keys(target.resources).length < MAX_GOODS) {
    const previous = Object.hasOwn(target.resources, row.id) ? target.resources[row.id]
      : { usedQty: 0, knownQty: 0, unknownQty: 0, cashBasisMicros: 0 };
    setOwn(target.resources, row.id, Object.fromEntries(Object.keys(part).map(field => [field, add(previous[field], part[field])])));
  } else target.complete = false;
}
function mergeUse(target, use) {
  for (const field of ['usedQty', 'knownQty', 'unknownQty', 'cashBasisMicros']) target[field] = add(target[field], use[field]);
  for (const [sku, row] of Object.entries(use.resources)) {
    if (!Object.hasOwn(target.resources, sku) && Object.keys(target.resources).length >= MAX_GOODS) { target.complete = false; continue; }
    const old = Object.hasOwn(target.resources, sku) ? target.resources[sku] : { usedQty: 0, knownQty: 0, unknownQty: 0, cashBasisMicros: 0 };
    setOwn(target.resources, sku, Object.fromEntries(Object.keys(row).map(field => [field, add(old[field], row[field])])));
  }
  target.complete = target.complete && use.complete;
}

function rows(input, label) {
  if (!Array.isArray(input) || input.length > MAX_GOODS) throw new Error(`Self-provision ${label} exceeds bound`);
  return input.map(row => { keyOf(row); if (!whole(row.qty)) throw new Error('Self-provision quantity must be positive'); return row; });
}
function exactDelta(before, after, removed, added) {
  const expected = new Map([...before.map].map(([key, row]) => [key, row.qty]));
  for (const row of removed) {
    const key = keyOf(row), qty = whole(row.qty), n = expected.get(key) || 0;
    if (qty > n) return false;
    expected.set(key, n - qty);
  }
  for (const row of added) { const key = keyOf(row); expected.set(key, add(expected.get(key) || 0, whole(row.qty))); }
  for (const [key, qty] of expected) if (qty !== (after.map.get(key)?.qty || 0)) return false;
  return [...after.map].every(([key, row]) => row.qty === (expected.get(key) || 0));
}
function downgradeTouched(state, before, after, touched = []) {
  const keys = new Set(rows(touched.map(row => ({ ...row, qty: 1 })), 'touched goods').map(keyOf));
  for (const [key, row] of before.map) if (row.qty !== (after.map.get(key)?.qty || 0)) keys.add(key);
  for (const [key, row] of after.map) if (row.qty !== (before.map.get(key)?.qty || 0)) keys.add(key);
  for (const key of keys) delete state.goods[key];
}

/** One committed inventory transition. Cost fields are actual integer cash micros. */
function transition(raw, input) {
  const ownerKey = identifier(input.ownerKey), operationId = identifier(input.operationId);
  const beforeEpoch = whole(input.beforeEpoch, 'before epoch'), afterEpoch = whole(input.afterEpoch, 'after epoch');
  if (afterEpoch <= beforeEpoch) throw new Error('Self-provision mutation epoch must advance');
  const before = snapshot(input.before), after = snapshot(input.after), action = input.action || { kind: 'unknown' };
  let state, fault = null;
  try { state = raw == null ? create(ownerKey, beforeEpoch, before) : normalizeState(raw); }
  catch { state = create(ownerKey, beforeEpoch, before); fault = 'state-invalid'; state.pending.complete = false; }
  if (state.ownerKey !== ownerKey) { state = create(ownerKey, beforeEpoch, before); fault = 'owner-mismatch'; state.pending.complete = false; }
  if (afterEpoch <= state.epoch) return { state: raw || state, use: null, trusted: false, reason: 'stale-epoch' };
  if (state.recentOps.includes(operationId)) {
    state.goods = {}; state.pending = emptyUse(); state.pending.complete = false; state.epoch = afterEpoch; state.snapshotHash = after.hash;
    return { state, use: null, trusted: false, reason: 'operation-reused' };
  }
  if (state.epoch !== beforeEpoch || afterEpoch !== add(beforeEpoch, 1) || state.snapshotHash !== before.hash) {
    state.goods = {}; state.pending = emptyUse(); state.pending.complete = false; fault ||= 'inventory-discontinuity';
  }
  let removed = [], added = [], use = null;
  switch (action.kind) {
    case 'gather': case 'purchase': added = rows(action.outputs, 'outputs'); break;
    case 'craft': removed = rows(action.inputs, 'inputs'); added = rows([action.output], 'outputs'); whole(action.cashFeeMicros, 'craft fee'); break;
    case 'transfer': {
      const moves = action.moves || [action];
      if (!Array.isArray(moves) || moves.length > MAX_GOODS) throw new Error('Self-provision transfer exceeds bound');
      for (const move of moves) {
        identifier(move.fromSlot); identifier(move.toSlot);
        if (move.fromSlot === move.toSlot) throw new Error('Self-provision transfer requires distinct custody');
      }
      removed = rows(moves.map(move => ({ id: move.id, slot: move.fromSlot, qty: move.qty })), 'transfer');
      added = rows(moves.map(move => ({ id: move.id, slot: move.toSlot, qty: move.qty })), 'transfer'); break;
    }
    case 'use': removed = rows(action.items, 'use'); break;
    case 'unknown': break;
    default: throw new Error('Unknown self-provision action');
  }
  if (action.kind === 'purchase') {
    const total = added.reduce((n, row) => add(n, whole(row.totalCostMicros, 'purchase cost')), 0);
    if (total !== whole(action.cashCostMicros, 'purchase debit')) throw new Error('Self-provision costs differ from actual debit');
  }
  const trusted = action.kind !== 'unknown' && exactDelta(before, after, removed, added);
  if (!trusted) {
    downgradeTouched(state, before, after, [...(action.touched || []), ...removed, ...added]);
    if (action.kind === 'use') {
      use = emptyUse();
      for (const row of removed) addUse(use, row, [{ qty: row.qty, cashBasisMicros: null }]);
      use.complete = false; mergeUse(state.pending, use);
    }
  } else {
    const local = { map: new Map([...before.map].map(([key, row]) => [key, { ...row }])) };
    if (action.kind === 'gather' || action.kind === 'purchase') {
      for (const row of added) receive(state, local, row, [{ qty: row.qty,
        cashBasisMicros: action.kind === 'gather' ? 0 : row.totalCostMicros }]);
    } else if (action.kind === 'craft') {
      const inputs = removed.flatMap(row => take(state, local, row));
      const known = inputs.every(lot => lot.cashBasisMicros !== null);
      const cost = known ? inputs.reduce((n, lot) => add(n, lot.cashBasisMicros), action.cashFeeMicros) : null;
      receive(state, local, added[0], [{ qty: added[0].qty, cashBasisMicros: cost }]);
    } else if (action.kind === 'transfer') {
      const moved = removed.map(row => take(state, local, row));
      added.forEach((row, index) => receive(state, local, row, moved[index]));
    }
    else {
      use = emptyUse();
      for (const row of removed) addUse(use, row, take(state, local, row));
      mergeUse(state.pending, use);
    }
  }
  state.epoch = afterEpoch; state.snapshotHash = after.hash; remember(state.recentOps, operationId);
  return { state, use, trusted, reason: fault || (trusted ? null : action.kind === 'unknown' ? 'unknown-transition' : 'action-delta-mismatch') };
}

/** A durable monotone event head prevents old completions consuming later use. */
function consumeEpisode(raw, { ownerKey, eventId, eventHead }) {
  const state = normalizeState(raw); identifier(ownerKey); identifier(eventId); whole(eventHead, 'event head');
  if (state.ownerKey !== ownerKey) throw new Error('Self-provision episode owner mismatch');
  if (eventHead <= state.eventHead || state.recentEvents.includes(eventId)) return { state: raw, episode: null };
  const episode = { version: 1, ownerKey, eventId, eventHead, fromEpoch: state.consumedEpoch, throughEpoch: state.epoch,
    ...structuredClone(state.pending) };
  episode.complete = episode.complete && episode.unknownQty === 0 && episode.usedQty > 0;
  state.pending = emptyUse(); state.eventHead = eventHead; state.consumedEpoch = state.epoch;
  remember(state.recentEvents, eventId);
  return { state, episode };
}

module.exports = { MAX_GOODS, MAX_LOTS, MAX_RECENT_OPS, transition, consumeEpisode, normalizeState };
