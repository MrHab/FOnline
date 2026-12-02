'use strict';
const layout = require('../../data/kromka/mourner-lair.json');
function yaw(id) {
  let hash = 2166136261;
  for (const ch of id) hash = Math.imul(hash ^ ch.charCodeAt(0), 16777619) >>> 0;
  return (hash % 4) * Math.PI / 2;
}
function point(site, x, z) {
  const angle = yaw(site.id);
  return { x: site.x + x * Math.cos(angle) + z * Math.sin(angle),
    z: site.z - x * Math.sin(angle) + z * Math.cos(angle) };
}
function blockers(site) {
  return layout.collisionParts.map((part, index) => ({ id: 'mourner_lair_' + site.id + '_' + index,
    ...point(site, part.x, part.z), halfX: part.halfX, halfZ: part.halfZ, rotationY: -yaw(site.id) }));
}
function emergenceReady(room, group, index, now) {
  room.mournerEmergence ||= new Map();
  const key = group.lairId || group.id;
  if (room.mournerEmergence.get(key)?.groupId !== group.id)
    room.mournerEmergence.set(key, { groupId: group.id, startedAt: now });
  return now >= room.mournerEmergence.get(key).startedAt + index * layout.emergenceIntervalMs;
}
module.exports = { layout, yaw, point, blockers, emergenceReady };
