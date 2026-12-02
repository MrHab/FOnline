#!/usr/bin/env node
'use strict';

// Reposition only invalid fixed lairs. IDs and zone membership remain stable.
const fs = require('node:fs');
const path = require('node:path');
const terrain = require('../src/server/sector-terrain');
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');
const surfaceCatalog = require('../data/kromka/sector-surfaces.json');

const root = path.join(__dirname, '..');
const catalogPath = path.join(root, 'data/kromka/open-world-alife.json');
const source = fs.readFileSync(catalogPath, 'utf8');
const catalog = JSON.parse(source);
const engineering = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/sector-engineering.json'), 'utf8'));
const collider = createLocationCollision();
const MIN_LAIR_DISTANCE = 60;
// Ecology can assign any allowed resident to an anchor. Reserve enough room
// for the complete imported earth footprint, not just the old central prop.
const lairModels = require('../data/kromka/lair-presentation.json').lairs;
const {parseGlb,readAccessor} = require('./lib/glb');
const modelRadii = new Map(lairModels.map(row => {
  const glb=parseGlb(path.join(root,'unity-client/Assets/Resources',row.resource+'.glb'));
  let radius=0;for(const mesh of glb.json.meshes)for(const p of mesh.primitives)
    for(const v of readAccessor(glb,p.attributes.POSITION))radius=Math.max(radius,Math.hypot(v[0],v[2]));
  return [row.speciesId,Math.ceil(radius)+1];
}));
const LAIR_FOOTPRINT_RADIUS = Math.max(...modelRadii.values());
const graphById=new Map(require('../data/kromka/zone-graph.json').zones.map(row=>[row.id,row]));
const ecology=require('../data/kromka/danger-ecology.json').species;
const enemyTiers=require('../data/kromka/tiers.json').enemies.species;
const ROAD_CLEARANCE = Math.max(10, LAIR_FOOTPRINT_RADIUS);
const BRIDGE_CLEARANCE = Math.max(10, LAIR_FOOTPRINT_RADIUS);
const VISIBLE_ROAD_CLEARANCE = LAIR_FOOTPRINT_RADIUS;
const surfaceProfiles = new Map((surfaceCatalog.profiles || []).map(row => [row.locationId, row]));

function point(row) { return { x: Number(row.x ?? row.tx * 2 - 159), z: Number(row.z ?? row.tz * 2 - 159) }; }
function segmentDistance(p, a, b) {
  const dx = b.x - a.x, dz = b.z - a.z, length2 = dx * dx + dz * dz;
  const t = length2 ? Math.max(0, Math.min(1, ((p.x - a.x) * dx + (p.z - a.z) * dz) / length2)) : 0;
  return Math.hypot(p.x - a.x - t * dx, p.z - a.z - t * dz);
}
function visibleRoadClear(zoneId, p, margin = VISIBLE_ROAD_CLEARANCE) {
  for (const road of surfaceProfiles.get(zoneId)?.roads || []) {
    const points = road.points?.length > 1 ? road.points : [road.a, road.b];
    if (points.some((point, index) => index > 0 && point && points[index - 1]
      && segmentDistance(p, points[index - 1], point) <= Number(road.halfWidth || 0) + margin)) return false;
  }
  return true;
}
function bridgeClear(zoneId, p, margin=BRIDGE_CLEARANCE) {
  for (const cut of engineering.bridgeGroundCuts || []) {
    if (cut.zone !== zoneId) continue;
    if (Math.abs(p.x - cut.x) <= cut.halfX + margin
      && Math.abs(p.z - cut.z) <= cut.halfZ + margin) return false;
  }
  for (const crossing of engineering.crossings || []) {
    const bank = crossing.bankAnchors?.[zoneId];
    if (bank && Math.hypot(p.x - bank.x, p.z - bank.z) < margin + 8) return false;
  }
  return true;
}
function zoneContext(zoneId) {
  const zone = JSON.parse(fs.readFileSync(path.join(root, 'data/zones/authored', `${zoneId}.json`), 'utf8'));
  const nodes = new Map((zone.zone?.nav?.nodes || []).map(row => [row.id, point(row)]));
  const roads = (zone.zone?.nav?.links || []).filter(([a, b]) => nodes.has(a) && nodes.has(b))
    .map(([a, b]) => [nodes.get(a), nodes.get(b)]);
  const blockers = (zone.objects || []).flatMap(row => collider.locationObjectBlockers(row));
  const hunting = catalog.huntingGrounds.filter(row => row.locationId === zoneId);
  const tier=graphById.get(zoneId)?.difficulty||1;
  const eligible=ecology.filter(row=>modelRadii.has(row.id)&&row.members.some(member=>enemyTiers[member.type]?.tiers?.includes(tier)));
  const radius=Math.max(8,...eligible.map(row=>modelRadii.get(row.id)));
  return { roads, blockers, hunting, radius };
}
function clear(zoneId, p, others, context) {
  if (Math.abs(p.x) > 145 || Math.abs(p.z) > 145) return false;
  if (others.some(other => Math.hypot(p.x - other.x, p.z - other.z) < MIN_LAIR_DISTANCE)) return false;
  if (context.roads.some(([a, b]) => segmentDistance(p, a, b) <= Math.max(10,context.radius))) return false;
  if (!visibleRoadClear(zoneId, p, context.radius)) return false;
  if (!bridgeClear(zoneId, p, Math.max(10,context.radius))) return false;
  if (context.hunting.some(site => Math.hypot(p.x - site.x, p.z - site.z) < Math.max(48,Number(site.radius||0)+context.radius+2))) return false;
  if (context.blockers.some(blocker => circleBlockerPenalty(p.x, p.z, context.radius, blocker) !== 0)) return false;
  if (terrain.isWaterAt(zoneId, p.x, p.z, context.radius)) return false;
  let steep = 0;
  for (const [dx, dz] of [[2, 0], [-2, 0], [0, 2], [0, -2]])
    if (terrain.steepUphill(zoneId, p.x + dx, p.z + dz, p.x, p.z)) steep++;
  return steep < 2;
}

if (require.main === module) require('./author-lair-habitats');

module.exports = { MIN_LAIR_DISTANCE, ROAD_CLEARANCE, BRIDGE_CLEARANCE, VISIBLE_ROAD_CLEARANCE,
  bridgeClear, visibleRoadClear };
