'use strict';

/** A workshop shell is scenery; its authored and live master owns crafting. */
function resolveWorkshopCrafting({ building, objects = [], actors, npcId, station }) {
  if (building?.interactive?.kind !== 'workshopDecoration') return null;
  const authored = objects.find(row => row.id === building.interactive.craftingNpcId);
  if (!authored || authored.entity?.kind !== 'npc' || authored.entity.service !== 'stationMaster'
    || authored.entity.stationObjectId !== building.id
    || authored.entity.plotId !== building.interactive.plotId
    || !Array.isArray(authored.entity.craftingStations)
    || !authored.entity.craftingStations.includes(station)) {
    return { ok: false, error: 'wrong_workshop_master' };
  }
  if (!npcId) return { ok: false, error: 'crafting_npc_required' };
  const actor = actors instanceof Map ? actors.get(npcId) : null;
  if (!actor || actor.dead || !(Number(actor.hp) > 0) || actor.hostileToPlayer === true
    || actor.service !== 'stationMaster' || actor.stationObjectId !== building.id
    || actor.authoredLocationObjectId !== authored.id) {
    return { ok: false, error: 'crafting_npc_unavailable' };
  }
  if (!Number.isFinite(actor.x) || !Number.isFinite(actor.z))
    return { ok: false, error: 'unknown_station_position' };
  return { ok: true, actor, point: { x: actor.x, z: actor.z } };
}

module.exports = { resolveWorkshopCrafting };
