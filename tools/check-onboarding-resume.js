#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const { ownedOnboardingIntroContext, temporaryRoomContextIsResumable } = require('../src/server/room-lifecycle');
const own = { locationId: 'randomRuinedRoad', characterId: 'c_owned',
  roomId: 'randomRuinedRoad#intro_c_owned', encounterId: 'kromka_caravan_twelve_ambush',
  onboarding: { phase: 'firstMission', tutorialCompleted: true, missionCompleted: false,
    completedMissionSteps: ['recover', 'survivors'] }, questState: { completed: {}, rewardClaims: [] }, settlements: {} };
const clone = value => JSON.parse(JSON.stringify(value));
const original = clone(own);
const options = input => ({ temporaryLocation: true, roomId: input.roomId,
  roomExists: false, worldZoneId: '', onboardingIntro: input });
assert.equal(ownedOnboardingIntroContext(own), true);
assert.equal(temporaryRoomContextIsResumable(options(own)), true, 'A saved owned intro cannot resume after its room disappears');
assert.deepEqual(own, original, 'Resume validation mutated authoritative state');

for (const changed of [
  { characterId: 'c_foreign' }, { roomId: 'randomRuinedRoad#intro_c_foreign' },
  { roomId: 'randomRuinedRoad#intro_c_owned_extra' }, { roomId: 'randomRuinedRoad#intro_c_owne' },
  { locationId: 'oldDepot' }, { encounterId: 'ghoul_pack' }, { encounterId: '' },
  { characterId: '' }, { characterId: '../owned' }, { characterId: 'ab' },
  { characterId: 'a'.repeat(65) },
  { onboarding: { phase: 'tutorial', tutorialCompleted: false } },
  { onboarding: { phase: 'complete', tutorialCompleted: true, missionCompleted: true } },
  { onboarding: { ...own.onboarding, missionCompleted: true } },
  { onboarding: { ...own.onboarding, tutorialCompleted: false } },
  { onboarding: { ...own.onboarding, completedMissionSteps: ['keys'] } },
  { questState: { completed: { campaign_prologue_twelfth: { completedAt: 1 } } } },
  { questState: { rewardClaims: ['quest:campaign_prologue_twelfth'] } },
  { settlements: { 'onboarding:completion': { sequence: 1 } } },
  { settlements: { 'kromkaQuest:campaign_prologue_twelfth': { sequence: 1 } } }
]) {
  const input = { ...clone(own), ...changed };
  assert.equal(ownedOnboardingIntroContext(input), false, JSON.stringify(changed));
  assert.equal(temporaryRoomContextIsResumable(options(input)), false, 'Invalid context recreated an intro');
  assert.equal(temporaryRoomContextIsResumable({ ...options(input), roomExists: true }), false,
    'The existence of somebody else’s intro bypassed ownership/completion');
}
assert.equal(temporaryRoomContextIsResumable({ ...options(own),
  roomId: 'randomRuinedRoad#intro_c_foreign', onboardingIntro: own }), false,
'A context supplied a different inner room ID to override the actual outer room');
assert.equal(temporaryRoomContextIsResumable({ ...options(own), worldZoneId: 'expired' }), false);
assert.equal(temporaryRoomContextIsResumable({ ...options(own), worldZoneId: 'active', activeWorldZone: { id: 'active' } }), false,
  'A private intro borrowed a world event’s lifetime');
const longOwner = 'a'.repeat(64);
assert.equal(ownedOnboardingIntroContext({ ...own, characterId: longOwner,
  roomId: `randomRuinedRoad#intro_${longOwner}`.slice(0, 96) }), true);
assert.equal(ownedOnboardingIntroContext({ ...own, settlements: { unrelated: { sequence: 1 } } }), true);

assert.equal(temporaryRoomContextIsResumable({ temporaryLocation: false }), true);
assert.equal(temporaryRoomContextIsResumable({ temporaryLocation: true }), false);
assert.equal(temporaryRoomContextIsResumable({ temporaryLocation: true, roomId: 'randomRuinedRoad#ordinary' }), false,
  'An expired ordinary encounter was renewed by the intro exception');
assert.equal(temporaryRoomContextIsResumable({ temporaryLocation: true, roomId: 'randomRuinedRoad#ordinary', roomExists: true }), true);
assert.equal(temporaryRoomContextIsResumable({ temporaryLocation: true, roomId: 'randomRuinedRoad#ordinary',
  worldZoneId: 'expired', activeWorldZone: null }), false);
assert.equal(temporaryRoomContextIsResumable({ temporaryLocation: true, roomId: 'randomRuinedRoad#ordinary',
  worldZoneId: 'active', activeWorldZone: { id: 'active' } }), true);
console.log('Onboarding resume checks passed: exact owned intro, unfinished trusted progress, completed/foreign/claimed denial, no event-lifetime bypass and unchanged ordinary room expiry.');
