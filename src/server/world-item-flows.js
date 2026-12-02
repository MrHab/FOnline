'use strict';

// World warehouses contain fractional goods. Keep their cumulative gross legs
// as exact decimal strings; projecting each operation to whole items loses
// small harvests forever. These counters are not another inventory owner.
const FIELDS = Object.freeze(['opening', 'world', 'crafted', 'recycled', 'consumed', 'destroyed', 'systemConsumed']);
const MAX_WHOLE = BigInt(Number.MAX_SAFE_INTEGER);
const MAX_SCALE = 340;
const dictionary = value => value && typeof value === 'object' && !Array.isArray(value);
function identifier(value, label = 'item') {
  if (typeof value !== 'string' || !/^[a-zA-Z0-9_:-]{1,128}$/.test(value)
    || ['__proto__', 'constructor', 'prototype'].includes(value)) throw new TypeError(`Invalid world ${label}`);
  return value;
}
function parts(value) {
  if (typeof value === 'number' && (!Number.isFinite(value) || value < 0)) throw new RangeError('Invalid world goods quantity');
  if (typeof value !== 'number' && typeof value !== 'string') throw new TypeError('Invalid world goods quantity');
  const text = String(value);
  const match = /^(\d+)(?:\.(\d+))?(?:e([+-]?\d{1,3}))?$/i.exec(text);
  if (!match || text.length > 700) throw new RangeError('Invalid world goods decimal');
  const fraction = match[2] || '', exponent = Number(match[3] || 0);
  let scale = fraction.length - exponent, integer = BigInt(match[1] + fraction);
  if (scale < 0) { integer *= 10n ** BigInt(-scale); scale = 0; }
  if (scale > MAX_SCALE) throw new RangeError('World goods decimal precision exceeded');
  if (integer / 10n ** BigInt(scale) > MAX_WHOLE) throw new RangeError('World goods safe integer overflow');
  return { integer, scale };
}
function format(integer, scale) {
  if (integer < 0n) throw new RangeError('World goods counter decreased');
  if (integer / 10n ** BigInt(scale) > MAX_WHOLE) throw new RangeError('World goods safe integer overflow');
  if (integer === 0n) return '0';
  let text = integer.toString();
  if (scale) {
    text = text.padStart(scale + 1, '0');
    text = `${text.slice(0, -scale)}.${text.slice(-scale)}`.replace(/0+$/, '').replace(/\.$/, '');
  }
  return text;
}
function quantity(value) { const p = parts(value); return format(p.integer, p.scale); }
function combine(left, right, direction) {
  const a = parts(left), b = parts(right), scale = Math.max(a.scale, b.scale);
  return format(a.integer * 10n ** BigInt(scale - a.scale)
    + direction * b.integer * 10n ** BigInt(scale - b.scale), scale);
}
const add = (left, right) => combine(left, right, 1n);
const subtract = (left, right) => combine(left, right, -1n);
function floor(value) { const p = parts(value); return Number(p.integer / 10n ** BigInt(p.scale)); }
function rowOf(raw = {}) {
  if (!dictionary(raw)) throw new TypeError('Invalid world goods counter row');
  for (const key of Object.keys(raw)) if (!FIELDS.includes(key)) throw new TypeError(`Unknown world goods counter ${key}`);
  return Object.fromEntries(FIELDS.map(field => [field, quantity(raw[field] ?? '0')]));
}
function rowsOf(raw = {}) {
  if (!dictionary(raw)) throw new TypeError('Invalid world goods counters');
  const next = {};
  for (const [id, row] of Object.entries(raw)) {
    identifier(id);
    if (id === 'silver') throw new TypeError('Currency is not world goods');
    next[id] = rowOf(row);
  }
  return next;
}
function normalize(raw, { epoch = 'world-items-v1' } = {}) {
  if (raw == null) return { version: 1, epoch: identifier(epoch, 'goods epoch'), byItem: {}, bySource: {}, diagnostics: [], unresolvedItems: {} };
  if (!dictionary(raw) || raw.version !== 1) throw new TypeError('Unsupported world goods metrics version');
  identifier(raw.epoch, 'goods epoch');
  const bySource = {};
  if (!dictionary(raw.bySource || {})) throw new TypeError('Invalid world goods sources');
  for (const [source, rows] of Object.entries(raw.bySource || {})) bySource[identifier(source, 'goods source')] = rowsOf(rows);
  const unresolvedItems = {};
  for (const [id, reason] of Object.entries(raw.unresolvedItems || {})) unresolvedItems[identifier(id)] = String(reason);
  return { version: 1, epoch: raw.epoch, byItem: rowsOf(raw.byItem || {}), bySource, unresolvedItems,
    diagnostics: Array.isArray(raw.diagnostics) ? raw.diagnostics.map(row => ({ ...row })).slice(-64) : [] };
}
function record(raw, input = {}) {
  const previous = raw || normalize(null), source = identifier(input.source, 'goods source');
  const changes = new Map();
  for (const field of FIELDS) {
    if (input[field] == null) continue;
    if (!Array.isArray(input[field])) throw new TypeError('World goods legs must be rows');
    for (const row of input[field]) {
      const id = identifier(row?.id);
      if (id === 'silver') throw new TypeError('Currency is not world goods');
      const qty = quantity(row.qty);
      if (qty === '0') continue;
      const values = changes.get(id) || {};
      values[field] = add(values[field] || '0', qty); changes.set(id, values);
    }
  }
  if (!changes.size) return { state: previous, changed: false };
  const next = { ...previous, byItem: { ...previous.byItem }, bySource: { ...previous.bySource } };
  const sourceRows = next.bySource[source] = { ...(previous.bySource[source] || {}) };
  for (const [id, changesByField] of changes) {
    const total = next.byItem[id] = rowOf(previous.byItem[id] || {});
    const detail = sourceRows[id] = rowOf(previous.bySource[source]?.[id] || {});
    for (const [field, qty] of Object.entries(changesByField)) {
      total[field] = add(total[field], qty); detail[field] = add(detail[field], qty);
    }
  }
  return { state: next, changed: true };
}
function diagnostic(raw, code, details = {}) {
  const previous = raw || normalize(null);
  identifier(code, 'goods diagnostic');
  const key = JSON.stringify([code, details]);
  if (previous.diagnostics.some(row => JSON.stringify([row.code, row.details]) === key)) return previous;
  const unresolvedItems = { ...(previous.unresolvedItems || {}) };
  for (const id of details.affectedItems || []) unresolvedItems[identifier(id)] = code;
  return { ...previous, unresolvedItems, diagnostics: [...previous.diagnostics, { code, details: { ...details } }].slice(-64) };
}
function snapshot(raw) {
  if (!dictionary(raw) || raw.version !== 1) throw new TypeError('Unsupported world goods metrics version');
  return { version: 1, epoch: identifier(raw.epoch, 'goods epoch'), byItem: rowsOf(raw.byItem || {}) };
}
function deltaProjection(raw, previousHead) {
  const head = snapshot(raw);
  if (previousHead != null && (previousHead.version !== 1 || previousHead.epoch !== head.epoch))
    throw new RangeError('World goods source epoch changed');
  const before = rowsOf(previousHead?.byItem || {}), input = {}, remainder = {};
  for (const [id, row] of Object.entries(before)) for (const field of FIELDS)
    subtract(head.byItem[id]?.[field] || '0', row[field]);
  for (const [id, row] of Object.entries(head.byItem)) for (const field of FIELDS) {
    subtract(row[field], before[id]?.[field] || '0');
    const whole = floor(row[field]), delta = whole - floor(before[id]?.[field] || '0');
    if (delta) (input[field] ||= []).push({ id, qty: delta });
    const fraction = subtract(row[field], String(whole));
    if (fraction !== '0') (remainder[id] ||= {})[field] = fraction;
  }
  return { input, head, remainder };
}

// The policy-taking world operations use this instead of takeStockpile's
// presentation-oriented floor(have), which erased fractional warehouse stock.
function takePreserving(stock, requested) {
  const next = { ...stock }, taken = {};
  for (const [id, raw] of Object.entries(requested || {})) {
    const want = floor(quantity(raw)), have = quantity(stock[id] ?? 0);
    const amount = Math.min(want, floor(have));
    if (!amount) continue;
    next[id] = Number(subtract(have, String(amount))); taken[id] = amount;
  }
  Object.assign(stock, next);
  return taken;
}

module.exports = { FIELDS, normalize, record, diagnostic, snapshot, deltaProjection,
  quantity, add, subtract, floor, takePreserving };
