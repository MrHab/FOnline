'use strict';

const npcItems = require('./npc-item-provenance');
const { randomUUID, createHash } = require('node:crypto');
const { isDeepStrictEqual } = require('node:util');
const MAX_EVIDENCE_ENTRIES = 1024;
const MAX_EVIDENCE_BYTES = 4 * 1024 * 1024;
const persistedEvidence = new WeakSet();
const object = value => value && typeof value === 'object' && !Array.isArray(value);
const own = (value, key) => Object.prototype.hasOwnProperty.call(value || {}, key);

function source(enemy, inventory, loot) {
  if (enemy?.dead && enemy?.corpseLootPrepared) return loot;
  return inventory;
}

function quantityMap(rows) {
  return new Map(npcItems.rows(rows).map(row => [row.id, row.qty]));
}

function silver(rows) {
  let total = 0;
  for (const row of rows) if ((row?.id || row?.itemId) === 'silver') {
    const qty = Number(row.qty ?? row.count ?? 0);
    if (!Number.isSafeInteger(qty) || qty < 0 || !Number.isSafeInteger(total + qty)) return null;
    total += qty;
  }
  return total;
}

function pending(enemy) {
  const marker = enemy?.legacyNaturalRetirement;
  return marker?.version === 1 && marker.source === 'legacy_natural_strip'
    && marker.pendingProof === true;
}

function evidenceEntry(state, sourceId) {
  return state?.version === 1 && object(state.entries) && own(state.entries, sourceId)
    ? state.entries[sourceId] : null;
}

function recordEvidence(raw, enemy, marker, inventory, loot, now = Date.now()) {
  const state = raw ?? { version: 1, entries: {} };
  if (state.version !== 1 || !object(state.entries)) return state;
  const actorId = String(enemy.worldBattleActorId || enemy.actorId || '');
  const entry = { version: 1, status: 'pending', observedAt: now, actorId,
    walletEpoch: enemy.monetaryWalletEpoch, sourceId: marker.sourceId,
    marker: structuredClone(marker), inventory: structuredClone(inventory), loot: structuredClone(loot) };
  const previous = evidenceEntry(state, marker.sourceId);
  if (previous) {
    const observed = value => ({ actorId: value.actorId, walletEpoch: value.walletEpoch,
      sourceId: value.sourceId, marker: value.marker, inventory: value.inventory, loot: value.loot });
    if (isDeepStrictEqual(observed(previous), observed(entry))) return state;
    return state.conflict === true ? state : { ...state, conflict: true };
  }
  const entries = { ...state.entries };
  if (Object.keys(entries).length >= MAX_EVIDENCE_ENTRIES) {
    const resolved = Object.values(entries).filter(row => row.status === 'resolved')
      .sort((a, b) => a.observedAt - b.observedAt || a.sourceId.localeCompare(b.sourceId));
    if (resolved.length) delete entries[resolved[0].sourceId];
  }
  Object.defineProperty(entries, marker.sourceId, { value: entry, enumerable: true, configurable: true, writable: true });
  const next = { ...state, entries };
  // A pending entry reserves room for its later timestamp and SHA-256 proof.
  const resolutionBytes = Object.values(entries).filter(row => row.status !== 'resolved').length * 128;
  if (Object.keys(entries).length > MAX_EVIDENCE_ENTRIES
    || Buffer.byteLength(JSON.stringify(next), 'utf8') + resolutionBytes > MAX_EVIDENCE_BYTES)
    return state.overflow === true ? state : { ...state, overflow: true };
  return next;
}

function resolveEvidence(state, actorId, epoch, sourceId, receipt, now = Date.now()) {
  const entry = evidenceEntry(state, sourceId);
  if (!entry || entry.status === 'resolved') return state;
  if (entry.actorId !== actorId || entry.walletEpoch !== epoch)
    return state.conflict === true ? state : { ...state, conflict: true };
  return { ...state, entries: { ...state.entries,
    [sourceId]: { ...entry, status: 'resolved', resolvedAt: now,
      receiptDigest: createHash('sha256').update(JSON.stringify(receipt)).digest('hex') } } };
}

function evidenceNeedsPersistence(state) { return object(state) && !persistedEvidence.has(state); }
function acknowledgeEvidence(state) { if (object(state)) persistedEvidence.add(state); }

function capture(enemy, oldInventory, oldLoot, newInventory, newLoot, options = {}) {
  const oldSource = source(enemy, oldInventory, oldLoot);
  const newSource = source(enemy, newInventory, newLoot);
  const old = quantityMap(oldSource), next = quantityMap(newSource);
  const removed = [...old].map(([id, qty]) => ({ id, qty: Math.max(0, qty - (next.get(id) || 0)) }))
    .filter(row => row.qty > 0);
  const missing = (before, after) => {
    const kept = new Set(after.map(row => String(row?.id || row?.itemId || '')));
    const reduced = new Set(npcItems.positive(after, before).map(row => row.id));
    return before.filter(row => {
      const id = String(row?.id || row?.itemId || '');
      return id && (!kept.has(id) || reduced.has(id));
    });
  };
  const rawRemoved = [...missing(oldInventory, newInventory), ...missing(oldLoot, newLoot)]
    .map(row => structuredClone(row));
  if (!removed.length && !rawRemoved.length) return enemy?.legacyNaturalRetirement || null;
  const prior = enemy?.legacyNaturalRetirement || {};
  if (prior.goods?.length && removed.length
    && npcItems.same(prior.previous || [], oldSource)
    && npcItems.same(prior.remaining || [], newSource)) return prior;
  if (prior.goods?.length && removed.length)
    throw new Error('A second natural creature retirement needs its first receipt');
  const goods = quantityMap(prior.goods || []);
  for (const row of removed) goods.set(row.id, Math.max(goods.get(row.id) || 0, row.qty));
  const raw = Array.isArray(prior.rawRemoved) ? prior.rawRemoved.map(row => structuredClone(row)) : [];
  const seen = new Set(raw.map(row => JSON.stringify(row)));
  for (const row of rawRemoved) {
    const key = JSON.stringify(row);
    if (!seen.has(key)) { raw.push(row); seen.add(key); }
  }
  return { version: 1, source: options.source || 'legacy_natural_strip',
    sourceId: prior.sourceId || options.sourceId || (options.source === 'historical_natural_snapshot' ? '' : `natural-strip:${randomUUID()}`),
    silver: Object.hasOwn(prior, 'silver') ? prior.silver : silver(oldInventory),
    previous: prior.previous || npcItems.rows(oldSource), remaining: npcItems.rows(newSource),
    goods: [...goods].sort(([a], [b]) => a.localeCompare(b)).map(([id, qty]) => ({ id, qty })),
    rawRemoved: raw,
    ...(prior.pendingProof === true ? { pendingProof: true } : {}),
    itemRuntimeRecords: prior.itemRuntimeRecords || structuredClone(enemy?.itemRuntimeRecords || {}) };
}

module.exports = { capture, pending, evidenceEntry, recordEvidence, resolveEvidence,
  evidenceNeedsPersistence, acknowledgeEvidence };
