'use strict';

// Offline authored habitat planning; no writes and no per-frame dependency.
const path = require('node:path');
const {createWaterTriangleIndex,continuousNativeSupport,continuousNativeWaterContact}=require('./sector-ecological-native-support');
const repositoryRoot = path.resolve(__dirname, '../..');
const round = n => Number(n.toFixed(5));
const compare = (a, b) => a < b ? -1 : a > b ? 1 : 0;
const dependencies = new Map();
// Explicit native plant allowlist; barrels/wrecks must not be pruned as plants.
// Extending this list requires reviewing a real asset's role and footprint.
const terrestrialModels = new Set(['dryBush', 'deadTreeA', 'deadTreeB', 'deadTreeC']);
function deps(repoRoot) {
  const root = path.resolve(repoRoot);
  if (!dependencies.has(root)) dependencies.set(root, {
    surface: require(path.join(root, 'src/server/sector-surface')),
    mesh: require(path.join(root, 'src/server/sector-mesh-patches')),
    lattice: require(path.join(root, 'src/server/sector-ground-lattice')),
    placement: require(path.join(root, 'tools/lib/sector-placement')),
    clearance: require(path.join(root, 'tools/lib/sector-visual-clearance')),
    authoredObjectState: require(path.join(root, 'src/server/authored-object-state'))
  });
  return dependencies.get(root);
}
function random(seed) {
  let state = 2166136261;
  for (const c of seed) state = Math.imul(state ^ c.charCodeAt(0), 16777619) >>> 0;
  return () => {
    state = (state + 0x6D2B79F5) >>> 0;
    let x = state; x = Math.imul(x ^ x >>> 15, x | 1);
    x ^= x + Math.imul(x ^ x >>> 7, x | 61);
    return ((x ^ x >>> 14) >>> 0) / 4294967296;
  };
}
function contains(area, x, z) {
  if (area.points) {
    let inside = false;
    for (let i = 0, j = area.points.length - 1; i < area.points.length; j = i++) {
      const a = area.points[i], b = area.points[j];
      if ((a.z > z) !== (b.z > z) && x < (b.x - a.x) * (z - a.z) / (b.z - a.z) + a.x) inside = !inside;
    }
    return inside;
  }
  return x >= area.minX && x <= area.maxX && z >= area.minZ && z <= area.maxZ;
}
function areaIntersectsBox(area, box) {
  const minX = box.cx - box.halfX, maxX = box.cx + box.halfX;
  const minZ = box.cz - box.halfZ, maxZ = box.cz + box.halfZ;
  if (!area.points) return area.minX <= maxX && area.maxX >= minX && area.minZ <= maxZ && area.maxZ >= minZ;
  if ([[minX, minZ], [maxX, minZ], [maxX, maxZ], [minX, maxZ]].some(([x, z]) => contains(area, x, z))) return true;
  for (let i = 0; i < area.points.length; i++) {
    const a = area.points[i], b = area.points[(i + 1) % area.points.length];
    if (a.x >= minX && a.x <= maxX && a.z >= minZ && a.z <= maxZ) return true;
    let low = 0, high = 1;
    for (const [start, delta, min, max] of [[a.x, b.x - a.x, minX, maxX], [a.z, b.z - a.z, minZ, maxZ]]) {
      if (Math.abs(delta) < 1e-12) {if (start < min || start > max) {low = 1; high = 0; break;} continue;}
      const u = (min - start) / delta, v = (max - start) / delta;
      low = Math.max(low, Math.min(u, v)); high = Math.min(high, Math.max(u, v));
    }
    if (low <= high) return true;
  }
  return false;
}
function nearFoundation(f, x, z, radius) {
  if (f.shape === 'ellipse') return Math.hypot((x - f.x) / (f.halfX + radius), (z - f.z) / (f.halfZ + radius)) <= 1;
  if (f.points) return contains(f, x, z) || f.points.some((a, i) => {
    const b = f.points[(i + 1) % f.points.length], dx = b.x - a.x, dz = b.z - a.z;
    const t = Math.max(0, Math.min(1, ((x - a.x) * dx + (z - a.z) * dz) / (dx * dx + dz * dz || 1)));
    return Math.hypot(x - a.x - dx * t, z - a.z - dz * t) <= radius;
  });
  return Math.abs(x - f.x) <= f.halfX + radius && Math.abs(z - f.z) <= f.halfZ + radius;
}

