'use strict';

// Model decision metadata only. The caller supplies actual native quotes and
// committed results, and remains responsible for native operation validation,
// current wallet/allowance gates and transaction boundaries. No financial or
// physical reservation, custody, item/cash grant or profitability formula lives
// here. One active intent, one last outcome and scalar replay heads stay bounded.
const crypto = require('node:crypto');
const VERSION = 1, MAX_PENDING_MS = 3600000;
const clone = value => structuredClone(value);
function whole(value, label, min = 0) {
  if (!Number.isSafeInteger(value) || value < min) throw new TypeError(`Invalid intent ${label}`);
  return value;
}
function add(a, b) { return whole(whole(a, 'sum') + whole(b, 'sum'), 'sum'); }
function identifier(value, label) {
  if (typeof value !== 'string' || !value || value.length > 180 || /[\x00-\x1f]/.test(value))
    throw new TypeError(`Invalid intent ${label}`);
  return value;
}
function object(value, label) {
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new TypeError(`Invalid intent ${label}`);
  return value;
}
function digest(value) { return crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex'); }
function access(input) {
  object(input, 'access');
  if (typeof input.stationAllowed !== 'boolean' || typeof input.professionAllowed !== 'boolean')
    throw new TypeError('Intent access requires explicit station and profession decisions');
  return { stationAllowed: input.stationAllowed, professionAllowed: input.professionAllowed };
}
function bid(input) {
  object(input, 'backed bid');
  if (!['procurement', 'auction-buy'].includes(input.kind)) throw new TypeError('Unknown intent bid kind');
  const result = { kind: input.kind, id: identifier(input.id, 'bid id'), itemId: identifier(input.itemId, 'bid SKU'),
    coveredQty: whole(input.coveredQty, 'covered quantity', 1), unitPrice: whole(input.unitPrice, 'bid price', 1),
    expiresAt: input.expiresAt == null ? null : whole(input.expiresAt, 'bid expiry', 1) };
  if (BigInt(result.coveredQty) * BigInt(result.unitPrice) > BigInt(Number.MAX_SAFE_INTEGER))
    throw new TypeError('Unsafe intent bid value');
  return result;
}
function pending(input, now) {
  if (input == null) return null;
  object(input, 'pending action');
  const finishAt = whole(input.finishAt, 'pending finish', 1);
  if (finishAt > now + MAX_PENDING_MS) throw new TypeError('Pending action exceeds finite hourly adapter budget');
  return { id: identifier(input.id, 'pending id'), finishAt };
}
function validateIntent(row) {
  object(row, 'saved target'); identifier(row.id, 'saved id'); whole(row.sequence, 'saved sequence', 1);
  identifier(row.itemId, 'saved SKU'); whole(row.qty, 'saved target quantity', 1);
  whole(row.deliveredQty, 'saved delivered'); whole(row.spent, 'saved actual spent'); whole(row.proceeds, 'saved proceeds');
  whole(row.maxOwnCash, 'saved own cash cap'); whole(row.createdAt, 'saved start'); whole(row.checkedAt, 'saved check');
  whole(row.deadline, 'saved deadline', 1); whole(row.missingBidGraceMs, 'saved grace');
  if (row.deadline <= row.createdAt || row.checkedAt < row.createdAt || row.missingBidGraceMs > MAX_PENDING_MS)
    throw new TypeError('Invalid saved intent clock');
  if (!['working', 'blocked', 'cancelling', 'completed', 'cancelled'].includes(row.status))
    throw new TypeError('Invalid saved intent status');
  const quoted = bid(row.bid);
  if (quoted.itemId !== row.itemId || quoted.coveredQty < row.qty) throw new TypeError('Invalid saved intent quote');
  if (typeof row.selectionHash !== 'string' || !/^[a-f0-9]{64}$/.test(row.selectionHash))
    throw new TypeError('Invalid saved intent decision hash');
  if (row.pending) pending(row.pending, row.checkedAt);
  if (row.missingSince != null) whole(row.missingSince, 'saved missing time');
  if (row.cancelRequested) {
    identifier(row.cancelRequested.reason, 'saved cancel reason'); whole(row.cancelRequested.at, 'saved cancel time');
  }
  if (['completed', 'cancelled'].includes(row.status)) whole(row.closedAt, 'saved closure');
}
function createState(ownerId, saved = null) {
  identifier(ownerId, 'owner id');
  if (saved == null) return { version: VERSION, ownerId, sequence: 0, revision: 0, active: null, lastClosed: null,
    observationHead: { sequence: 0, id: null, digest: null },
    metrics: { started: 0, completed: 0, cancelled: 0, deliveredQty: 0, spent: 0, proceeds: 0 } };
  object(saved, 'saved state');
  if (saved.version !== VERSION || saved.ownerId !== ownerId) throw new TypeError('Incompatible intent state/owner');
  whole(saved.sequence, 'saved selection head'); whole(saved.revision, 'saved revision');
  object(saved.observationHead, 'saved observation head'); whole(saved.observationHead.sequence, 'saved observation sequence');
  if (saved.observationHead.sequence) {
    identifier(saved.observationHead.id, 'saved observation id');
    if (!/^[a-f0-9]{64}$/.test(saved.observationHead.digest)) throw new TypeError('Invalid saved observation digest');
  } else if (saved.observationHead.id !== null || saved.observationHead.digest !== null)
    throw new TypeError('Invalid empty saved observation head');
  object(saved.metrics, 'saved metrics');
  for (const key of ['started', 'completed', 'cancelled', 'deliveredQty', 'spent', 'proceeds']) whole(saved.metrics[key], 'saved metric');
  if (saved.metrics.started !== saved.sequence || saved.metrics.completed + saved.metrics.cancelled > saved.metrics.started)
    throw new TypeError('Invalid saved intent outcome counters');
  if (saved.metrics.completed + saved.metrics.cancelled !== saved.metrics.started - (saved.active ? 1 : 0))
    throw new TypeError('Saved intent lost an active/closed outcome');
  if (saved.active) {
    validateIntent(saved.active);
    if (saved.active.sequence !== saved.sequence || saved.active.deliveredQty >= saved.active.qty
      || ['completed', 'cancelled'].includes(saved.active.status))
      throw new TypeError('Invalid active intent head');
  }
  if (saved.lastClosed) {
    validateIntent(saved.lastClosed);
    if (saved.lastClosed.sequence > saved.sequence || !['completed', 'cancelled'].includes(saved.lastClosed.status))
      throw new TypeError('Invalid closed intent head');
  }
  if (!saved.active && saved.sequence > 0 && saved.lastClosed?.sequence !== saved.sequence)
    throw new TypeError('Missing latest closed intent');
  return clone(saved);
}
function stateCopy(input) { return createState(input?.ownerId, input); }
function rejected(state, reason) { return { ok: false, reason, state }; }
function preview(state, ownWallet) {
  const current = stateCopy(state); whole(ownWallet, 'current own wallet');
  const row = current.active || current.lastClosed;
  return { intentId: row?.id || null, status: row?.status || 'idle', reason: row?.reason || null,
    itemId: row?.itemId || null, targetQty: row?.qty || 0,
    remainingQty: Math.max(0, (row?.qty || 0) - (row?.deliveredQty || 0)),
    spendAllowance: current.active ? Math.min(ownWallet, Math.max(0, row.maxOwnCash - row.spent)) : 0,
    observedSpent: row?.spent || 0, maxOwnCash: row?.maxOwnCash || 0,
    budgetExceeded: !!row && row.spent > row.maxOwnCash,
    // This is a decision preview, never a debit, escrow or production proof.
    scope: 'model-intent-metadata' };
}
function begin(state, input = {}) {
  const next = stateCopy(state), now = whole(input.now, 'start time');
  const id = identifier(input.id, 'target id'), sequence = whole(input.sequence, 'selection sequence', 1);
  const quoted = bid(input.backedBid), itemId = identifier(input.itemId, 'target SKU');
  const qty = whole(input.qty, 'target quantity', 1), ownWallet = whole(input.ownWallet, 'opening own wallet');
  const maxOwnCash = whole(input.maxOwnCash, 'own cash cap'), deadline = whole(input.deadline, 'deadline', 1);
  const grace = whole(input.missingBidGraceMs ?? 0, 'missing bid grace');
  const declaredAccess = access(input.access);
  const selectionHash = digest([id, sequence, itemId, qty, quoted, maxOwnCash, deadline, grace]);
  if (sequence === next.sequence) {
    const previous = next.active || next.lastClosed;
    if (previous?.id === id && previous.selectionHash === selectionHash) return { ok: true, replay: true, state, intent: clone(previous) };
    return rejected(state, 'intent-replay-conflict');
  }
  if (sequence < next.sequence) return rejected(state, 'stale-selection');
  if (next.active) return rejected(state, 'active-intent');
  if (sequence !== next.sequence + 1) return rejected(state, 'selection-sequence-gap');
  if (pending(input.pending, now)) return rejected(state, 'pending-action-active');
  if (itemId !== quoted.itemId || qty > quoted.coveredQty) return rejected(state, 'insufficient-bid-backing');
  if (deadline <= now || quoted.expiresAt != null && quoted.expiresAt <= now) return rejected(state, 'expired-bid-or-deadline');
  if (grace > MAX_PENDING_MS) throw new TypeError('Missing-bid grace exceeds finite hourly adapter budget');
  if (maxOwnCash > ownWallet) return rejected(state, 'own-cash-cap-unfunded');
  if (!declaredAccess.stationAllowed) return rejected(state, 'station-tier-locked');
  if (!declaredAccess.professionAllowed) return rejected(state, 'profession-tier-locked');
  next.sequence = sequence; next.revision = add(next.revision, 1); next.metrics.started = add(next.metrics.started, 1);
  next.active = { id, sequence, itemId, qty, bid: quoted, maxOwnCash, deadline, missingBidGraceMs: grace,
    createdAt: now, checkedAt: now, spent: 0, proceeds: 0, deliveredQty: 0,
    status: 'working', reason: null, missingSince: null, cancelRequested: null, pending: null, selectionHash };
  return { ok: true, state: next, intent: clone(next.active) };
}
function close(next, status, reason, now) {
  const row = next.active; row.status = status; row.reason = reason; row.closedAt = now;
  row.pending = null; row.checkedAt = Math.max(row.checkedAt, now);
  next.lastClosed = row; next.active = null;
  next.metrics[status] = add(next.metrics[status], 1);
}
function reconcile(state, input = {}) {
  const next = stateCopy(state), now = whole(input.now, 'check time'), ownWallet = whole(input.ownWallet, 'current own wallet');
  const requiredSpend = whole(input.requiredSpend ?? 0, 'next quoted spend');
  const declaredAccess = access(input.access), currentBid = input.backedBid == null ? null : bid(input.backedBid);
  const child = pending(input.pending, now), row = next.active;
  if (!row) return { ok: true, state, view: preview(state, ownWallet) };
  if (now < row.checkedAt) return rejected(state, 'clock-rewind');
  if (row.pending && child && row.pending.id === child.id && row.pending.finishAt !== child.finishAt)
    return rejected(state, 'pending-clock-changed');
  row.checkedAt = now;
  if (row.cancelRequested) {
    // Freeze the finite pending completion when cancellation was requested.
    // Replacing it with a different child cannot extend a cancelled goal.
    if (row.pending && child && row.pending.id !== child.id) return rejected(state, 'pending-replacement-during-cancel');
    if (!row.pending || !child || now >= row.pending.finishAt) close(next, 'cancelled', row.cancelRequested.reason, now);
  } else {
    if (row.pending && child && row.pending.id !== child.id && row.pending.finishAt > now)
      return rejected(state, 'pending-action-replaced');
    let backingReason = null;
    if (!currentBid) backingReason = 'bid-unavailable';
    else if (currentBid.kind !== row.bid.kind || currentBid.id !== row.bid.id || currentBid.itemId !== row.itemId)
      backingReason = 'bid-replaced';
    else if (currentBid.unitPrice !== row.bid.unitPrice) backingReason = 'bid-price-changed';
    else if (currentBid.expiresAt != null && currentBid.expiresAt <= now) backingReason = 'bid-expired';
    else if (currentBid.coveredQty < row.qty - row.deliveredQty) backingReason = 'bid-coverage-reduced';
    if (backingReason) row.missingSince ??= now; else row.missingSince = null;
    const expired = now >= row.deadline || row.bid.expiresAt != null && now >= row.bid.expiresAt;
    const cancelReason = expired ? 'deadline-or-bid-expired'
      : backingReason && now - row.missingSince >= row.missingBidGraceMs ? backingReason : null;
    if (cancelReason) {
      row.cancelRequested = { reason: cancelReason, at: now };
      row.pending = child;
      if (child && child.finishAt > now) { row.status = 'cancelling'; row.reason = cancelReason; }
      else close(next, 'cancelled', cancelReason, now);
    } else {
      row.pending = child;
      const allowance = Math.min(ownWallet, Math.max(0, row.maxOwnCash - row.spent));
      row.reason = backingReason || (!declaredAccess.stationAllowed ? 'station-tier-locked'
        : !declaredAccess.professionAllowed ? 'profession-tier-locked'
          : requiredSpend > allowance ? ownWallet < requiredSpend ? 'own-cash-unavailable' : 'own-budget-exhausted' : null);
      row.status = row.reason ? 'blocked' : 'working';
    }
  }
  next.revision = add(next.revision, 1);
  return { ok: true, state: next, view: preview(next, ownWallet) };
}
function observe(state, input = {}) {
  const next = stateCopy(state), id = identifier(input.id, 'native result id');
  const sequence = whole(input.sequence, 'observation sequence', 1), now = whole(input.now, 'observation time');
  const intentId = identifier(input.intentId, 'observed target id');
  if (!['cost', 'delivery'].includes(input.kind)) return rejected(state, 'not-a-cost-or-delivery');
  if (input.applied !== true) return rejected(state, 'native-operation-not-applied');
  const marks = input.kind === 'cost' ? whole(input.marks, 'actual cost') : whole(input.costMarks ?? 0, 'actual delivery cost');
  const acceptedQty = input.kind === 'delivery' ? whole(input.qty, 'actual accepted quantity', 1) : 0;
  const proceeds = input.kind === 'delivery' ? whole(input.proceeds, 'actual net proceeds') : 0;
  const itemId = input.kind === 'delivery' ? identifier(input.itemId, 'accepted SKU') : null;
  const bidId = input.kind === 'delivery' ? identifier(input.bidId, 'accepted bid id') : null;
  const eventHash = digest([id, sequence, now, intentId, input.kind, marks, acceptedQty, proceeds, itemId, bidId]);
  const head = next.observationHead;
  if (sequence === head.sequence) return head.id === id && head.digest === eventHash
    ? { ok: true, replay: true, state } : rejected(state, 'observation-replay-conflict');
  if (sequence < head.sequence) return rejected(state, 'stale-observation');
  if (head.id === id) return rejected(state, 'native-result-id-reused');
  const row = next.active;
  if (!row || row.id !== intentId) return rejected(state, 'foreign-or-closed-intent');
  if (now < row.createdAt) return rejected(state, 'observation-before-intent');
  if (input.kind === 'delivery' && (itemId !== row.itemId || bidId !== row.bid.id)) return rejected(state, 'delivery-target-mismatch');
  row.spent = add(row.spent, marks); row.proceeds = add(row.proceeds, proceeds);
  row.deliveredQty = add(row.deliveredQty, acceptedQty);
  next.metrics.spent = add(next.metrics.spent, marks); next.metrics.proceeds = add(next.metrics.proceeds, proceeds);
  next.metrics.deliveredQty = add(next.metrics.deliveredQty, acceptedQty);
  next.observationHead = { id, sequence, digest: eventHash }; next.revision = add(next.revision, 1);
  if (row.deliveredQty >= row.qty) close(next, 'completed', 'actual-delivery', now);
  return { ok: true, state: next, completed: !next.active, overdelivery: Math.max(0, row.deliveredQty - row.qty) };
}
module.exports = { VERSION, MAX_PENDING_MS, createState, begin, reconcile, observe, preview };
