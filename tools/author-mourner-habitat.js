#!/usr/bin/env node
'use strict';

// Local habitat authoring only: never moves lair anchors, roads or save data.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');
const terrain = require('../src/server/sector-terrain');
const { groundHeight } = require('../src/server/sector-surface');

const ROOT = path.join(__dirname, '..');
const OUTPUT = path.join(ROOT, 'data/kromka/mourner-habitat-placement.json');
const catalog = require('../data/kromka/open-world-alife.json');
const surfaces = require('../data/kromka/sector-surfaces.json');
const engineering = require('../data/kromka/sector-engineering.json');
const collider = createLocationCollision();
const FOOTPRINT = Object.freeze({ x: 0, z: -1.7, halfX: 2.8, halfZ: 2.3 });
const GUARDS = Object.freeze([[-2.2, 6], [0, 6], [2.2, 6], [-1.1, 8], [1.1, 8]]);
const BURROW_WALLS = Object.freeze([ { x: -1.15, z: .95, halfX: .12, halfZ: .65 }, { x: 1.15, z: .95, halfX: .12, halfZ: .65 } ]);
const EPS = 1e-7;
const contexts = new Map();
const round = n => Math.round(n * 10000) / 10000 || 0;

function stableYaw(id) {
  let hash = 2166136261;
  for (const ch of id) hash = Math.imul(hash ^ ch.charCodeAt(0), 16777619) >>> 0;
  return (hash % 4) * 90;
}
function transform(site, yawDegrees, localX, localZ) {
  const angle = yawDegrees * Math.PI / 180, c = Math.cos(angle), s = Math.sin(angle);
  return { x: round(site.x + localX * c + localZ * s), z: round(site.z - localX * s + localZ * c) };
}
function boxPolygon(box) {
  if (box.polygon?.length >= 3) return box.polygon;
  const c = Math.cos(box.rotationY || 0), s = Math.sin(box.rotationY || 0);
  return [[-1, -1], [1, -1], [1, 1], [-1, 1]].map(([x, z]) => ({
    x: box.x + x * box.halfX * c - z * box.halfZ * s,
    z: box.z + x * box.halfX * s + z * box.halfZ * c
  }));
}
function segmentDistance(p, a, b) {
  const dx = b.x - a.x, dz = b.z - a.z, den = dx * dx + dz * dz;
  const t = den ? Math.max(0, Math.min(1, ((p.x - a.x) * dx + (p.z - a.z) * dz) / den)) : 0;
  return Math.hypot(p.x - a.x - t * dx, p.z - a.z - t * dz);
}
function inside(p, polygon) {
  let result = false;
  for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
    const a = polygon[j], b = polygon[i];
    if (segmentDistance(p, a, b) < EPS) return true;
    if ((a.z > p.z) !== (b.z > p.z) && p.x < (b.x - a.x) * (p.z - a.z) / (b.z - a.z) + a.x) result = !result;
  }
  return result;
}
function cross(a, b, c) { return (b.x - a.x) * (c.z - a.z) - (b.z - a.z) * (c.x - a.x); }
function segmentsIntersect(a, b, c, d) {
  if (Math.min(segmentDistance(a, c, d), segmentDistance(b, c, d), segmentDistance(c, a, b), segmentDistance(d, a, b)) < EPS) return true;
  return cross(a, b, c) * cross(a, b, d) < 0 && cross(c, d, a) * cross(c, d, b) < 0;
}
function polygonIntersects(a, b) {
  if (inside(a[0], b) || inside(b[0], a)) return true;
  return a.some((p, i) => b.some((q, j) => segmentsIntersect(p, a[(i + 1) % a.length], q, b[(j + 1) % b.length])));
}
function polygonNearRoad(polygon, road) {
  const center = { x: polygon.reduce((n, p) => n + p.x, 0) / polygon.length,
    z: polygon.reduce((n, p) => n + p.z, 0) / polygon.length };
  const reach = Math.max(...polygon.map(p => Math.hypot(p.x - center.x, p.z - center.z)));
  if (segmentDistance(center, road.a, road.b) > reach + road.radius + EPS) return false;
  if (inside(road.a, polygon) || inside(road.b, polygon)) return true;
  return polygon.some((p, i) => {
    const q = polygon[(i + 1) % polygon.length];
    return segmentsIntersect(p, q, road.a, road.b)
      || Math.min(segmentDistance(p, road.a, road.b), segmentDistance(q, road.a, road.b),
        segmentDistance(road.a, p, q), segmentDistance(road.b, p, q)) <= road.radius;
  });
}
function context(locationId) {
  if (contexts.has(locationId)) return contexts.get(locationId);
  const sourceFile = path.join(ROOT, 'data/zones/authored', locationId + '.json');
  const source = fs.readFileSync(sourceFile, 'utf8'), loc = JSON.parse(source);
  const profile = terrain.find(locationId);
  const blockers = (loc.objects || []).flatMap(row => collider.locationObjectBlockers(row));
  blockers.push(...terrain.staticBlockers(locationId));
  const point = row => ({ x: Number(row.x ?? row.tx * 2 - 159), z: Number(row.z ?? row.tz * 2 - 159) });
  const nodes = new Map((loc.zone?.nav?.nodes || []).map(row => [row.id, point(row)]));
  const roads = (loc.zone?.nav?.links || []).filter(([a, b]) => nodes.has(a) && nodes.has(b))
    .map(([a, b]) => ({ id: a + ':' + b, a: nodes.get(a), b: nodes.get(b), radius: 3 }));
  for (const road of profile?.roads || []) {
    const points = road.points?.length > 1 ? road.points : [road.a, road.b];
    for (let i = 1; i < points.length; i++) if (points[i - 1] && points[i])
      roads.push({ id: road.id || road.type || 'surface-road', a: points[i - 1], b: points[i], radius: Number(road.halfWidth || 0) + .35 });
  }
  for (const cut of engineering.bridgeGroundCuts || []) if (cut.zone === locationId)
    blockers.push({ id: 'bridge-cut', x: cut.x, z: cut.z, halfX: cut.halfX + 1, halfZ: cut.halfZ + 1 });
  for (const crossing of engineering.crossings || []) {
    const bank = crossing.bankAnchors?.[locationId];
    if (bank) blockers.push({ id: 'bridge-landing', x: bank.x, z: bank.z, halfX: 8, halfZ: 8, round: true });
  }
  for (const bridge of profile?.bridges || []) if (bridge.a && bridge.b)
    roads.push({ id: 'bridge:' + bridge.id, a: bridge.a, b: bridge.b, radius: Number(bridge.halfWidth || 3) + 1 });
  const result = { locationId, loc, profile, source, blockers, roads };
  contexts.set(locationId, result);
  return result;
}
function footprint(site, yawDegrees) {
  const p = transform(site, yawDegrees, FOOTPRINT.x, FOOTPRINT.z);
  return { ...p, halfX: FOOTPRINT.halfX, halfZ: FOOTPRINT.halfZ, rotationY: -yawDegrees * Math.PI / 180 };
}
function boxesNear(a, b) {
  // A conservative sphere broad phase retains long rotated or polygonal parts.
  const reach = Math.hypot(a.halfX, a.halfZ) + Math.hypot(b.halfX, b.halfZ) + .1;
  return Math.abs(a.x - b.x) <= reach && Math.abs(a.z - b.z) <= reach;
}
function dryPoint(ctx, p, radius) {
  if (Math.abs(p.x) + radius >= 159 || Math.abs(p.z) + radius >= 159) return 'sector-edge';
  if (ctx.blockers.some(b => circleBlockerPenalty(p.x, p.z, radius, b) > EPS)) return 'solid';
  if (ctx.roads.some(r => segmentDistance(p, r.a, r.b) <= r.radius + radius)) return 'road';
  if (terrain.isWaterAt(ctx.locationId, p.x, p.z, radius)) return 'existing-water';
  return '';
}
function dryRoute(ctx, a, b) {
  const steps = Math.max(1, Math.ceil(Math.hypot(b.x - a.x, b.z - a.z) / .4));
  let previous = a;
  for (let i = 0; i <= steps; i++) {
    const p = { x: a.x + (b.x - a.x) * i / steps, z: a.z + (b.z - a.z) * i / steps };
    const failure = dryPoint(ctx, p, .65);
    if (failure) return 'route-' + failure;
    if (terrain.steepUphill(ctx.locationId, previous.x, previous.z, p.x, p.z, .65)
      || terrain.steepUphill(ctx.locationId, p.x, p.z, previous.x, previous.z, .65)) return 'route-slope';
    previous = p;
  }
  return '';
}
function validate(site, yawDegrees, ctx) {
  const box = footprint(site, yawDegrees), polygon = boxPolygon(box);
  if (polygon.some(p => Math.abs(p.x) >= 158 || Math.abs(p.z) >= 158)) return 'footprint-edge';
  for (const b of ctx.blockers) {
    if (!boxesNear(box, b)) continue;
    const overlap = b.round ? circleBlockerPenalty(b.x, b.z, b.halfX + .05, box) > EPS : polygonIntersects(polygon, boxPolygon(b));
    if (overlap) return 'footprint-solid';
  }
  if (ctx.roads.some(road => polygonNearRoad(polygon, road))) return 'footprint-road';
  const groundHeights = ctx.profile ? polygon.map(p => groundHeight(ctx.profile, surfaces.relief, p.x, p.z, false)) : [];
  if (groundHeights.length && Math.max(...groundHeights) - Math.min(...groundHeights) > .65) return 'footprint-bank-relief';
  for (const wall of BURROW_WALLS) {
    const wallBox = { ...transform(site, yawDegrees, wall.x, wall.z), halfX: wall.halfX, halfZ: wall.halfZ, rotationY: -yawDegrees * Math.PI / 180 };
    const wallPolygon = boxPolygon(wallBox);
    if (ctx.blockers.some(b => boxesNear(wallBox, b) && (b.round ? circleBlockerPenalty(b.x, b.z, b.halfX + .05, wallBox) > EPS : polygonIntersects(wallPolygon, boxPolygon(b))))) return 'burrow-solid';
    if (ctx.roads.some(road => polygonNearRoad(wallPolygon, road))) return 'burrow-road';
    if (wallPolygon.some(p => terrain.isWaterAt(ctx.locationId, p.x, p.z, .2))) return 'burrow-existing-water';
  }
  // Cover each sample cell by its circumcircle: narrow existing water cannot
  // slip between probes. Refuse steep surrounding support before excavation.
  const nx = Math.ceil(FOOTPRINT.halfX * 2 / .7), nz = Math.ceil(FOOTPRINT.halfZ * 2 / .7);
  for (let i = 0; i <= nx; i++) for (let j = 0; j <= nz; j++) {
    const p = transform(site, yawDegrees, -FOOTPRINT.halfX + i * FOOTPRINT.halfX * 2 / nx,
      FOOTPRINT.z - FOOTPRINT.halfZ + j * FOOTPRINT.halfZ * 2 / nz);
    if (ctx.profile) {
      groundHeights.push(groundHeight(ctx.profile, surfaces.relief, p.x, p.z, false));
      if (Math.max(...groundHeights) - Math.min(...groundHeights) > .65) return 'footprint-bank-relief';
    }
    if (terrain.isWaterAt(ctx.locationId, p.x, p.z, .5)) return 'footprint-existing-water';
    for (const [dx, dz] of [[.7, 0], [0, .7]]) {
      if (terrain.steepUphill(ctx.locationId, p.x, p.z, p.x + dx, p.z + dz, .35)
        || terrain.steepUphill(ctx.locationId, p.x + dx, p.z + dz, p.x, p.z, .35)) return 'footprint-slope';
    }
  }
  const mouth = transform(site, yawDegrees, 0, 1.1), spawn = transform(site, yawDegrees, 0, 2.7);
  let failure = dryRoute(ctx, mouth, spawn);
  if (failure) return failure;
  for (const [x, z] of GUARDS) {
    failure = dryRoute(ctx, spawn, transform(site, yawDegrees, x, z));
    if (failure) return failure;
  }
  return '';
}
function offsets() {
  const rows = [];
  for (let x = -4; x <= 4; x += .5) for (let z = -4; z <= 4; z += .5)
    if (x * x + z * z <= 16 + EPS) rows.push({ x, z });
  return rows.sort((a, b) => a.x * a.x + a.z * a.z - b.x * b.x - b.z * b.z || a.x - b.x || a.z - b.z);
}
function generate() {
  const placements = [], unresolved = [], shifts = offsets();
  const anchors = catalog.lairAnchors.filter(row => /^z_\d\d_\d\d$/.test(row.locationId));
  for (const anchor of anchors) {
    const ctx = context(anchor.locationId), firstYaw = stableYaw(anchor.id), reasons = {};
    let chosen = null;
    search: for (const offset of shifts) for (let quarter = 0; quarter < 4; quarter++) {
      const yawDegrees = (firstYaw + quarter * 90) % 360;
      const site = { x: anchor.x + offset.x, z: anchor.z + offset.z };
      const reason = validate(site, yawDegrees, ctx);
      if (reason) { reasons[reason] = (reasons[reason] || 0) + 1; continue; }
      chosen = { id: anchor.id, locationId: anchor.locationId, offsetX: offset.x, offsetZ: offset.z, yawDegrees,
        mouth: transform(site, yawDegrees, 0, 1.1), spawn: transform(site, yawDegrees, 0, 2.7),
        guards: GUARDS.map(([x, z]) => transform(site, yawDegrees, x, z)) };
      break search;
    }
    if (chosen) placements.push(chosen);
    else unresolved.push({ id: anchor.id, locationId: anchor.locationId, reasons });
  }
  const hash = crypto.createHash('sha256');
  for (const relative of ['data/kromka/open-world-alife.json', 'data/kromka/sector-surfaces.json', 'data/kromka/sector-engineering.json'])
    hash.update(relative).update(fs.readFileSync(path.join(ROOT, relative)));
  for (const [id, ctx] of [...contexts].sort(([a], [b]) => a.localeCompare(b))) hash.update(id).update(ctx.source);
  return { schema: 'roa.mournerHabitatPlacement.v1', sourceSHA256: hash.digest('hex'),
    coordinateConvention: 'World XZ metres; offsets from unchanged lair anchor; yawDegrees uses Unity clockwise XZ convention.',
    footprint: FOOTPRINT, burrowWalls: BURROW_WALLS, maxGroundSpread: .65, maxOffset: 4, guardRadius: .65,
    inspectedAnchors: anchors.length, excludedNamedInteriors: catalog.lairAnchors.filter(row => !anchors.includes(row)).map(row => row.id),
    placements, unresolved };
}
function selfCheck() {
  const b = { x: 0, z: 0, halfX: 2.8, halfZ: 2.3, rotationY: -Math.PI / 2 };
  assert(polygonIntersects(boxPolygon(b), boxPolygon({ x: 2, z: 0, halfX: .5, halfZ: .5 })));
  assert(!polygonIntersects(boxPolygon(b), boxPolygon({ x: 4, z: 0, halfX: .5, halfZ: .5 })));
  assert(polygonNearRoad(boxPolygon(b), { a: { x: -5, z: 0 }, b: { x: 5, z: 0 }, radius: .2 }));
  assert(!polygonNearRoad(boxPolygon(b), { a: { x: -5, z: 5 }, b: { x: 5, z: 5 }, radius: .2 }));
  for (const angle of [0, 90, 180, 270]) assert(Math.abs(Math.hypot(...Object.values(transform({ x: 0, z: 0 }, angle, 0, 2.7))) - 2.7) < EPS);
}
function verifyPlacements(result) {
  assert.equal(result.schema, 'roa.mournerHabitatPlacement.v1');
  const anchors = catalog.lairAnchors.filter(row => /^z_\d\d_\d\d$/.test(row.locationId));
  const seen = new Set();
  for (const row of [...result.placements, ...result.unresolved]) {
    assert(!seen.has(row.id), 'Duplicate habitat result ' + row.id);
    seen.add(row.id);
    assert(anchors.some(a => a.id === row.id && a.locationId === row.locationId), 'Unknown habitat ' + row.id);
  }
  assert.equal(seen.size, anchors.length, 'Every sector anchor must be valid or explicitly unresolved');
  for (const row of result.placements) {
    const anchor = anchors.find(a => a.id === row.id);
    assert(Math.hypot(row.offsetX, row.offsetZ) <= 4 + EPS);
    assert([0, 90, 180, 270].includes(row.yawDegrees));
    const site = { x: anchor.x + row.offsetX, z: anchor.z + row.offsetZ };
    assert.deepEqual(row.mouth, transform(site, row.yawDegrees, 0, 1.1));
    assert.deepEqual(row.spawn, transform(site, row.yawDegrees, 0, 2.7));
    assert.deepEqual(row.guards, GUARDS.map(([x, z]) => transform(site, row.yawDegrees, x, z)));
    assert.equal(validate(site, row.yawDegrees, context(row.locationId)), '', 'Unsafe authored habitat ' + row.id);
  }
  return { inspected: anchors.length, valid: result.placements.length, unresolved: result.unresolved.length };
}
if (require.main === module) {
  selfCheck();
  if (process.argv.includes('--verify')) {
    console.log('Mourner habitat geometry PASS ' + JSON.stringify(verifyPlacements(JSON.parse(fs.readFileSync(OUTPUT, 'utf8')))));
    process.exit(0);
  }
  const result = generate(), serialized = JSON.stringify(result, null, 2) + '\n';
  if (process.argv.includes('--write')) fs.writeFileSync(OUTPUT, serialized);
  if (process.argv.includes('--check')) assert.equal(fs.readFileSync(OUTPUT, 'utf8'), serialized, 'Habitat placements must reproduce from authored geometry');
  console.log(JSON.stringify({ inspected: result.inspectedAnchors, valid: result.placements.length,
    moved: result.placements.filter(row => row.offsetX || row.offsetZ).length,
    unresolved: result.unresolved, output: process.argv.includes('--write') ? OUTPUT : 'dry run' }, null, 2));
}
module.exports = { FOOTPRINT, GUARDS, stableYaw, transform, footprint, validate, generate, selfCheck, verifyPlacements };
