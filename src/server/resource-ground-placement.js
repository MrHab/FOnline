'use strict';

// Eligibility only. The caller supplies current immutable geometry and an
// authoritative water predicate (x, z, radius); this module loads no catalogues
// and neither projects heights nor changes authored objects.
const EPS = 1e-7;
const finite = Number.isFinite;
function requireShape(ok, label) {
  if (!ok) throw new TypeError('Invalid resource ground footprint: ' + label);
}
function point(p) { return p && finite(p.x) && finite(p.z); }
function segmentDistance(x, z, a, b) {
  const dx = b.x - a.x, dz = b.z - a.z;
  const t = Math.max(0, Math.min(1, ((x - a.x) * dx + (z - a.z) * dz) / (dx * dx + dz * dz || 1)));
  return Math.hypot(x - a.x - t * dx, z - a.z - t * dz);
}
function polygonDistance(points, x, z) {
  let inside = false, distance = Infinity;
  for (let i = 0, j = points.length - 1; i < points.length; j = i++) {
    const a = points[j], b = points[i];
    distance = Math.min(distance, segmentDistance(x, z, a, b));
    if ((a.z > z) !== (b.z > z) && x < (b.x - a.x) * (z - a.z) / (b.z - a.z) + a.x) inside = !inside;
  }
  return inside ? 0 : distance;
}
function polygon(points, label) {
  requireShape(Array.isArray(points) && points.length >= 3 && points.every(point), label);
  const copy = points.map(p => ({x: p.x, z: p.z}));
  return {minX: Math.min(...copy.map(p => p.x)), maxX: Math.max(...copy.map(p => p.x)),
    minZ: Math.min(...copy.map(p => p.z)), maxZ: Math.max(...copy.map(p => p.z)),
    distance: (x, z) => polygonDistance(copy, x, z)};
}
function rectangle(x, z, halfX, halfZ, yaw, label) {
  requireShape([x, z, halfX, halfZ, yaw].every(finite) && halfX > 0 && halfZ > 0, label);
  const cos = Math.cos(yaw), sin = Math.sin(yaw);
  return polygon([[-halfX, -halfZ], [halfX, -halfZ], [halfX, halfZ], [-halfX, halfZ]]
    .map(([a, b]) => ({x: x + a * cos + b * sin, z: z - a * sin + b * cos})), label);
}
function foundationShape(f, label) {
  if (f.shape === 'polygon') return polygon(f.points, label);
  if (f.shape !== 'ellipse') return rectangle(f.x, f.z, f.halfX, f.halfZ, f.rotationY ?? f.rotation?.y ?? 0, label);
  const {x, z, halfX: a, halfZ: b} = f;
  requireShape([x, z, a, b].every(finite) && a > 0 && b > 0, label);
  return {minX: x - a, maxX: x + a, minZ: z - b, maxZ: z + b, distance(px, pz) {
    const u = Math.abs(px - x), v = Math.abs(pz - z);
    if ((u / a) ** 2 + (v / b) ** 2 <= 1) return 0;
    // Closest point on the ellipse, rather than an expanded bounding box.
    let low = 0, high = Math.max(Math.hypot(a * u, b * v), a * a, b * b);
    for (let i = 0; i < 60; i++) {
      const t = (low + high) / 2;
      if ((a * u / (t + a * a)) ** 2 + (b * v / (t + b * b)) ** 2 > 1) low = t;
      else high = t;
    }
    return Math.hypot(u - a * a * u / (high + a * a), v - b * b * v / (high + b * b));
  }};
}
function isResource(o) { return !!(o?.resourceType || o?.resource || o?.tags?.includes('resource')); }
function nativeOrFloor(o) {
  const tags = o.tags || [];
  return o.nativeSupport === true || o.nativeRoot === true || o.role === 'structure' || o.role === 'building'
    || ['roadTile', 'concreteSlab', 'metalFloor'].includes(o.model)
    || tags.some(t => ['floor', 'foundation', 'city-building'].includes(t));
}

