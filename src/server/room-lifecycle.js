'use strict';

function finiteTimestamp(value, fallback = 0) {
  const timestamp = Number(value);
  return Number.isFinite(timestamp) && timestamp > 0 ? timestamp : fallback;
}

function resolveEphemeralRoomIdleTtlMs(options = {}) {
  const configuredTtlMs = Number(options.configuredTtlMs);
  const sessionLockMs = Number(options.sessionLockMs);
  const defaultTtlMs = finiteTimestamp(options.defaultTtlMs, 15 * 60 * 1000);
  const minimumTtlMs = finiteTimestamp(options.minimumTtlMs, 4 * 60 * 1000);
  return Math.max(
    minimumTtlMs,
    Number.isFinite(sessionLockMs) && sessionLockMs > 0 ? sessionLockMs * 2 : 0,
    Number.isFinite(configuredTtlMs) && configuredTtlMs > 0 ? configuredTtlMs : defaultTtlMs
  );
}

// An intro is owned by one authenticated character. Only its authoritative
// unfinished save may recreate it; a stale regular encounter remains expired.
function ownedOnboardingIntroContext(options = {}) {
  const characterId = options.characterId;
  if (typeof characterId !== 'string' || !/^[a-zA-Z0-9_-]{3,64}$/.test(characterId)
    || options.locationId !== 'randomRuinedRoad'
    || options.roomId !== `randomRuinedRoad#intro_${characterId}`.slice(0, 96)
    || options.encounterId !== 'kromka_caravan_twelve_ambush') return false;
  const onboarding = options.onboarding;
  if (!onboarding || onboarding.phase !== 'firstMission'
    || onboarding.tutorialCompleted !== true || onboarding.missionCompleted === true
    || onboarding.completedMissionSteps?.includes?.('keys')) return false;
  const questState = options.questState;
  if (questState?.completed?.campaign_prologue_twelfth
    || questState?.rewardClaims?.includes?.('quest:campaign_prologue_twelfth')) return false;
  return !['onboarding:completion', 'kromkaQuest:campaign_prologue_twelfth']
    .some(key => Number(options.settlements?.[key]?.sequence || 0) >= 1);
}

function temporaryRoomContextIsResumable(options = {}) {
  if (options.temporaryLocation !== true) return true;
  if (!String(options.roomId || '')) return false;
  const worldZoneId = String(options.worldZoneId || '');
  if (String(options.roomId).startsWith('randomRuinedRoad#intro_'))
    return !worldZoneId && ownedOnboardingIntroContext({ ...options.onboardingIntro, roomId: options.roomId });
  if (worldZoneId) return !!options.activeWorldZone;
  return options.roomExists === true;
}

function pruneIdleRooms(rooms, options = {}) {
  if (!(rooms instanceof Map)) throw new TypeError('rooms must be a Map');
  const now = finiteTimestamp(options.now, Date.now());
  const idleTtlMs = Math.max(0, Number(options.idleTtlMs) || 0);
  const shouldPruneRoom = typeof options.shouldPruneRoom === 'function'
    ? options.shouldPruneRoom
    : () => false;
  const hasActiveOwner = typeof options.hasActiveOwner === 'function'
    ? options.hasActiveOwner
    : () => false;
  // Последний взгляд на комнату перед удалением: сохранить то, что должно пережить сон.
  const beforeRemove = typeof options.beforeRemove === 'function' ? options.beforeRemove : null;
  const removed = [];

  for (const [roomId, room] of [...rooms.entries()]) {
    if (!room || Number(room.sockets?.size || 0) > 0) continue;
    if (shouldPruneRoom(room) !== true || hasActiveOwner(room) === true) continue;
    const idleSince = finiteTimestamp(room.emptySince, finiteTimestamp(room.createdAt, now));
    if (now - idleSince < idleTtlMs) continue;
    if (beforeRemove) beforeRemove(room);
    if (!rooms.delete(roomId)) continue;
    removed.push(String(roomId));
  }

  return removed;
}

module.exports = {
  pruneIdleRooms,
  resolveEphemeralRoomIdleTtlMs,
  ownedOnboardingIntroContext,
  temporaryRoomContextIsResumable
};