/** Native supporting triangles, including retained shore patches/canonical lattice.
 * Does not substitute a continuous field derivative for actual triangle slope.
 * Callers with a just-baked mesh may provide options.sampleSurface instead.
 */
function createGroundSampler(profile, field, options = {}) {
  const {surface, mesh, lattice} = deps(options.repoRoot || repositoryRoot);
  const n = profile.terrainSegments === 256 ? 256 : 128, cache = new Map();
  function vertex(ix, iz) {
    const key = ix + iz * (n + 1);
    if (cache.has(key)) return cache.get(key);
    if (lattice.active(profile)) {
      const value = lattice.regularVertex(profile, ix, iz); cache.set(key, value); return value;
    }
    const z = (iz / n - .5) * profile.depth; let x = (ix / n - .5) * profile.width;
    if (ix > 0 && ix < n) {
      let closest = profile.width / n / 2;
      const edges = Math.abs(Math.abs(z) - profile.depth / 2) < .0001 ? profile.waterEdges : profile.visibleShore;
      for (const edge of edges || []) {
        if (Math.abs(edge.b.z - edge.a.z) < 1e-6 || z < Math.min(edge.a.z, edge.b.z) - .0001 || z > Math.max(edge.a.z, edge.b.z) + .0001) continue;
        const bank = edge.a.x + (edge.b.x - edge.a.x) * (z - edge.a.z) / (edge.b.z - edge.a.z);
        if (Math.abs(bank - x) < closest) {closest = Math.abs(bank - x); x = bank;}
      }
    }
    const floor = surface.groundHeight(profile, field, x, z, false);
    const roof = profile.railInfrastructure?.length && !surface.bridgeAt(profile, x, z)
      ? surface.groundHeight(profile, field, x, z, true) : floor;
    const value = {x, z, h: Math.fround((roof > floor + 1 ? roof : floor))};
    cache.set(key, value); return value;
  }
  const sampler = (x, z) => mesh.sample(profile, x, z, vertex);
  // Same exact cached native vertex provider as point samples, including F32
  // lattice and stitched/refined patches. The caller clips these real triangles.
  sampler.trianglesInBox = box => mesh.groundTrianglesInBox(profile, box.minX, box.minZ, box.maxX, box.maxZ, vertex);
  sampler.supportCapability = 'indexed-native-triangle-footprint-v1';
  sampler.waterTrianglesInBox = createWaterTriangleIndex(profile);
  sampler.waterCapability = 'indexed-native-source-water-intersection-v1';
  return sampler;
}

/** Groups supplied by the agreed habitat map, not inferred from the zone name.
 * group = {id, habitat, models, center:{x,z}, radius, spacing,
 *   maxSlopeDegrees, maxPlants?, attempts?, areas?, forbiddenAreas?,
 *   shoreDistanceRange?, heightAboveWaterRange?, allowFoundationIds?,
 *   shape?:{halfX,halfZ,headingRadians}, rootHeightTolerance?}
 * Only existing optional terrestrial plant rows whose model is explicitly in
 * groups are considered. Resource/quest/container/interactive rows and props
 * are never edited. Output is directly compatible with profile.placements.
 */
