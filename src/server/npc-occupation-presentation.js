'use strict';

// Presentation only: occupations do not grant services, change AI or move actors.
// The city keeps its authored interaction points and authoritative routine state.
const SERVICES = Object.freeze({
  auction: 'clerk', registrar: 'clerk', medic: 'inspect', repair: 'repair',
  stationMaster: 'inspect', fastTravel: 'converse'
});
const RESIDENTS = Object.freeze({
  stvor_resident_courtyard_a: 'converse',
  stvor_resident_courtyard_b: 'converse',
  stvor_resident_technical: 'repair',
  stvor_resident_workshop: 'inspect'
});
const ROUTINE_ACTIONS = new Set(['', 'idle', 'work', 'craft', 'interact', 'shop',
  'merchant', 'trade', 'guard', 'patrol', 'social', 'socialize', 'dialogue']);
const ROUTINE_STATES = new Set(['', 'idle', 'work', 'shop', 'guard', 'patrol', 'social', 'rest', 'dialogue']);

function npcOccupationVisual(actor = {}, action = actor.npcActivityVisualAction || '') {
  const original = String(action || '').slice(0, 32);
  if (actor.authoredLocationId !== 'sluiceCity' || actor.dead || actor.hostileToPlayer !== false
    || actor.npcActivityPhase === 'travel' || !ROUTINE_STATES.has(String(actor.aiState || ''))
    || !ROUTINE_ACTIONS.has(original)) return original;
  // Dialogue owns the hands until the underlying work package resumes.
  if (actor.aiState === 'dialogue' || actor.npcActivityType === 'dialogue') return 'converse';
  if (actor.role === 'guard') return 'sentry';
  if (SERVICES[actor.service]) return SERVICES[actor.service];
  if (actor.kromkaNamedNpcId === 'marina_velskaya') return 'clerk';
  return RESIDENTS[actor.authoredLocationObjectId] || original;
}

module.exports = { npcOccupationVisual };