function createResourceGroundPolicy({profile = {}, definition = {}, isWaterAt} = {}) {
  profile = profile || {};
  definition = definition || {};
  requireShape(typeof isWaterAt === 'function', 'water predicate required');
  const width = profile.width ?? definition.map?.width, depth = profile.depth ?? definition.map?.depth;
  const objects = new Map((definition.objects || []).map(o => [o.id, o]));
  const placements = new Map((profile.placements || []).map(p => [p.id, p]));
  const masks = [];
  const add = (shape, reason, owner = null) => masks.push({...shape, reason, owner});
  for (const f of profile.foundations || []) {
    const id = f.id || f.worldKey || 'unnamed';
    const dam = /(?:^|_)stvor_dam_(?:body|abutment)(?:_|$)/.test(id);
    // nativePadSupport alone also describes real soil benches and is NOT a
    // concrete marker. A broad site base is likewise still natural soil.
    if (!dam && f.urbanSupport !== true && f.nativeRoot !== true) continue;
    const owner = !f.foreign && (f.resourceObjectId || (isResource(objects.get(f.objectId)) ? f.objectId : null));
    add(foundationShape(f, id), (dam ? 'dam:' : 'native-foundation:') + id, dam ? null : owner);
  }
  const addRoute = (route, kind, segmentAllowed = () => true) => {
    const points = route.points?.length >= 2 ? route.points : [route.a, route.b];
    requireShape(points.length >= 2 && points.every(point) && finite(route.halfWidth) && route.halfWidth > 0, route.id || kind);
    for (let i = 1; i < points.length; i++) {
      if (!segmentAllowed(points[i - 1], points[i])) continue;
      const a = {...points[i - 1]}, b = {...points[i]}, w = route.halfWidth;
      add({minX: Math.min(a.x, b.x) - w, maxX: Math.max(a.x, b.x) + w,
        minZ: Math.min(a.z, b.z) - w, maxZ: Math.max(a.z, b.z) + w,
        distance: (x, z) => Math.max(0, segmentDistance(x, z, a, b) - w)}, kind + ':' + (route.id || 'unnamed'));
    }
  };
  for (const b of profile.bridges || []) addRoute(b, 'bridge');
  const railRoads = new Set((profile.railInfrastructure || []).map(r => r.sourceRoadId).filter(Boolean));
  for (const r of profile.roads || []) {
    if (r.type === 'pipeline' || r.blocked || (r.type === 'railway' && railRoads.has(r.id))) continue;
    // Graded corridors can include broad natural-soil shoulders. Only the
    // actual authored road controls and pavement width reserve this footprint.
    addRoute(r, 'road');
  }
  for (const r of profile.railInfrastructure || []) {
    // Closed underground spans do not occupy the natural soil above them.
    // Actual roof/portal bodies remain forbidden through native object masks.
    addRoute(r, 'rail', (a, b) => !(a.kind === 'tunnel' && b.kind === 'tunnel'));
  }
  for (const o of objects.values()) {
    const placement = placements.get(o.id);
    if (placement?.remove === true || !nativeOrFloor(o)) continue;
    const pos = placement || o.surfacePlacement || o.position;
    const footprint = o.footprint;
    requireShape(point(pos) && footprint && finite(footprint.x) && finite(footprint.z), o.id);
    // Authored footprints already contain imported dimensions. Never multiply
    // them by model scale again or derive them from an unmeasured collider.
    const owner = isResource(o) ? o.id : null;
    add(rectangle(pos.x, pos.z, footprint.x / 2, footprint.z / 2, o.rotation?.y || 0, o.id), 'native-object:' + o.id, owner);
  }
  for (const plot of definition.cityPlan?.plots || []) {
    requireShape([width, depth, plot.tx, plot.tz, plot.half].every(finite) && width > 0 && depth > 0 && plot.half >= 0, 'city plot ' + plot.id);
    // city-builder uses 2 m tiles; half counts tile centres, including both
    // outer tiles. Open plots carry the same complete paved floor as built ones.
    add(rectangle((plot.tx + .5) * 2 - width / 2, (plot.tz + .5) * 2 - depth / 2,
      (plot.half + .5) * 2, (plot.half + .5) * 2, 0, plot.id), 'city-plot:' + plot.id);
  }

  // Per-policy spatial cache contains only immutable construction footprints;
  // resource IDs/HP/respawns are never captured or exempted by a previous query.
  const cells = new Map(), large = [], cellSize = 16;
  for (const m of masks) {
    const x0 = Math.floor(m.minX / cellSize), x1 = Math.floor(m.maxX / cellSize);
    const z0 = Math.floor(m.minZ / cellSize), z1 = Math.floor(m.maxZ / cellSize);
    if ((x1 - x0 + 1) * (z1 - z0 + 1) > 4096) { large.push(m); continue; }
    for (let x = x0; x <= x1; x++) for (let z = z0; z <= z1; z++) {
      const key = x + ',' + z;
      if (!cells.has(key)) cells.set(key, []);
      cells.get(key).push(m);
    }
  }
  return {reason(x, z, radius = .8, {objectId, allowOwnFooting = true} = {}) {
    if (![x, z, radius].every(finite) || radius < 0) return 'invalid-position';
    if ((finite(width) && Math.abs(x) + radius > width / 2 + EPS)
      || (finite(depth) && Math.abs(z) + radius > depth / 2 + EPS)) return 'outside-ground';
    const candidates = new Set(large);
    const x0 = Math.floor((x - radius) / cellSize), x1 = Math.floor((x + radius) / cellSize);
    const z0 = Math.floor((z - radius) / cellSize), z1 = Math.floor((z + radius) / cellSize);
    if ((x1 - x0 + 1) * (z1 - z0 + 1) > 4096) for (const m of masks) candidates.add(m);
    else for (let ix = x0; ix <= x1; ix++) for (let iz = z0; iz <= z1; iz++)
      for (const m of cells.get(ix + ',' + iz) || []) candidates.add(m);
    for (const m of candidates) {
      if (objectId && allowOwnFooting && m.owner === objectId) continue;
      if (x + radius < m.minX - EPS || x - radius > m.maxX + EPS || z + radius < m.minZ - EPS || z - radius > m.maxZ + EPS) continue;
      if (m.distance(x, z) <= radius + EPS) return m.reason;
    }
    return isWaterAt(x, z, radius) ? 'water' : null;
  }};
}

module.exports = {createResourceGroundPolicy};
