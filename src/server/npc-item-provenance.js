'use strict';

// A physical NPC inventory has one owner. Corpse loot and room snapshots are
// projections of that owner, never additional stock.
function rows(input = []) {
  const totals = new Map();
  for (const row of Array.isArray(input) ? input : []) {
    const id = String(row?.id || row?.itemId || '');
    const qty = Number(row?.qty ?? row?.count ?? 0);
    if (!id || id === 'silver' || id === 'fists' || !Number.isSafeInteger(qty) || qty <= 0) continue;
    const next = (totals.get(id) || 0) + qty;
    if (!Number.isSafeInteger(next)) throw new RangeError(`NPC item quantity overflow: ${id}`);
    totals.set(id, next);
  }
  return [...totals].sort(([left], [right]) => left.localeCompare(right))
    .map(([id, qty]) => ({ id, qty }));
}

function positive(before = [], after = []) {
  const old = new Map(rows(before).map(row => [row.id, row.qty]));
  return rows(after).map(row => ({ id: row.id, qty: Math.max(0, row.qty - (old.get(row.id) || 0)) }))
    .filter(row => row.qty > 0);
}

function same(left = [], right = []) {
  return JSON.stringify(rows(left)) === JSON.stringify(rows(right));
}

function conversion(before = [], after = [], gearKind = () => '') {
  const destroyed = rows(before).filter(row => !!gearKind(row.id));
  const kept = rows(before).filter(row => !gearKind(row.id));
  return { destroyed, recycled: positive(kept, after) };
}

function filtered(before = [], shouldRemove = () => false) {
  return rows(before).filter(row => shouldRemove(row.id));
}

// The caller supplies the actual previous and next owner state. An unaccepted
// proof composes consecutive local changes; an accepted receipt is immutable.
function nextProof(existing, before = [], after = [], accepted = false, eventId = '', sequence = 1) {
  const previous = existing && !accepted ? rows(existing.previous) : rows(before);
  const next = rows(after);
  if (same(previous, next)) return null;
  if (!eventId || /[\u0000-\u001f\u007f]/u.test(eventId) || eventId.length > 256)
    throw new Error('NPC item proof requires a bounded event ID');
  if (!Number.isSafeInteger(sequence) || sequence <= 0)
    throw new Error('NPC item proof requires a positive sequence');
  return { version: 1, eventId, sequence, previous, next, reason: 'server_accounted' };
}

function completeProof(pending, actorId = '', walletEpoch = '') {
  if (!pending || !actorId || !walletEpoch) return null;
  return { version: 1, eventId: pending.eventId, sequence: pending.sequence, actorId, walletEpoch,
    previous: rows(pending.previous), next: rows(pending.next), reason: 'server_accounted' };
}

module.exports = { rows, positive, same, conversion, filtered, nextProof, completeProof };
