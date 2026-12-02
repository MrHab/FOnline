'use strict';

// These holds authorize spending currency already inside treasury. They are
// not another wallet, issued currency, inventory, or an additional money flow.
const MAX = Number.MAX_SAFE_INTEGER;
const identifier = value => typeof value === 'string' && /^[a-zA-Z0-9_-]{1,128}$/.test(value);
function integer(value, label, minimum = 0) {
  if (!Number.isSafeInteger(value) || value < minimum) throw new RangeError(`Invalid procurement reservation ${label}`);
  return value;
}
function cost(quantity, price) {
  integer(quantity, 'quantity'); integer(price, 'price', 1);
  const value = quantity * price;
  return integer(value, 'backing');
}
function total(node) {
  let value = 0;
  for (const row of Object.values(node?.byItem || {})) value = integer(value + cost(row.remaining, row.fullPrice), 'total backing');
  return value;
}
function normalize(raw, treasury) {
  if (raw === undefined) return undefined;
  if (!raw || raw.version !== 1 || !raw.byItem || typeof raw.byItem !== 'object' || Array.isArray(raw.byItem))
    throw new TypeError('Invalid procurement reservations state');
  const node = { version: 1, sequence: integer(raw.sequence, 'sequence'), asOf: integer(raw.asOf, 'clock'), byItem: {} };
  const identities = new Set();
  for (const [id, row] of Object.entries(raw.byItem)) {
    if (!identifier(id) || !row || !identifier(row.id) || identities.has(row.id) || row.tier !== 5)
      throw new TypeError('Invalid procurement reservation identity');
    identities.add(row.id);
    const remaining = integer(row.remaining, 'remaining', 1), initialQty = integer(row.initialQty, 'initial quantity', 1);
    const fullPrice = integer(row.fullPrice, 'price', 1), createdAt = integer(row.createdAt, 'created time');
    const expiresAt = integer(row.expiresAt, 'expiry');
    if (remaining > initialQty || expiresAt <= createdAt || !Number.isFinite(row.referencePrice)
      || row.referencePrice < 1 || row.referencePrice > MAX) throw new RangeError('Invalid procurement reservation terms');
    node.byItem[id] = { id: row.id, tier: 5, fullPrice, referencePrice: row.referencePrice,
      remaining, initialQty, createdAt, expiresAt };
  }
  if (total(node) > integer(treasury, 'treasury')) throw new RangeError('Procurement reservations exceed existing treasury');
  return node;
}
function copy(node, now = 0) {
  return node ? { ...node, byItem: { ...node.byItem } } : { version: 1, sequence: 0, asOf: now, byItem: {} };
}
function expired(node, now) {
  const next = copy(node, now); next.asOf = integer(now, 'clock');
  for (const [id, row] of Object.entries(next.byItem)) if (row.expiresAt <= now) delete next.byItem[id];
  return next;
}
function add(node, id, quantity, fullPrice, referencePrice, now, ttlMs) {
  if (!identifier(id) || node.byItem[id]) throw new Error('Procurement SKU already has reserved terms');
  cost(quantity, fullPrice); integer(quantity, 'quantity', 1); integer(now, 'created time');
  integer(ttlMs, 'lifetime', 1);
  const sequence = integer(node.sequence + 1, 'sequence'), expiresAt = integer(now + ttlMs, 'expiry');
  if (!Number.isFinite(referencePrice) || referencePrice < 1 || referencePrice > MAX)
    throw new RangeError('Invalid procurement reservation reference price');
  node.sequence = sequence;
  node.byItem[id] = { id: `t5_${sequence}`, tier: 5, fullPrice, referencePrice,
    remaining: quantity, initialQty: quantity, createdAt: now, expiresAt };
}
function consume(node, id, quantity, reservationId, now) {
  integer(quantity, 'quantity', 1); integer(now, 'clock');
  const row = node?.byItem?.[id];
  if (!row || row.id !== reservationId || row.expiresAt <= now || quantity > row.remaining)
    throw new Error('Procurement reservation expired or changed');
  const next = copy(node);
  if (quantity === row.remaining) delete next.byItem[id];
  else next.byItem[id] = { ...row, remaining: row.remaining - quantity };
  return next;
}

module.exports = { normalize, total, copy, expired, add, consume, cost };