function planHabitatPlacements(profile, field, definition, groups, options = {}) {
  const {surface, placement, clearance, authoredObjectState} = deps(options.repoRoot || repositoryRoot);
  const seen = new Set();
  groups = groups.map(group => {
    if (!group.id || seen.has(group.id) || !group.habitat || !group.models?.length || !group.models.every(model => terrestrialModels.has(model))
      || !Number.isFinite(group.center?.x) || !Number.isFinite(group.center?.z)
      || !(group.radius > 0) || !(group.spacing >= 0)
      || !Number.isFinite(group.maxSlopeDegrees) || group.maxSlopeDegrees < 0 || group.maxSlopeDegrees >= 90)
      throw new Error('Invalid/duplicate habitat group ' + group.id);
    seen.add(group.id);
    if (group.maxPlants !== undefined && (!Number.isInteger(group.maxPlants) || group.maxPlants < 0)) throw new Error('Invalid group capacity ' + group.id);
    if (group.shoreDistanceRange && (!group.shoreDistanceRange.every(Number.isFinite) || group.shoreDistanceRange.length !== 2 || group.shoreDistanceRange[0] < 0 || group.shoreDistanceRange[1] < group.shoreDistanceRange[0])) throw new Error('Invalid shore range ' + group.id);
    if (group.heightAboveWaterRange && (group.heightAboveWaterRange.length !== 2 || !group.heightAboveWaterRange.every(Number.isFinite) || group.heightAboveWaterRange[0] < 0 || group.heightAboveWaterRange[1] < group.heightAboveWaterRange[0])) throw new Error('Invalid dry-bank elevation range ' + group.id);
    if (group.shape && (!(group.shape.halfX > 0) || !(group.shape.halfZ > 0) || !Number.isFinite(group.shape.headingRadians))) throw new Error('Invalid habitat shape ' + group.id);
    return {...group, models: [...group.models]};
  }).sort((a, b) => compare(a.id, b.id));
  const ids = new Set(), rows = definition.objects || [];
  for (const row of rows) {if (!row.id || ids.has(row.id)) throw new Error('Invalid/duplicate object ID ' + row.id); ids.add(row.id);}
  const modelSet = new Set(groups.flatMap(group => group.models));
  const containers = new Set((definition.containers || []).map(row => row.visualObjectId).filter(Boolean));
  const selected = rows.filter(row => !authoredObjectState.isRetiredUrbanScenery(row) && modelSet.has(row.model) && row.position && placement.optionalScatter(row, containers))
    .sort((a, b) => compare(a.id, b.id));
  const selectedIds = new Set(selected.map(row => row.id));
  const visual = options.visualClearance || clearance.visualClearance(profile, field, definition);
  const sample = options.sampleSurface || createGroundSampler(profile, field, options);
  const previous = new Map((profile.placements || []).map(row => [row.id, row]));
  const original = row => row.surfaceSourcePosition || row.position;
  const effective = row => {
    const change = previous.get(row.id);
    return change && !change.remove ? {...original(row), ...change} : row.surfacePlacement || original(row);
  };
  const missingNativeShapes=new Set();
  function shape(row, x, z) {
    const bounds = visual.bounds.get(row.id);
    if(!bounds||![bounds.halfX,bounds.halfZ,bounds.centerX??0,bounds.centerZ??0].every(Number.isFinite)||bounds.halfX<=0||bounds.halfZ<=0){missingNativeShapes.add(row.id);return null;}
    const halfX = bounds.halfX;
    const halfZ = bounds.halfZ;
    const cx = x + (bounds?.centerX || 0), cz = z + (bounds?.centerZ || 0);
    return {halfX, halfZ, cx, cz, radius: Math.hypot(halfX, halfZ)};
  }
  // All other decoration/protected resources remain obstacles at their effective
  // placements. These rows are not changed or retyped by this planner.
  const occupied = rows.filter(row => !authoredObjectState.isRetiredUrbanScenery(row) && row.position && row.role !== 'terrain' && !row.entity && !selectedIds.has(row.id) && !previous.get(row.id)?.remove)
    .map(row => {const at = effective(row); return shape(row, at.x, at.z);}).filter(Boolean);
  const placed = [], changes = [], membership = [], diagnostics = [], counts = new Map();
  const shoreEdges = options.shoreEdges || profile.physicalShore || [];
  const reasonCounts = {};
  const reject = reason => {reasonCounts[reason] = (reasonCounts[reason] || 0) + 1; return reason;};

  const supportCache=new Map();
  function footprintProof(box){const b={minX:box.cx-box.halfX,maxX:box.cx+box.halfX,minZ:box.cz-box.halfZ,maxZ:box.cz+box.halfZ},key=[b.minX,b.maxX,b.minZ,b.maxZ].join(',');if(supportCache.has(key))return supportCache.get(key);
    let result;
    if(sample.supportCapability!=='indexed-native-triangle-footprint-v1'||typeof sample.trianglesInBox!=='function')result={complete:false,reason:'missing-indexed-native-capability'};
    else {const triangles=sample.trianglesInBox(b);result=continuousNativeSupport(triangles,b);if(result.complete)result.water=sample.waterCapability==='indexed-native-source-water-intersection-v1'&&typeof sample.waterTrianglesInBox==='function'?continuousNativeWaterContact(triangles,sample.waterTrianglesInBox(b),b,.02*profile.gain/160):{complete:false,reason:'missing-source-water-capability'};}
    supportCache.set(key,result);return result;
  }
  function valid(row, x, z, group) {
    const box = shape(row, x, z);if(!box)return reject('unknown-native-envelope');const radius = box.radius;
    if (Math.abs(box.cx) + box.halfX > profile.width / 2 - (options.edgeMargin ?? 2)
      || Math.abs(box.cz) + box.halfZ > profile.depth / 2 - (options.edgeMargin ?? 2)) return reject('sector-boundary');
    const points = [{x, z}];
    for (const dx of [-box.halfX, 0, box.halfX]) for (const dz of [-box.halfZ, 0, box.halfZ]) points.push({x: box.cx + dx, z: box.cz + dz});
    if (group.areas?.length && points.some(q => !group.areas.some(area => contains(area, q.x, q.z)))) return reject('outside-habitat');
    if ([...(group.forbiddenAreas || []), ...(options.forbiddenAreas || [])].some(area => areaIntersectsBox(area, box))) return reject('functional-area');
    if (surface.isWaterAt(profile, box.cx, box.cz, radius, field) || visual.wet(row, x, z)) return reject('water');
    if (surface.bridgeAt(profile, box.cx, box.cz, radius)) return reject('bridge');
    if (placement.routeDistance(profile, box.cx, box.cz) < radius + .8 || visual.blocked(row, x, z)) return reject('path-or-structure');
    for (const route of profile.railInfrastructure || []) for (let i = 1; i < route.points.length; i++) {
      const a = route.points[i - 1], b = route.points[i];
      if (a.kind === 'tunnel' && b.kind === 'tunnel') continue;
      if (surface.segmentDistance(box.cx, box.cz, a, b).distance < route.halfWidth + radius + .8) return reject('railway');
    }
    const allow = new Set(group.allowFoundationIds || []);
    if ((profile.foundations || []).some(f => !allow.has(f.id) && nearFoundation(f, box.cx, box.cz, radius))) return reject('maintained-foundation');
    if (occupied.some(q => Math.abs(q.cx - box.cx) < q.halfX + box.halfX + .3 && Math.abs(q.cz - box.cz) < q.halfZ + box.halfZ + .3)) return reject('prop-or-resource');
    if (placed.some(q => Math.hypot(q.x - x, q.z - z) < Math.max(group.spacing, q.spacing, radius + q.radius))) return reject('group-spacing');
    if (group.shoreDistanceRange) {
      if (!shoreEdges.length) return reject('missing-physical-shore');
      const distance = Math.min(...shoreEdges.map(edge => surface.segmentDistance(box.cx, box.cz, edge.a, edge.b).distance));
      if (distance < group.shoreDistanceRange[0] + radius || distance > group.shoreDistanceRange[1] - radius) return reject('shore-habitat');
    }
    const complete=footprintProof(box);
    if(!complete.complete)return reject('unknown-native-support:'+complete.reason);
    if(!complete.water.complete)return reject('unknown-native-water:'+complete.water.reason);
    if(complete.water.wet)return reject('native-water-footprint');
    const slopeLimit = Math.tan(group.maxSlopeDegrees * Math.PI / 180), heights = [];
    if(complete.maxSlope>slopeLimit)return reject('slope');
    for (const q of points) {
      const support = sample(q.x, q.z);
      if (!support || !Number.isFinite(support.height) || !Number.isFinite(support.slope)) return reject('unknown-point-support');
      if (support.slope > slopeLimit) return reject('slope');
      const water = surface.waterAt(profile, q.x, q.z);
      if (water.inside && support.height < water.height + .02 * profile.gain / 160) return reject('native-water');
      heights.push(support.height);
    }
    if (group.heightAboveWaterRange) {
      const water = surface.waterAt(profile, x, z);
      if (!Number.isFinite(water.distance)) return reject('missing-water-level');
      const height = heights[0] - water.height;
      if (height < group.heightAboveWaterRange[0] || height > group.heightAboveWaterRange[1]) return reject('dry-bank-elevation');
    }
    if (group.rootHeightTolerance !== undefined && Math.max(Math.abs(complete.minHeight-heights[0]),Math.abs(complete.maxHeight-heights[0])) > group.rootHeightTolerance) return reject('root-support');
    return {height: heights[0], radius};
  }
  const held=new Map();
  for (const row of selected) {
    const source = original(row);let unknown=[];
    const current=effective(row),currentShape=shape(row,current.x,current.z),initial=currentShape&&footprintProof(currentShape);
    if(!initial||!initial.complete||!initial.water?.complete){held.set(row.id,[{x:current.x,z:current.z,reason:!currentShape?'unknown-native-envelope':!initial.complete?'unknown-native-support:'+initial.reason:'unknown-native-water:'+initial.water.reason}]);diagnostics.push({id:row.id,reason:'hold-unknown-original-native-proof',candidates:held.get(row.id)});continue;}
    const candidates = groups.filter(group => group.models.includes(row.model))
      .sort((a, b) => Math.hypot(a.center.x - source.x, a.center.z - source.z) - Math.hypot(b.center.x - source.x, b.center.z - source.z) || compare(a.id, b.id));
    let chosen = null;
    for (const group of candidates) {
      if ((counts.get(group.id) || 0) >= (group.maxPlants ?? Infinity)) continue;
      const rng = random(`${profile.zoneId}|${group.habitat}|${group.id}|${row.id}|${group.seed ?? 0}`);
      const attempts = Math.min(256, Math.max(1, Math.trunc(group.attempts ?? 64)));
      for (let i = 0; i < attempts; i++) {
        // A triangular radius distribution gives a dense group core and sparse edge.
        const angle = rng() * Math.PI * 2, r = (rng() + rng()) / 2;
        const u = Math.cos(angle) * r * (group.shape?.halfX ?? group.radius);
        const v = Math.sin(angle) * r * (group.shape?.halfZ ?? group.radius);
        const turn = group.shape?.headingRadians || 0;
        const x = round(group.center.x + Math.cos(turn) * u - Math.sin(turn) * v);
        const z = round(group.center.z + Math.sin(turn) * u + Math.cos(turn) * v);
        const supported = valid(row, x, z, group);
        if (typeof supported === 'string') {if(supported.startsWith('unknown-')||supported.startsWith('missing-')){if(unknown.length<8)unknown.push({x,z,reason:supported});}continue;}
        chosen = {id: row.id, x, z};
        placed.push({x, z, spacing: group.spacing, radius: supported.radius});
        counts.set(group.id, (counts.get(group.id) || 0) + 1);
        membership.push({id: row.id, groupId: group.id, habitat: group.habitat,
          x, z, supportHeight: round(supported.height)});
        break;
      }
      if (chosen) break;
    }
    if(!chosen&&unknown.length){held.set(row.id,unknown);diagnostics.push({id:row.id,reason:'hold-unknown-native-relocation-proof',candidates:unknown});continue;}
    changes.push(chosen || {id: row.id, remove: true});
    if (!chosen) diagnostics.push({id: row.id, reason: 'no-suitable-group-space'});
  }
  if(missingNativeShapes.size||held.size)return{blocked:true,placements:structuredClone(profile.placements||[]),membership:[],diagnostics:[...diagnostics,...[...missingNativeShapes].sort(compare).map(id=>({id,reason:'hold-missing-native-envelope'}))],statistics:{selected:selected.length,placed:0,omitted:0,held:new Set([...missingNativeShapes,...held.keys()]).size,rejectedCandidates:reasonCounts}};
  return {placements: changes, membership, diagnostics,
    statistics: {selected: selected.length, placed: membership.length, omitted: diagnostics.length,
      groups: groups.map(g => ({id: g.id, habitat: g.habitat, center: {...g.center},
        ...(g.shape ? {shape: {...g.shape}} : {}), planted: counts.get(g.id) || 0})), rejectedCandidates: reasonCounts}};
}
function mergeHabitatPlacements(existing, plan) {
  if(plan.blocked)throw new Error('Authored habitat native proof HOLD: '+plan.diagnostics.filter(d=>d.reason.startsWith('hold-')).map(d=>d.id).join(','));
  const merged = new Map((existing || []).map(row => [row.id, row]));
  for (const change of plan.placements) merged.set(change.id, change);
  return [...merged.values()].sort((a, b) => compare(a.id, b.id));
}
module.exports = {planHabitatPlacements, mergeHabitatPlacements, createGroundSampler};
