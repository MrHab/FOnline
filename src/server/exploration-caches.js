'use strict';

const { createHash } = require('node:crypto');

const VERSION = 1;
const NAMESPACE = 'roa.explorationCache.v1';
const MAX = Number.MAX_SAFE_INTEGER;
const own = (object, key) => Object.prototype.hasOwnProperty.call(object || {}, key);
const dictionary = value => value && typeof value === 'object' && !Array.isArray(value) ? value : {};
const identityPart = value => typeof value === 'string' && value.length > 0 ? value : null;
const time = value => Number.isFinite(Number(value)) && Number(value) > 0 && Number(value) <= MAX
  ? Math.floor(Number(value)) : 0;

// Delimiters and complete IDs remain part of the identity. Rooms, sockets and
// coordinates are deliberately absent, so channel changes cannot renew a cache.
function keyOf(ownerId, locationId, defId) {
  if (![ownerId, locationId, defId].every(value => identityPart(value) !== null)) return null;
  return createHash('sha256').update(JSON.stringify([NAMESPACE, ownerId, locationId, defId])).digest('hex');
}

function rowsOf(input, strict = false) {
  if (!Array.isArray(input)) return strict ? null : [];
  const totals = new Map();
  for (const row of input) {
    const id = identityPart(row?.id), raw = Number(row?.qty);
    const qty = strict ? raw : Math.floor(raw);
    if (!id || !Number.isSafeInteger(qty) || qty <= 0 || raw > MAX) {
      if (strict) return null;
      continue;
    }
    const sum = (totals.get(id) || 0) + qty;
    if (!Number.isSafeInteger(sum)) {
      if (strict) return null;
      continue;
    }
    totals.set(id, sum);
  }
  return [...totals].map(([id, qty]) => ({ id, qty }));
}

function jsonCopy(value, depth = 0, seen = new Set()) {
  if (value === null || typeof value === 'string' || typeof value === 'boolean') return value;
  if (typeof value === 'number') return Number.isFinite(value) ? value : undefined;
  if (typeof value !== 'object' || depth > 32 || seen.has(value)) return undefined;
  seen.add(value);
  const result = Array.isArray(value)
    ? value.map(row => jsonCopy(row, depth + 1, seen)).filter(row => row !== undefined)
    : Object.fromEntries(Object.entries(value).flatMap(([key, row]) => {
      const copied = jsonCopy(row, depth + 1, seen);
      return copied === undefined ? [] : [[key, copied]];
    }));
  seen.delete(value);
  return result;
}

function metadataOf(loot, records, conditions) {
  const itemRecords = {}, itemConditions = {};
  const recordIds = new Set();
  for (const row of loot) {
    const sourceRecords = dictionary(records)[row.id];
    if (Array.isArray(sourceRecords)) {
      const list = [];
      for (const source of sourceRecords) {
        if (!source || typeof source !== 'object' || Array.isArray(source)) continue;
        const record = jsonCopy(source);
        if (!record || !Object.keys(record).length) continue;
        if (record.id && recordIds.has(record.id)) continue;
        if (record.id) recordIds.add(record.id);
        list.push(record);
        if (list.length >= row.qty) break;
      }
      if (list.length) Object.defineProperty(itemRecords, row.id,
        { value: list, enumerable: true, configurable: true, writable: true });
    }
    const sourceConditions = dictionary(conditions)[row.id];
    if (Array.isArray(sourceConditions)) {
      const list = sourceConditions.filter(value => typeof value === 'number' && Number.isFinite(value)
        && value >= 0 && value <= 100).slice(0, row.qty);
      if (list.length) Object.defineProperty(itemConditions, row.id,
        { value: list, enumerable: true, configurable: true, writable: true });
    }
  }
  return { itemRecords, itemConditions };
}

function securityOf(input, previous = {}) {
  const security = { ...previous };
  for (const field of ['locked', 'terminalLocked', 'terminalHacked', 'progressionLootApplied']) {
    if (typeof input?.[field] !== 'boolean') continue;
    if (['locked', 'terminalLocked'].includes(field) && previous[field] === false) continue;
    if (['terminalHacked', 'progressionLootApplied'].includes(field) && previous[field] === true) continue;
    security[field] = input[field];
  }
  for (const field of ['lockCooldownUntil', 'terminalCooldownUntil'])
    if (own(input, field)) security[field] = time(input[field]);
  return security;
}

function entryOf(raw) {
  const ownerId = identityPart(raw?.ownerId), locationId = identityPart(raw?.locationId), defId = identityPart(raw?.defId);
  if (!ownerId || !locationId || !defId) return null;
  const marked = value => value !== undefined && value !== null && value !== false
    && value !== 0 && value !== '0' && value !== '';
  // A malformed timestamp may lose its date, but must not erase a recorded
  // opening or claim and allow another withdrawal from the reward warehouse.
  let openedAt = time(raw.openedAt) || (marked(raw.openedAt) ? 1 : 0);
  let claimedAt = time(raw.claimedAt) || (marked(raw.claimedAt) ? 1 : 0);
  if (claimedAt) openedAt ||= claimedAt;
  const loot = openedAt && !claimedAt ? rowsOf(raw.loot) : [];
  const updatedAt = Math.max(time(raw.updatedAt), openedAt, claimedAt);
  // An emptied persisted cache must never become a new draw after a restart.
  if (openedAt && !loot.length) claimedAt ||= Math.max(openedAt, updatedAt);
  return { ownerId, locationId, defId, openedAt, claimedAt, updatedAt,
    loot, ...metadataOf(loot, raw.itemRecords, raw.itemConditions), security: securityOf(raw.security) };
}

