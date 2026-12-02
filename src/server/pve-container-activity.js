'use strict';

// Durable completion gates for authored PvE rewards. Loot and money are settled
// by the caller in the same save transaction as this state.
const { createHash } = require('node:crypto');

const VERSION = 1;
const DEFAULT_RESET_MS = 300000;
const own = (object, key) => Object.prototype.hasOwnProperty.call(object, key);
const object = value => value && typeof value === 'object' && !Array.isArray(value);
const timestamp = value => Number.isSafeInteger(value) && value >= 0 ? value : null;
const positive = value => Number.isSafeInteger(value) && value > 0 ? value : null;
const identifier = value => typeof value === 'string' && value.length <= 512
  && value.trim() && !/[\u0000-\u001f\u007f]/u.test(value) ? value : null;
const identifiers = value => Array.isArray(value)
  ? [...new Set(value.map(identifier).filter(Boolean))].sort() : [];
const eventId = (sourceId, cycle) => createHash('sha256')
  .update(JSON.stringify([sourceId, cycle])).digest('hex');
const deadline = (now, resetMs) => Math.min(Number.MAX_SAFE_INTEGER, now + resetMs);

function normalizeActivity(sourceId, raw) {
  if (!object(raw)) return null;
  const requiredIds = identifiers(raw.requiredIds);
  const required = new Set(requiredIds);
  const cycle = positive(raw.cycle) ?? 1;
  const derivedEventId = eventId(sourceId, cycle);
  const createdAt = timestamp(raw.createdAt);
  const completedAt = timestamp(raw.completedAt);
  const resetMs = positive(raw.resetMs) ?? DEFAULT_RESET_MS;
  let invalid = raw.invalid === true || !identifier(raw.locationId)
    || !requiredIds.length || createdAt === null
    || !Array.isArray(raw.requiredIds) || raw.requiredIds.some(id => !identifier(id))
    || (raw.cycle !== undefined && positive(raw.cycle) === null)
    || (raw.resetMs !== undefined && positive(raw.resetMs) === null)
    || (raw.updatedAt !== undefined && timestamp(raw.updatedAt) === null)
    || (raw.sourceId !== undefined && raw.sourceId !== sourceId)
    || (raw.eventId !== undefined && raw.eventId !== derivedEventId);
  const defeatedIds = identifiers(raw.defeatedIds).filter(id => required.has(id));
  const updatedAt = timestamp(raw.updatedAt) ?? completedAt ?? createdAt;
  let resetAt = null;
  if (completedAt !== null) {
    const savedDeadline = timestamp(raw.resetAt);
    resetAt = savedDeadline !== null && savedDeadline >= completedAt
      ? savedDeadline : deadline(completedAt, resetMs);
    if (raw.resetAt !== undefined && (savedDeadline === null || savedDeadline < completedAt)) invalid = true;
    if (completedAt < createdAt || updatedAt < completedAt
      || defeatedIds.length !== requiredIds.length) invalid = true;
  } else if (raw.completedAt !== undefined && raw.completedAt !== null) {
    // A damaged completed receipt must not become a fresh, claimable activity.
    invalid = true;
  }
  if (updatedAt !== null && createdAt !== null && updatedAt < createdAt) invalid = true;
  return { sourceId, locationId: identifier(raw.locationId), cycle,
    eventId: derivedEventId, requiredIds, defeatedIds,
    participantIds: identifiers(raw.participantIds), createdAt, updatedAt,
    completedAt, resetAt, resetMs, ...(invalid ? { invalid: true } : {}) };
}

function normalizeState(raw) {
  const entries = object(raw?.activities) ? Object.entries(raw.activities) : [];
  return { version: VERSION, activities: Object.fromEntries(entries
    .filter(([sourceId]) => identifier(sourceId))
    .map(([sourceId, value]) => [sourceId, normalizeActivity(sourceId, value)])
    .filter(([, value]) => value)) };
}

function getActivity(state, sourceId) {
  if (!identifier(sourceId) || !object(state?.activities)
    || !own(state.activities, sourceId)) return null;
  return state.activities[sourceId] || null;
}

function canClaim(activity) {
  if (!object(activity) || activity.invalid === true
    || timestamp(activity.completedAt) === null
    || !positive(activity.cycle) || !identifier(activity.sourceId)
    || !Array.isArray(activity.requiredIds) || !activity.requiredIds.length
    || !Array.isArray(activity.defeatedIds)) return false;
  const required = identifiers(activity.requiredIds);
  const defeated = new Set(identifiers(activity.defeatedIds));
  return required.length === activity.requiredIds.length
    && required.every(id => defeated.has(id));
}

function replaceActivity(state, activity) {
  return { ...state, version: VERSION,
    activities: { ...(object(state?.activities) ? state.activities : {}),
      [activity.sourceId]: activity } };
}

function stageEnsure(state, options = {}) {
  const sourceId = identifier(options.sourceId);
  const previous = getActivity(state, sourceId);
  const unchanged = { state, activity: previous, changed: false, newCycle: false };
  const now = timestamp(options.now);
  const locationId = identifier(options.locationId);
  const requiredIds = identifiers(options.requiredIds);
  const resetMs = options.resetMs === undefined
    ? DEFAULT_RESET_MS : positive(options.resetMs);
  if (!sourceId || now === null || !locationId || !requiredIds.length
    || !Array.isArray(options.requiredIds) || options.requiredIds.some(id => !identifier(id))
    || resetMs === null) return unchanged;
  if (previous) {
    // The required set and deadline are frozen for the entire cycle. Rejoins,
    // data reloads and invalid clocks cannot clear a durable completion receipt.
    if (previous.invalid === true || previous.locationId !== locationId
      || !canClaim(previous) || timestamp(previous.resetAt) === null
      || now < previous.resetAt || now < previous.updatedAt
      || !positive(previous.cycle) || previous.cycle === Number.MAX_SAFE_INTEGER)
      return unchanged;
  }
  const cycle = previous ? previous.cycle + 1 : 1;
  const activity = { sourceId, locationId, cycle, eventId: eventId(sourceId, cycle),
    requiredIds, defeatedIds: [], participantIds: [], createdAt: now, updatedAt: now,
    completedAt: null, resetAt: null, resetMs };
  return { state: replaceActivity(state, activity), activity, changed: true, newCycle: true };
}

function stageDefeat(state, options = {}) {
  const previous = getActivity(state, options.sourceId);
  const unchanged = { state, activity: previous, changed: false, completed: false };
  const npcId = identifier(options.npcId);
  const now = timestamp(options.now);
  if (!previous || previous.invalid === true || now === null || !npcId
    || timestamp(previous.createdAt) === null || now < previous.updatedAt
    || previous.completedAt !== null || !previous.requiredIds.includes(npcId)
    || previous.defeatedIds.includes(npcId)) return unchanged;
  const defeatedIds = [...previous.defeatedIds, npcId].sort();
  const completed = defeatedIds.length === previous.requiredIds.length;
  const activity = { ...previous, defeatedIds, updatedAt: now,
    participantIds: identifiers([...previous.participantIds,
      ...identifiers(options.participantIds)]),
    completedAt: completed ? now : null,
    resetAt: completed ? deadline(now, previous.resetMs) : null };
  return { state: replaceActivity(state, activity), activity, changed: true, completed };
}

module.exports = { VERSION, DEFAULT_RESET_MS, normalizeState, getActivity,
  stageEnsure, stageDefeat, canClaim };