function normalizeState(raw = {}) {
  const entries = {};
  for (const [key, input] of Object.entries(dictionary(raw?.entries))) {
    const entry = entryOf(input);
    if (entry && key === keyOf(entry.ownerId, entry.locationId, entry.defId)) entries[key] = entry;
  }
  return { version: VERSION, entries };
}

function getEntry(state, ownerId, locationId, defId) {
  const key = keyOf(ownerId, locationId, defId);
  if (!key) return null;
  const entry = dictionary(state?.entries)[key];
  return entry && entry.ownerId === ownerId && entry.locationId === locationId && entry.defId === defId ? entry : null;
}

function inputIdentity(input) {
  const key = keyOf(input?.ownerId, input?.locationId, input?.defId);
  if (!key) throw new TypeError('Exploration cache requires complete trusted owner, location and definition IDs');
  return key;
}

function replace(state, key, entry) {
  return { version: VERSION, entries: { ...dictionary(state?.entries), [key]: entry } };
}

function newEntry(input) {
  return { ownerId: input.ownerId, locationId: input.locationId, defId: input.defId,
    openedAt: 0, claimedAt: 0, updatedAt: 0, loot: [], itemRecords: {}, itemConditions: {}, security: {} };
}

// The caller stages the warehouse draw and this journal in the same save
// transaction. Reopening returns the old contents without looking at new loot.
function stageOpen(state, input) {
  const key = inputIdentity(input), previous = getEntry(state, input.ownerId, input.locationId, input.defId);
  if (previous?.openedAt || previous?.claimedAt) return { state, entry: previous, created: false };
  const loot = rowsOf(input.loot || [], true), now = time(input.now ?? Date.now());
  if (!loot || !now) throw new TypeError('Exploration cache requires finite quantities and a positive timestamp');
  const entry = { ...(previous || newEntry(input)), openedAt: now, claimedAt: loot.length ? 0 : now,
    updatedAt: now, loot, ...metadataOf(loot, input.itemRecords, input.itemConditions),
    security: { ...(previous?.security || {}) } };
  return { state: replace(state, key, entry), entry, created: true };
}

function stageSecurity(state, input) {
  const key = inputIdentity(input), previous = getEntry(state, input.ownerId, input.locationId, input.defId);
  const now = time(input.now ?? Date.now());
  if (!now) throw new TypeError('Exploration cache requires a positive timestamp');
  const security = securityOf(dictionary(input.patch), previous?.security);
  if (previous && JSON.stringify(security) === JSON.stringify(previous.security))
    return { state, entry: previous, changed: false };
  const entry = { ...(previous || newEntry(input)), security, updatedAt: now };
  return { state: replace(state, key, entry), entry, changed: true };
}

function stageTake(state, input) {
  const key = keyOf(input?.ownerId, input?.locationId, input?.defId);
  const previous = getEntry(state, input?.ownerId, input?.locationId, input?.defId);
  const fail = error => ({ ok: false, error, state, entry: previous, taken: [], itemRecords: {}, itemConditions: {},
    claimed: Boolean(previous?.claimedAt) });
  if (!key || !previous) return fail('not_found');
  if (previous.claimedAt) return fail('claimed');
  if (!previous.openedAt) return fail('not_opened');
  const rows = rowsOf(input.rows, true), now = time(input.now ?? Date.now());
  if (!rows?.length || !now) return fail('invalid_rows');
  const available = new Map(previous.loot.map(row => [row.id, row.qty]));
  if (rows.some(row => row.qty > (available.get(row.id) || 0))) return fail('quantity_unavailable');
  const quantities = new Map(rows.map(row => [row.id, row.qty]));
  const loot = previous.loot.map(row => ({ id: row.id, qty: row.qty - (quantities.get(row.id) || 0) }))
    .filter(row => row.qty > 0);
  const itemRecords = {}, itemConditions = {};
  const remainingRecords = { ...previous.itemRecords }, remainingConditions = { ...previous.itemConditions };
  for (const row of rows) for (const [field, output, remaining] of [
    ['itemRecords', itemRecords, remainingRecords], ['itemConditions', itemConditions, remainingConditions]
  ]) {
    const list = previous[field]?.[row.id] || [];
    const taken = list.slice(0, row.qty).map(value => jsonCopy(value));
    const rest = list.slice(row.qty);
    if (taken.length) Object.defineProperty(output, row.id,
      { value: taken, enumerable: true, configurable: true, writable: true });
    if (rest.length) Object.defineProperty(remaining, row.id,
      { value: rest, enumerable: true, configurable: true, writable: true });
    else delete remaining[row.id];
  }
  const claimed = !loot.length;
  const entry = { ...previous, loot, itemRecords: remainingRecords, itemConditions: remainingConditions,
    security: { ...previous.security }, claimedAt: claimed ? now : 0, updatedAt: now };
  return { ok: true, state: replace(state, key, entry), entry, taken: rows, itemRecords, itemConditions, claimed };
}

module.exports = { normalizeState, getEntry, stageOpen, stageTake, stageSecurity };
