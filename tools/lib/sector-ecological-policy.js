'use strict';
const sourceConduits=require('./sector-native-conduit-interfaces');
const municipalGeometry=require('./sector-native-municipal-geometry');
const {isRetiredUrbanScenery}=require('../../src/server/authored-object-state');
const {matches:pavingSurfaceMatches}=require('./sector-native-paving-surface');

// Generation-only ecology. This module does not mutate geometry, source rows or
// runtime state, and performs no path search. The caller supplies actual native
// triangle sampling and masks adapted once into this profile's local XZ/H frame.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const {optionalScatter} = require('./sector-placement');
const {continuousNativeSupport,continuousNativeWaterContact} = require('./sector-ecological-native-support');
const {resolveBase:standingBase}=require('../import-standing-resource-support');
const SHA = /^[a-f0-9]{64}$/;
const PLANTS = new Set(['dryBush', 'deadTreeA', 'deadTreeB', 'deadTreeC']);
const PROPS = new Set(['carWreck', 'tireStack', 'cargoStack', 'rustBarrelV1', 'barrelCluster', 'perimeterDebris', 'asphaltSlab', 'watchPost', 'storageLeanTo', 'workshopBench']);
const LAYERS = new Set(['ground-auto', 'ground-rail', 'rail-tunnel', 'rail-viaduct', 'auto-deck', 'foot-deck', 'utility']);
const PROOFS = new Set(['geometry-solved', 'native-confirmed']);
const COMMUNITIES = {
  'dry-scrub': {models: ['dryBush'], slope: 35, spacing: 3, density: .35},
  'dry-woodland-remnant': {models: ['dryBush', 'deadTreeA', 'deadTreeB', 'deadTreeC'], slope: 28, spacing: 5, density: .25},
  'dry-bank-scrub': {models: ['dryBush'], slope: 28, spacing: 3, density: .25},
  'wet-margin': {models: [], missing: ['reviewed moisture-compatible terrestrial native plant']},
  'open-rock': {models: []}, 'maintained': {models: []}
};
const cmp = (a, b) => a < b ? -1 : a > b ? 1 : 0;
const round = n => Number(n.toFixed(5));
function canonical(value) {
  if (Array.isArray(value)) return value.map(canonical);
  if (value && typeof value === 'object') return Object.fromEntries(Object.keys(value).sort().map(k => [k, canonical(value[k])]));
  return value;
}
const hash = value => crypto.createHash('sha256').update(JSON.stringify(canonical(value))).digest('hex');
function finite(n) {return typeof n === 'number' && Number.isFinite(n);}
function ring(area) {return area.points || [{x: area.minX, z: area.minZ}, {x: area.maxX, z: area.minZ}, {x: area.maxX, z: area.maxZ}, {x: area.minX, z: area.maxZ}];}
function validateArea(area) {
  assert(area && typeof area === 'object', 'Missing ecological area');
  if (area.points) assert(area.points.length >= 3 && area.points.every(p => finite(p.x) && finite(p.z)), 'Invalid ecological polygon');
  else assert([area.minX, area.maxX, area.minZ, area.maxZ].every(finite) && area.minX < area.maxX && area.minZ < area.maxZ, 'Invalid ecological box');
  for (const hole of area.holes || []) validateArea({points: hole});
  const points = ring(area), twiceArea = points.reduce((n, a, i) => {const b = points[(i + 1) % points.length]; return n + a.x * b.z - b.x * a.z;}, 0);
  assert(Math.abs(twiceArea) > 1e-9, 'Zero-area ecological polygon');
  if (area.minH !== undefined || area.maxH !== undefined) assert(finite(area.minH) && finite(area.maxH) && area.minH <= area.maxH, 'Invalid ecological height interval');
}
function inRing(points, x, z) {
  let inside = false;
  for (let i = 0, j = points.length - 1; i < points.length; j = i++) {
    const a = points[i], b = points[j], cross = (x - a.x) * (b.z - a.z) - (z - a.z) * (b.x - a.x);
    if (Math.abs(cross) < 1e-9 && x >= Math.min(a.x, b.x) - 1e-9 && x <= Math.max(a.x, b.x) + 1e-9 && z >= Math.min(a.z, b.z) - 1e-9 && z <= Math.max(a.z, b.z) + 1e-9) return true;
    if ((a.z > z) !== (b.z > z) && x < (b.x - a.x) * (z - a.z) / (b.z - a.z) + a.x) inside = !inside;
  }
  return inside;
}
function contains(area, x, z) {return inRing(ring(area), x, z) && !(area.holes || []).some(h => inRing(h, x, z));}
function segmentBox(a, b, box, inset = 0) {
  let lo = 0, hi = 1;
  for (const [start, delta, min, max] of [[a.x, b.x - a.x, box.minX + inset, box.maxX - inset], [a.z, b.z - a.z, box.minZ + inset, box.maxZ - inset]]) {
    if (min > max) return false;
    if (Math.abs(delta) < 1e-12) {if (start < min || start > max) return false; continue;}
    const s = (min - start) / delta, t = (max - start) / delta;
    lo = Math.max(lo, Math.min(s, t)); hi = Math.min(hi, Math.max(s, t));
  }
  return lo <= hi;
}
function boundaryHits(area, box, inset = 0) {
  return [ring(area), ...(area.holes || [])].some(points => points.some((a, i) => segmentBox(a, points[(i + 1) % points.length], box, inset)));
}
function corners(box) {return [[box.minX, box.minZ], [box.maxX, box.minZ], [box.maxX, box.maxZ], [box.minX, box.maxZ]];}
function intersects(area, box) {return corners(box).some(([x, z]) => contains(area, x, z)) || boundaryHits(area, box);}
function contained(area, box) {return corners(box).every(([x, z]) => contains(area, x, z)) && !boundaryHits(area, box, 1e-7);}
function areasOverlap(a,b){
  if(ring(a).some(p=>contains(b,p.x,p.z))||ring(b).some(p=>contains(a,p.x,p.z)))return true;
  const cross=(p,q,r)=>(q.x-p.x)*(r.z-p.z)-(q.z-p.z)*(r.x-p.x);
  const on=(p,q,r)=>Math.abs(cross(p,q,r))<1e-9&&r.x>=Math.min(p.x,q.x)-1e-9&&r.x<=Math.max(p.x,q.x)+1e-9&&r.z>=Math.min(p.z,q.z)-1e-9&&r.z<=Math.max(p.z,q.z)+1e-9;
  return [ring(a),...(a.holes||[])].some(ar=>[ring(b),...(b.holes||[])].some(br=>ar.some((p,i)=>br.some((r,j)=>{
    const q=ar[(i+1)%ar.length],s=br[(j+1)%br.length],u=cross(p,q,r),v=cross(p,q,s),w=cross(r,s,p),t=cross(r,s,q);
    return u*v<0&&w*t<0||on(p,q,r)||on(p,q,s)||on(r,s,p)||on(r,s,q);
  }))));
}
function areaBounds(area) {
  const points = ring(area); return {minX: Math.min(...points.map(p => p.x)), maxX: Math.max(...points.map(p => p.x)), minZ: Math.min(...points.map(p => p.z)), maxZ: Math.max(...points.map(p => p.z))};
}
function areaSize(area) {
  const size = points => Math.abs(points.reduce((sum, a, i) => {const b = points[(i + 1) % points.length]; return sum + a.x * b.z - b.x * a.z;}, 0)) / 2;
  return Math.max(0, size(ring(area)) - (area.holes || []).reduce((sum, h) => sum + size(h), 0));
}
function boxesOverlap(a, b) {return a.minX < b.maxX && a.maxX > b.minX && a.minZ < b.maxZ && a.maxZ > b.minZ;}
function heightOverlap(a, b) {return a.minH <= b.maxH && a.maxH >= b.minH;}
function asList(value) {return value === undefined ? [] : Array.isArray(value) ? value : [value];}
function boundFor(context, id) {return context.nativeBounds instanceof Map ? context.nativeBounds.get(id) : context.nativeBounds?.[id];}
function runtimeBodyFor(c,row){const body=c.runtimeActorBodies instanceof Map?c.runtimeActorBodies.get(row.id):undefined;
  if(!body)return null;
  assert(row.entity?.kind==='npc'&&row.model===body.model&&body.classification==='runtime-actor-body'
    &&body.scaleProof==='actual-authoritative-city-snapshot'&&body.visualBoundsMeasured===false&&SHA.test(body.sourceObjectsFingerprint||''),'Unverified runtime body class');
  assert(boundsValid(body.bounds),'Malformed measured runtime body');return body;
}
function nonRenderedAnchorFor(c,row){const h=c.nonRenderedAnchors instanceof Map?c.nonRenderedAnchors.get(row.id):undefined;
  if(!h)return null;
  assert(row.role==='anomaly'&&!row.entity&&row.model===h.model&&h.classification==='nonrendered-anomaly-anchor'
    &&h.rendererCount===0&&h.visualBoundsMeasured===false&&h.heightExtentMeasured===false&&h.radius>0&&SHA.test(h.sourceObjectsFingerprint||''),'Unverified nonrendered anchor class');
  validateArea(h.area);return h;
}
function boundsValid(b) {return b && [b.centerX ?? 0, b.centerZ ?? 0, b.halfX, b.halfZ, b.minY, b.maxY].every(finite) && b.halfX > 0 && b.halfZ > 0 && b.minY <= b.maxY;}
function localUnits(context) {return context.geography.terrainUnits.filter(u => u.zoneId === context.profile.zoneId).sort((a, b) => cmp(a.id, b.id));}
function localRoads(context) {return context.roads.corridors.filter(r => r.ownerZone === context.profile.zoneId).sort((a, b) => cmp(a.routeId, b.routeId));}
function localAreas(areas, zoneId) {return (areas || []).filter(a => a.zoneId === undefined || a.zoneId === zoneId);}
function validateContext(c) {
  assert(typeof c?.profile?.zoneId === 'string' && finite(c.profile.width) && c.profile.width > 0 && finite(c.profile.depth) && c.profile.depth > 0, 'Missing profile frame');
  assert(SHA.test(c.sourceGeometrySHA256 || '') && SHA.test(c.surfaceFingerprint || '') && SHA.test(c.nativeAssetFingerprint || ''), 'Missing actual geometry/surface/native-asset fingerprint');
  assert.equal(c.geography?.schema, 'roa.ecologicalGeography.v1'); assert.equal(c.roads?.schema, 'roa.ecologicalRoadMask.v1');
  assert.equal(c.geography.sourceGeometrySHA256, c.sourceGeometrySHA256, 'Stale geography geometry');
  assert.equal(c.roads.sourceGeometrySHA256, c.sourceGeometrySHA256, 'Stale road geometry');
  assert(Array.isArray(c.geography.terrainUnits) && Array.isArray(c.roads.corridors), 'Missing Geo/Road mask collections');
  assert(typeof c.sampleSurface === 'function', 'Actual native ground sampler is required');
  if (c.sampleObjectPose !== undefined) assert(typeof c.sampleObjectPose === 'function' && SHA.test(c.objectPoseFingerprint || ''), 'Resolved native object pose needs its own dependency fingerprint');
  assert(c.definition && Array.isArray(c.definition.objects), 'Missing canonical definition');
  const ids = new Set(); for (const row of c.definition.objects) {assert(row.id && !ids.has(row.id), 'Duplicate ecological object ID'); ids.add(row.id);}
  if(c.authoredOptionalPlacements!==undefined){
    assert(Array.isArray(c.authoredOptionalPlacements));const retained=new Set(),moves=new Map((c.previousPlacements||c.profile.placements||[]).map(r=>[r.id,r])),{optional}=protection(c);
    for(const at of c.authoredOptionalPlacements){assert.deepEqual(Object.keys(at).sort(),['id','x','z']);assert(at.id&&!retained.has(at.id)&&finite(at.x)&&finite(at.z));retained.add(at.id);const row=c.definition.objects.find(r=>r.id===at.id);assert(row&&optional(row),'Authored optional retention cannot claim a protected object');assert.deepEqual(moves.get(at.id),at,'Authored optional placement must already be installed before ecology');}
  }
  const unitIds = new Set();
  for (const u of localUnits(c)) {
    assert(u.id && !unitIds.has(u.id) && typeof u.landform === 'string' && typeof u.substrate === 'string' && typeof u.drainageIntent === 'string' && PROOFS.has(u.proofStatus), 'Incomplete typed terrain unit');
    unitIds.add(u.id); assert(u.areas?.length, 'Terrain unit needs physical patch areas'); u.areas.forEach(validateArea);
  }
  const roadIds = new Set();
  for (const r of localRoads(c)) {
    assert(r.routeId && !roadIds.has(r.routeId) && LAYERS.has(r.layer) && PROOFS.has(r.status), 'Incomplete/unresolved road mask'); roadIds.add(r.routeId);
    const footprints = asList(r.sweptFootprint); assert(footprints.length, 'Road needs a solved full swept footprint');
    for (const a of [...footprints, ...r.workingAreas || [], ...r.drainageAreas || [], ...r.visibilityEnvelope || [], ...r.openCutAreas || [], ...r.supportAreas || []]) validateArea(a);
    if (!r.layer.startsWith('ground-')) assert(finite(r.minH) && finite(r.maxH) && r.minH <= r.maxH, 'Non-ground route needs actual local H clearance');
  }
  for (const a of [...localAreas(c.geography.forbiddenAreas, c.profile.zoneId), ...localAreas(c.geography.waterAreas, c.profile.zoneId), ...localAreas(c.functionalAreas, c.profile.zoneId)]) validateArea(a);
}
function inputFingerprint(c) {
  validateContext(c);
  // Loot, respawn bookkeeping and NPC dialogue metadata do not change this
  // planner's geometry or protection decisions. Hash the actual used source
  // contract; keep canonical TRS and all dependency references meaningful.
  const source = c.definition.objects.map(r => ({id: r.id, model: r.model, prefab: r.prefab,
    position: (() => {const p = r.surfaceSourcePosition || r.position; return p && {x: p.x, z: p.z};})(), surfacePlacement: r.surfacePlacement,
    rotation: r.rotation, scale: r.scale, footprint: r.footprint, collision: r.collision, collisionSize: r.collisionSize, collisionParts: r.collisionParts,
    role: r.role, tags: r.tags, entity: !!r.entity, nativeSupport: !!r.nativeSupport, resource: !!r.resource, resourceType: r.resourceType, interactive: !!r.interactive})).sort((a, b) => cmp(a.id, b.id));
  return hash({surface: c.surfaceFingerprint, nativeSupportProof:{fingerprint:c.continuousNativeSupportFingerprint,capability:c.sampleSurface.supportCapability,waterCapability:c.sampleSurface.waterCapability}, habitatPolicy:c.habitatPolicyFingerprint, nativeAssets: c.nativeAssetFingerprint, objectPoses: c.objectPoseFingerprint, profile: {zoneId: c.profile.zoneId, width: c.profile.width, depth: c.profile.depth},
    units: localUnits(c), roads: localRoads(c), geographyAreas: {forbidden: localAreas(c.geography.forbiddenAreas, c.profile.zoneId), water: localAreas(c.geography.waterAreas, c.profile.zoneId)},
    definition: {objects: source, containers: (c.definition.containers || []).map(r => ({id: r.id, visualObjectId: r.visualObjectId})).sort((a, b) => cmp(a.id, b.id))},
    effectivePlacements: [...c.previousPlacements || c.profile.placements || []].sort((a, b) => cmp(a.id, b.id)),
    bounds: c.definition.objects.map(r => [r.id, boundFor(c, r.id),runtimeBodyFor(c,r),nonRenderedAnchorFor(c,r)]).sort((a, b) => cmp(a[0], b[0])),
    nonblockingTransportFloors:[...(c.nonblockingTransportFloors||new Map())].sort((a,b)=>cmp(a[0],b[0])),
    resourceHabitatPolicy:c.resourceHabitatPolicy||null,
    nativeStandingSupport:c.nativeStandingSupport||null,
    nonvolumeMunicipalPaving:[...(c.nonvolumeMunicipalPaving||new Map())].sort((a,b)=>cmp(a[0],b[0])),
    nativeSurfaceTubeFunctionRole:c.nativeSurfaceTubeFunctionRole||null,
    utilityInterfaces:c.utilityInterfaces||[],
    nativeConduitInterfaces:c.nativeConduitInterfaces||[],
    municipalNativeGeometry:c.nativeMunicipalGeometry?.contentSHA256||null,
    motorTransportEvidence:c.motorTransportEvidence||[],
    utilityWaterOwners:[...(c.utilityWaterOwners||new Map())].sort((a,b)=>cmp(a[0],b[0])),
    ...(c.authoredOptionalPlacements?.length?{authoredOptionalPlacements:c.authoredOptionalPlacements}:{}),
    references: c.protectedReferences, nativeAssemblies: c.nativeAssemblies, functionalAreas: localAreas(c.functionalAreas, c.profile.zoneId), propCommunities: c.propCommunities || []});
}
function communityFor(unit) {
  if (unit.community) {assert(COMMUNITIES[unit.community], 'Unknown explicit plant community'); return unit.community;}
  if (['rockFace', 'cliff', 'exposed-rock', 'spoil'].includes(unit.landform)) return 'open-rock';
  if (['loadingFloor', 'drainageDitch', 'working-yard', 'active-bench'].includes(unit.landform) || unit.use === 'maintained' || unit.use === 'active-quarry') return 'maintained';
  if (['wet', 'saturated', 'floodplain'].includes(unit.drainageIntent)) return 'wet-margin';
  if (unit.drainageIntent === 'dry-bank' && ['soil', 'alluvium', 'disturbed-soil'].includes(unit.substrate)) return 'dry-bank-scrub';
  if (unit.drainageIntent === 'dry' && ['soil', 'alluvium', 'disturbed-soil'].includes(unit.substrate)) return unit.landform === 'woodland-remnant' ? 'dry-woodland-remnant' : 'dry-scrub';
  return null;
}
function protection(c) {
  const references = new Set(c.protectedReferences?.objectIds || []), containers = new Set((c.definition.containers || []).map(r => r.visualObjectId).filter(Boolean));
  const protectedRow = r => references.has(r.id) || containers.has(r.id) || !!(r.entity || r.nativeSupport || r.resource || r.resourceType || r.interactive)
    || ['resource', 'terrain','anomaly'].includes(r.role) || (r.tags || []).some(t => ['quest', 'quest-required', 'fixed-placement', 'npc', 'container', 'storage', 'clan-storage', 'base-fixed', 'siege-objective', 'site', 'city-kit', 'city-plot', 'city-wall', 'facility-kit', 'bridge', 'canal', 'water', 'river'].includes(t));
  return {protectedRow, optional: r => !protectedRow(r) && optionalScatter(r, containers)};
}
function compileEcologicalRecipe(context) {
  const c = context, fingerprint = inputFingerprint(c), units = localUnits(c), guard = c.retainedRecipe;
  if (guard?.inputFingerprint === fingerprint) {
    assert(guard.provenance?.kind === 'reviewed-authored' && SHA.test(guard.provenance.receiptSHA256 || ''), 'Retained habitat requires a real reviewed receipt reference');
    assert.equal(guard.recipeFingerprint, authoredRecipeFingerprint(guard), 'Retained recipe content changed');
    return {mode: 'retain-authored', inputFingerprint: fingerprint, groups: structuredClone(guard.groups), forbiddenAreas: structuredClone(guard.forbiddenAreas || []), diagnostics: [], nativeProofStatus: guard.nativeProofStatus || 'geometry-solved', placementProofStatus: 'retained-reviewed-recipe'};
  }
  const groups = [], diagnostics = [], {optional} = protection(c);
  const existing = c.definition.objects.filter(r => optional(r) && PLANTS.has(r.model)), forbiddenAreas = [...localAreas(c.geography.forbiddenAreas, c.profile.zoneId), ...localAreas(c.functionalAreas, c.profile.zoneId)];
  if (guard) diagnostics.push({zoneId: c.profile.zoneId, reason: 'authored-retention-inputs-changed', retainedFingerprint: guard.inputFingerprint, currentFingerprint: fingerprint});
  for (const unit of units) {
    const community = communityFor(unit);
    if (!community) {diagnostics.push({unitId: unit.id, reason: 'unresolved-landform-substrate-drainage', landform: unit.landform, substrate: unit.substrate, drainageIntent: unit.drainageIntent}); continue;}
    const spec = COMMUNITIES[community];
    if (spec.missing) diagnostics.push({unitId: unit.id, areaIds: unit.areas.map(a => a.id || hash(a).slice(0, 12)), reason: 'missing-compatible-native-plant', requiredTraits: spec.missing, availableTerrestrialModels: [...PLANTS]});
    if (spec.models.length && !existing.some(r => spec.models.includes(r.model) && boundsValid(boundFor(c, r.id)))) diagnostics.push({unitId: unit.id, areaIds: unit.areas.map(a => a.id || hash(a).slice(0, 12)), reason: 'no-existing-compatible-plant-inventory', allowedReviewedModels: spec.models});
    if (community === 'maintained') forbiddenAreas.push(...unit.areas);
    for (const area of unit.areas) {
      for (const hole of area.holes || []) forbiddenAreas.push({points: hole});
      const models = spec.models.filter(model => existing.some(r => r.model === model && boundsValid(boundFor(c, r.id))));
      if (!models.length) continue;
      const b = areaBounds(area), hx = (b.maxX - b.minX) / 2, hz = (b.maxZ - b.minZ) / 2;
      const nativeRadius = Math.max(...existing.filter(r => models.includes(r.model) && boundsValid(boundFor(c, r.id))).map(r => {const n = boundFor(c, r.id); return Math.hypot(n.halfX, n.halfZ);}));
      const spacing = Math.max(spec.spacing, nativeRadius * 2 + .3), count = existing.filter(r => models.includes(r.model)).length;
      groups.push({id: `${c.profile.zoneId}/${unit.id}/${area.id || hash(area).slice(0, 12)}/${community}`, habitat: community, models,
        center: {x: (b.minX + b.maxX) / 2, z: (b.minZ + b.maxZ) / 2}, radius: Math.max(hx, hz),
        shape: {halfX: hx, halfZ: hz, headingRadians: 0}, areas: [structuredClone(area)], spacing, maxSlopeDegrees: spec.slope, requiresSpatialHabitat:unit.requiresSpatialHabitat===true,
        maxPlants: Math.min(count, Math.floor(areaSize(area) / (spacing * spacing) * spec.density)), attempts: 96,
        ...(community === 'dry-bank-scrub' ? {shoreDistanceRange: [2, 24].map(n=>n*(unit.requiresSpatialHabitat?c.profile.gain/160:1)), heightAboveWaterRange: [.5, 6].map(n=>n*(unit.requiresSpatialHabitat?c.profile.gain/160:1))} : {})});
    }
  }
  const unresolved = diagnostics.some(d => d.reason === 'unresolved-landform-substrate-drainage');
  const status = units.length && !unresolved && [...units.map(u => u.proofStatus), ...localRoads(c).map(r => r.status)].every(s => s === 'native-confirmed') ? 'native-confirmed' : 'geometry-solved';
  return {mode: !units.length || unresolved ? 'blocked-input' : 'compile-from-kernel', inputFingerprint: fingerprint,
    groups: groups.sort((a, b) => cmp(a.id, b.id)), forbiddenAreas: structuredClone(forbiddenAreas), diagnostics: !units.length ? [...diagnostics, {reason: 'missing-terrain-units', zoneId: c.profile.zoneId}] : diagnostics, nativeProofStatus: status, placementProofStatus: 'offline-candidate'};
}
function authoredRecipeFingerprint(recipe) {return hash({groups: recipe.groups, forbiddenAreas: recipe.forbiddenAreas || []});}
function effectiveInventory(c) {
  const moves = new Map((c.previousPlacements || c.profile.placements || []).map(r => [r.id, r]));
  return c.definition.objects.filter(row=>!isRetiredUrbanScenery(row)).map(row => {const move = moves.get(row.id), source = row.surfacePlacement || row.surfaceSourcePosition || row.position;
    assert(source && finite(source.x) && finite(source.z), 'Object missing canonical XZ');
    return {row, removed: !!move?.remove, at: move && !move.remove ? {x: move.x, z: move.z} : {x: source.x, z: source.z}};
  }).sort((a, b) => cmp(a.row.id, b.row.id));
}
function createEvaluator(c, recipe) {
  const optionalForPlanting = protection(c).optional;
  const samples = new Map(), sample = (x, z) => {const k = `${x},${z}`; if (!samples.has(k)) samples.set(k, c.sampleSurface(x, z)); return samples.get(k);};
  const supportCache = new Map();
  function fullSupport(box) {
    const key=[box.minX,box.maxX,box.minZ,box.maxZ].join(',');if(supportCache.has(key))return supportCache.get(key);
    const triangles=typeof c.sampleSurface.trianglesInBox==='function'&&c.sampleSurface.supportCapability==='indexed-native-triangle-footprint-v1' ? c.sampleSurface.trianglesInBox(box) : null;
    const proof=triangles ? continuousNativeSupport(triangles,box,{completeIndexedFootprint:true}) : {complete:false,reason:'missing-indexed-native-capability'};
    if(proof.complete){
      const water=typeof c.sampleSurface.waterTrianglesInBox==='function'&&c.sampleSurface.waterCapability==='indexed-native-source-water-intersection-v1'
        ? continuousNativeWaterContact(triangles,c.sampleSurface.waterTrianglesInBox(box),box,.02*c.profile.gain/160) : {complete:false,reason:'missing-source-water-capability'};
      proof.water=water;
    }
    supportCache.set(key,proof);return proof;
  }
  function hasDisabledFloorColliders(row){
    const contract=c.nonblockingTransportFloors?.get(row.id);if(!contract)return false;
    assert.equal(contract.schema,'roa.sourceExteriorDisabledFloorColliderContract.v1');assert.equal(contract.producerSHA256,'6b5bf1fc494c164c544336e8b99d489c9a35947cd52af0e4051a47eea33d220a');assert.equal(contract.allChildCollidersDisabled,true);
    assert.equal(row.nativePrefab,contract.nativePrefab);assert.equal(row.nativePrefab,'SM_Bld_Bunker_Floor_Stone_x2_01');assert.equal(row.collision,'none');return true;
  }
  const roadRows = localRoads(c), waterAreas = localAreas(c.geography.waterAreas, c.profile.zoneId), areaBoxes = new Map();
  function intersectsArea(area, box) {if (!areaBoxes.has(area)) areaBoxes.set(area, areaBounds(area)); const b = areaBoxes.get(area);
    if (box.minX > b.maxX || box.maxX < b.minX || box.minZ > b.maxZ || box.maxZ < b.minZ) return false;
    return intersects(area, box);
  }
  function envelope(row, at, margin = 0) {
    const n = runtimeBodyFor(c,row)?.bounds||boundFor(c, row.id), ground = sample(at.x, at.z), pose = c.sampleObjectPose ? c.sampleObjectPose(row, at) : ground;
    if (!boundsValid(n) || !ground || !finite(ground.height) || !pose || !finite(pose.height)) return null;
    const x = at.x + (n.centerX || 0), z = at.z + (n.centerZ || 0);
    return {minX: x - n.halfX - margin, maxX: x + n.halfX + margin, minZ: z - n.halfZ - margin, maxZ: z + n.halfZ + margin, minH: pose.height + n.minY, maxH: pose.height + n.maxY};
  }
  function hit(area, box, inherited) {return intersectsArea(area, box) && (area.minH !== undefined ? heightOverlap(area, box) : inherited ? heightOverlap(inherited, box) : true);}
  function physicalTubeInterval(road,box){
    const tube=road.physicalTube;if(!tube)return null;assert.equal(tube.schema,'roa.sourceProcessPipeCapsuleReservation.v1');if(tube.producerSHA256!=='d24577a6b5c4281a11ea8436aaef6b412cef826050e44dbf19e941d1384eafaf'){assert(tube.producerSHA256==='bab03f42f6948bdaa5e6a275e6b37392b770985d47a39dfbdcf265990f075751'||tube.producerSHA256==='8a0d72ca811a9c39c2450388fe65fb516198d80a59d1ef96216793252a1188d3'||tube.producerSHA256==='4f2e8fac3ce963657bce72bb78f8a42801e762ed5ba936785d3f0d8e1fd987fc'||(tube.producerSHA256==='b5a40cb2a992d750567171f2a29bd4a719ca0bf89cda89d21bc0fd785947d31a'||(tube.producerSHA256==='b3ba938e2f00acb77de199a5cdc9980fa85cc7e287b1c7f241f25c61c8113b76'||(tube.producerSHA256==='14c81a83dad9a472b7e83a2b2c0f178a35ba356fe4a301f8dc179f75b0868117'||(tube.producerSHA256==='bddf718378f96655f5732af6ee19ef9f05e528dfb0697cb1084b1b82fa410c87'||(tube.producerSHA256==='50cf8bcc0a4aa048a57e5cc8635903628580175ec365a4d0e171671675954aa7'||(tube.producerSHA256==='bce9cf53928847dee9f104bc562d46a7104f70666d7af8b3a76c0093b10b786d'||(tube.producerSHA256==='399a4eea289e3d9e4c2b0209bca6198bd19e48a741961d3cbff3638a8bc8b96a'||(tube.producerSHA256==='109cba2b9a4254329f47d140302f037bdd9926ba2a6f106d456942870a5a9328'||(tube.producerSHA256==='674d4faa9748f511bb55b7f773dffa4e81c8c5ceffe0aa8409243dd3171a9654'||(tube.producerSHA256==='b91175a62889a9804c224594a378cc0c191086c3ea9b24007cbcb651a92cc3d3'||tube.producerSHA256==='7a3eb8fb009d317dec5be7cbef80c351204288c9efedd50a94fee1bb765ae999')))))))))),'Unknown native tube producer');const role=c.nativeSurfaceTubeFunctionRole;assert.equal(role?.schema,'roa.exactNativeSurfaceTubeFunctionRole.v1');assert.equal(role.actualProducerSHA256,tube.producerSHA256);assert.equal(role.referenceProducerSHA256,'d24577a6b5c4281a11ea8436aaef6b412cef826050e44dbf19e941d1384eafaf');assert.equal(role.allOtherBytesExact,true);}assert(tube.radius>0&&tube.skin>=0);let lo=0,hi=1;
    for(const[min,max,key]of [[box.minX,box.maxX,'x'],[box.minZ,box.maxZ,'z'],[box.minH,box.maxH,'h']]){const start=tube.a[key],delta=tube.b[key]-start,r=tube.radius+tube.skin;assert([min,max,start,delta,r].every(Number.isFinite));if(delta===0){if(start<min-r||start>max+r)return null;continue;}let a=(min-r-start)/delta,b=(max+r-start)/delta;if(a>b)[a,b]=[b,a];lo=Math.max(lo,a);hi=Math.min(hi,b);if(lo>hi)return null;}
    return{lo,hi};
  }
  function utilityContact(road,row,at,box,interval){
    const sourceHash=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex'),tube=road.physicalTube,entry=(c.utilityInterfaces||[]).find(e=>e.routeId===tube.pipeId&&e.pipeSHA256===tube.pipeSHA256&&e.physicalRadius===tube.radius);if(!entry)return false;
    for(const contact of entry.terminalContacts||[]){if(contact.objectId!==row.id||contact.objectSourceSHA256!==sourceHash(row)||contact.nativeBoundsSHA256!==sourceHash(boundFor(c,row.id)))continue;
      if(!contact.expectedAt||at.x!==contact.expectedAt.x||at.z!==contact.expectedAt.z)continue;
      const currentPose=c.sampleObjectPose?.(row,at);if(!finite(contact.expectedGroundPoseHeight)||!currentPose||currentPose.height!==contact.expectedGroundPoseHeight)continue;
      if(!['start','end'].includes(contact.endpoint)||!finite(contact.actualContactRunMetres)||contact.actualContactRunMetres<=0||contact.actualContactRunMetres>=tube.totalLength)continue;
      if(contact.maximumContactRunMetres!==undefined&&(!finite(contact.maximumContactRunMetres)||contact.maximumContactRunMetres<=0||contact.actualContactRunMetres>contact.maximumContactRunMetres))continue;
      const pipe=(c.profile.processPipes||[]).find(p=>p.id===tube.pipeId);if(!pipe||sourceHash(pipe)!==entry.pipeSHA256)continue;const points=pipe.points?.length>1?pipe.points:[pipe.a,pipe.b],endpoint=contact.endpoint==='start'?points[0]:points.at(-1);
      if(!contact.point||!['x','z','h'].every(k=>finite(contact.point[k])&&contact.point[k]===endpoint[k]))continue;
      const from=tube.arcStart+(tube.arcEnd-tube.arcStart)*interval.lo,to=tube.arcStart+(tube.arcEnd-tube.arcStart)*interval.hi;
      if(contact.endpoint==='start'?to<=contact.actualContactRunMetres:from>=tube.totalLength-contact.actualContactRunMetres)return true;
    }return false;
  }
  function transportHit(road,row,at,box,interval){
    if(pavingSurfaceMatches(c,row,at))return false;
    if(!road.physicalTube)return [...(hasDisabledFloorColliders(row)||municipalGeometry.transportSeparated(c,row,at,box,road)?[]:asList(road.sweptFootprint)),...road.workingAreas||[],...road.drainageAreas||[],...road.visibilityEnvelope||[]].some(a=>!a.ownerObjectIds?.includes(row.id)&&hit(a,box,interval));
    const tubeInterval=physicalTubeInterval(road,box);return !!tubeInterval&&!utilityContact(road,row,at,box,tubeInterval);
  }
  function typedUtilityWaterOwner(row,at,box){
    const owner=c.utilityWaterOwners?.get(row.id);if(!owner||owner.schema!=='roa.verifiedSourceWaterUtilityOwner.v1')return false;
    const sourceHash=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');if(sourceHash(row)!==owner.objectSourceSHA256||sourceHash(boundFor(c,row.id))!==owner.nativeBoundsSHA256||at.x!==owner.expectedAt.x||at.z!==owner.expectedAt.z)return false;
    const p=owner.point;return [p.x,p.z,p.h].every(finite)&&p.x>=box.minX&&p.x<=box.maxX&&p.z>=box.minZ&&p.z<=box.maxZ&&p.h>=box.minH&&p.h<=box.maxH;
  }
  function reasons(row, at, group) {
    const box = envelope(row, at, c.clearanceMargin ?? .15); if (!box) return ['missing-native-envelope-or-support'];
    const reasons = [], edge = c.edgeMargin ?? 1;
    if (box.minX < -c.profile.width / 2 + edge || box.maxX > c.profile.width / 2 - edge || box.minZ < -c.profile.depth / 2 + edge || box.maxZ > c.profile.depth / 2 - edge) reasons.push('sector-boundary');
    if (group && !group.areas.some(a => contained(a, box))) reasons.push('outside-habitat');
    if (recipe.forbiddenAreas.some(a => !a.ownerObjectIds?.includes(row.id) && hit(a, box))) reasons.push('functional-or-maintained-area');
    const waters = waterAreas;
    const structuralWaterOwner = !row.resource && !row.resourceType && !row.entity && !row.interactive && (row.nativeSupport || (row.tags || []).some(t => ['bridge', 'canal', 'water'].includes(t)))
      && (waters.some(a => a.ownerObjectIds?.includes(row.id) && intersectsArea(a, box)) || typedUtilityWaterOwner(row,at,box));
    if (!structuralWaterOwner && waters.some(a => intersectsArea(a, box))) reasons.push('water-footprint');
    for (const road of roadRows) {
      const ground = road.layer.startsWith('ground-'), interval = ground ? null : road;
      if ([...road.openCutAreas || [], ...road.supportAreas || []].some(a => !a.ownerObjectIds?.includes(row.id) && hit(a, box))) reasons.push('road-open-cut-or-support:' + road.routeId);
      if (transportHit(road,row,at,box,interval)) reasons.push('transport-or-drainage:' + road.routeId);
    }
    const support = fullSupport(box);
    if(!support.complete)reasons.push('native-continuous-support:'+support.reason);
    else {
      if(!support.water.complete)reasons.push('native-continuous-water:'+support.water.reason);
      else if(support.water.wet&&!structuralWaterOwner)reasons.push('native-water-footprint');
      if(group&&support.maxSlope>Math.tan(group.maxSlopeDegrees*Math.PI/180))reasons.push('native-slope');
      // The imported multi-stem bush needs a naturally shallow existing pocket.
      // This is eligibility only; final actual stem/soil contact is still required.
      if(row.model==='dryBush'&&optionalForPlanting(row)&&support.maxHeight-support.minHeight>.025){
        const authored=(c.authoredOptionalPlacements||[]).some(p=>p.id===row.id&&p.x===at.x&&p.z===at.z)
          &&(c.previousPlacements||c.profile.placements||[]).some(p=>p.id===row.id&&p.remove!==true&&p.x===at.x&&p.z===at.z);
        const fit=authored&&c.sampleObjectPose?.(row,at)?.nativeBushStemFit;
        if(!(fit?.complete===true&&fit.valid===true))reasons.push('native-multistem-flat-pocket');
      }
      if(row.model==='dryBush'&&optionalForPlanting(row)){const fit=c.sampleObjectPose?.(row,at)?.nativeBushStemFit;if(!fit?.complete)reasons.push('native-continuous-bush-stem-fit:'+String(fit?.reason||'missing-current-stem-fit'));else if(!fit.valid)reasons.push('native-multistem-rigid-fit');}
      if(row.model==='deadwood'){const fit=c.sampleObjectPose?.(row,at)?.nativeDeadwoodRootFit;if(!fit?.complete)reasons.push('native-continuous-deadwood-root-fit:'+String(fit?.reason||'missing-current-root-fit'));else if(!fit.valid)reasons.push('native-deadwood-rigid-root-fit');}
      const root=sample(at.x,at.z);
      const rotation=row.rotation||{x:0,y:0,z:0},scale=row.scale||{x:1,y:1,z:1};
      const standing=row.model==='deadwood'&&(row.prefab||row.model)==='deadwood'&&!row.nativePrefab&&rotation.x===0&&rotation.z===0&&[rotation.y,scale.x,scale.y,scale.z].every(finite)&&scale.x>0&&scale.x===scale.y&&scale.x===scale.z;
      if(standing){
        const base=standingBase(row,boundFor(c,row.id),c.nativeStandingSupport);
        if(!base)reasons.push('missing-native-standing-base-proof');
        else{const atBase={x:at.x+base.offset.x,z:at.z+base.offset.z},native=sample(atBase.x,atBase.z),pose=c.sampleObjectPose?c.sampleObjectPose(row,at):root;
          if(!native||!finite(native.height)||!pose||!finite(pose.height))reasons.push('missing-native-standing-base-proof');
          else if(Math.abs(pose.height+base.offset.y-native.height)+base.coordinateReserveMetres>(c.rigidSupportTolerance??.35))reasons.push('native-prop-support');
        }
      }else{const municipalBearing=municipalGeometry.bearing(c,row,at,fullSupport);if(municipalBearing){if(!municipalBearing.valid)reasons.push('native-prop-support:'+municipalBearing.reason);}else if((PROPS.has(row.model)||group?.requireRigidSupport===true)&&root&&finite(root.height)&&Math.max(Math.abs(support.minHeight-root.height),Math.abs(support.maxHeight-root.height))>(c.rigidSupportTolerance??.35))reasons.push('native-prop-support');}
    }
    // Community/noise/shore semantics below remain explicit point samples. Only
    // native support extrema and triangle slope have continuous footprint proof.
    const points = [{x: at.x, z: at.z}];
    for (const x of [box.minX, (box.minX + box.maxX) / 2, box.maxX]) for (const z of [box.minZ, (box.minZ + box.maxZ) / 2, box.maxZ]) points.push({x, z});
    const native = points.map(p => sample(p.x, p.z));
    if (native.some(s => !s || !finite(s.height) || !finite(s.slope) || s.slope < 0 || typeof s.wet !== 'boolean')) reasons.push('missing-native-surface-proof');
    else {
      if (!structuralWaterOwner && native.some(s => s.wet)) reasons.push('native-water');
      if (group?.requiresSpatialHabitat && PLANTS.has(row.model) && native.some(s=>!s.habitat || s.habitat.community!==group.habitat || !s.habitat.allowedModels.includes(row.model))) reasons.push('spatial-native-habitat');
      if (group?.requiresResourceHabitat && native.some(s=>!s.habitat||s.habitat.community!==group.habitat||(row.resourceType==='ore'&&!(s.habitat.coverRock>0)))) reasons.push('spatial-native-resource-habitat');
      if (group?.shoreDistanceRange && native.some(s => !finite(s.shoreDistance) || s.shoreDistance < group.shoreDistanceRange[0] || s.shoreDistance > group.shoreDistanceRange[1])) reasons.push('shore-distance');
      if (group?.heightAboveWaterRange && native.some(s => !finite(s.waterHeight) || s.height - s.waterHeight < group.heightAboveWaterRange[0] || s.height - s.waterHeight > group.heightAboveWaterRange[1])) reasons.push('shore-height');
    }
    return [...new Set(reasons)];
  }
  return {envelope, reasons, fullSupport};
}
function completeStaticPeersSeparated(c,id,at,peer,peerAt) {
  const a=c.completeNativePeerCompounds?.get(id),b=c.completeNativePeerCompounds?.get(peer);
  if(!a||!b||!at||!peerAt||a.schema!=='roa.verifiedCompleteStaticNativeCompoundXZ.v1'||b.schema!==a.schema||a.evidenceSHA256!==b.evidenceSHA256)return false;
  if(at.x!==a.effectiveXZ.x||at.z!==a.effectiveXZ.z||peerAt.x!==b.effectiveXZ.x||peerAt.z!==b.effectiveXZ.z)return false;
  const margin=(c.clearanceMargin??.15)+.001;
  if(!Number.isFinite(margin)||margin<.001)return false;
  function polygons(body,at){const yaw=body.sourceTRS.rotation.y,co=Math.cos(yaw),si=Math.sin(yaw),rotate=(x,z)=>({x:co*x+si*z,z:-si*x+co*z}),origin=rotate(body.side+.35,0);
    return body.parts.map(part=>{const[,x0,x1,z0,z1,equipment]=part;return [[x0-margin,z0-margin],[x1+margin,z0-margin],[x1+margin,z1+margin],[x0-margin,z1+margin]].map(([x,z])=>{const q=rotate(equipment?-x:x,equipment?-z:z);return{x:at.x+q.x+(equipment?origin.x:0),z:at.z+q.z+(equipment?origin.z:0)};});});
  }
  function separated(a,b){for(const p of[a,b])for(let i=0;i<p.length;i++){const u=p[i],v=p[(i+1)%p.length],length=Math.hypot(v.x-u.x,v.z-u.z);if(!(length>0))return false;const nx=-(v.z-u.z)/length,nz=(v.x-u.x)/length,pa=a.map(q=>q.x*nx+q.z*nz),pb=b.map(q=>q.x*nx+q.z*nz);if(Math.min(...pb)>Math.max(...pa)||Math.min(...pa)>Math.max(...pb))return true;}return false;}
  const aa=polygons(a,at),bb=polygons(b,peerAt);return aa.length===7&&bb.length===7&&aa.every(x=>bb.every(y=>separated(x,y)));
}
function completeSourceConduitPeersSeparated(c,inventory,id,at,box,peer,peerAt,peerBox){
 const row=inventory.get(id),peerRow=inventory.get(peer);if(!row||!peerRow)return false;
 const args={row,at,box,native:boundFor(c,id),peerRow,peerAt,peerBox,peerNative:boundFor(c,peer),margin:c.clearanceMargin??.15};
 return sourceConduits.separated(c.nativeConduitInterfaces||[],args)||sourceConduits.separated(c.nativeConduitInterfaces||[],{row:peerRow,at:peerAt,box:peerBox,native:args.peerNative,peerRow:row,peerAt:at,peerBox:box,peerNative:args.native,margin:args.margin});
}
function peerIndex(c, inventory, evaluator) {
  const boxes = new Map(), poses = new Map(inventory.map(v=>[v.row.id,v.at])), sourceRows=new Map(inventory.map(v=>[v.row.id,v.row])), bins = new Map(), step = 16;
  function update(id, box) {if(sourceRows.has(id)&&pavingSurfaceMatches(c,sourceRows.get(id),poses.get(id)))box=null;if (!box) {boxes.delete(id); return;} boxes.set(id, box);
    for (let x = Math.floor(box.minX / step); x <= Math.floor(box.maxX / step); x++) for (let z = Math.floor(box.minZ / step); z <= Math.floor(box.maxZ / step); z++) {const k = x + ',' + z; if (!bins.has(k)) bins.set(k, new Set()); bins.get(k).add(id);}
  }
  for (const v of inventory) if (!v.removed&&!nonRenderedAnchorFor(c,v.row)) update(v.row.id, evaluator.envelope(v.row, v.at, c.clearanceMargin ?? .15));
  function conflicts(id, box) {if(sourceRows.has(id)&&pavingSurfaceMatches(c,sourceRows.get(id),poses.get(id)))return [];if (!box) return []; const ids = new Set();
    for (let x = Math.floor(box.minX / step); x <= Math.floor(box.maxX / step); x++) for (let z = Math.floor(box.minZ / step); z <= Math.floor(box.maxZ / step); z++) for (const peer of bins.get(x + ',' + z) || []) if (peer !== id && boxes.has(peer)
      && !(c.nativeAssemblies?.[id] && c.nativeAssemblies[id] === c.nativeAssemblies[peer]) && boxesOverlap(box, boxes.get(peer)) && heightOverlap(box, boxes.get(peer))
      && !completeStaticPeersSeparated(c,id,poses.get(id),peer,poses.get(peer))
      && !completeSourceConduitPeersSeparated(c,sourceRows,id,poses.get(id),box,peer,poses.get(peer),boxes.get(peer))
      && !municipalGeometry.peerSeparated(c,id,poses.get(id),box,peer,poses.get(peer),boxes.get(peer))
      && !municipalGeometry.peerSeparated(c,peer,poses.get(peer),boxes.get(peer),id,poses.get(id),box)) ids.add(peer);
    return [...ids].sort(cmp);
  }
  return {update, conflicts};
}
function auditEffectiveFootprints(context, suppliedRecipe) {
  const recipe = suppliedRecipe || compileEcologicalRecipe(context), evaluator = createEvaluator(context, recipe), inventory = effectiveInventory(context), index = peerIndex(context, inventory, evaluator), {protectedRow} = protection(context);
  const conflicts = [],authoredIDs=new Set((context.authoredOptionalPlacements||[]).map(r=>r.id));
  for (const v of inventory) {
    if (v.removed) {if (protectedRow(v.row)||authoredIDs.has(v.row.id)) conflicts.push({id: v.row.id, protected: true, reasons: [authoredIDs.has(v.row.id)?'authored-optional-object-removed':'protected-object-removed']}); continue;}
    if (v.row.role === 'terrain') continue;
    const anchor=nonRenderedAnchorFor(context,v.row);
    if(anchor){
      const reasons=[],box=areaBounds(anchor.area),edge=context.edgeMargin??1;
      if(Math.abs(v.at.x-anchor.x)>1e-4||Math.abs(v.at.z-anchor.z)>1e-4)reasons.push('nonrendered-hazard-anchor-moved');
      if(box.minX < -context.profile.width/2+edge||box.maxX > context.profile.width/2-edge||box.minZ < -context.profile.depth/2+edge||box.maxZ > context.profile.depth/2-edge)reasons.push('hazard-sector-boundary');
      // This is a two-dimensional gameplay exclusion, never a fake mesh or
      // vertical extent. Potential road/shore overlap needs explicit review.
      const overlap=area=>areasOverlap(anchor.area,area);
      if(localAreas(context.geography.waterAreas,context.profile.zoneId).some(overlap))reasons.push('hazard-water-area-needs-review');
      for(const road of localRoads(context))if([...asList(road.sweptFootprint),...road.openCutAreas||[],...road.supportAreas||[]].some(a=>!a.ownerObjectIds?.includes(v.row.id)&&overlap(a)))reasons.push('hazard-route-area-needs-review:'+road.routeId);
      if(reasons.length)conflicts.push({id:v.row.id,protected:true,reasons,peers:[],at:{...v.at}});
      continue;
    }
    // A maintained yard deliberately contains its own fixed machinery. These
    // masks reserve space against decoration; water/transport/support conflicts
    // still apply to protected objects. Structural kit overlaps are handled by
    // their assembly/collision owner, not invented as ecology failures.
    const fixed = protectedRow(v.row), reasons = evaluator.reasons(v.row, v.at).filter(r => !(fixed && r === 'functional-or-maintained-area'));
    const peerSubject = !fixed || v.row.resource || v.row.resourceType || v.row.entity || v.row.interactive || context.auditStructuralPeers;
    const peers = peerSubject ? index.conflicts(v.row.id, evaluator.envelope(v.row, v.at, context.clearanceMargin ?? .15)) : [];
    if (peers.length) reasons.push('effective-native-peer');
    // Authored decoration keeps every optional-scenery safety predicate above.
    if (reasons.length) conflicts.push({id: v.row.id, protected: protectedRow(v.row)||authoredIDs.has(v.row.id), reasons, peers, at: {...v.at}});
  }
  return {conflicts, protectedDependencyConflicts: conflicts.filter(r => r.protected), nativeProofStatus: recipe.nativeProofStatus,
    objectPoseBasis: context.sampleObjectPose ? 'resolved-native-placement' : 'ground-root-offline-candidate'};
}
function rng(seed) {let n = parseInt(hash(seed).slice(0, 8), 16); return () => {n = Math.imul(n ^ n >>> 15, 1 | n) >>> 0; n = (n + 0x6D2B79F5) >>> 0; return n / 4294967296;};}
function reconcileOptionalCommunities(context) {
  const c = context, recipe = compileEcologicalRecipe(c);
  assert.notEqual(recipe.mode, 'blocked-input', 'Ecology requires solved per-zone Geo/Road inputs');
  if (recipe.mode === 'retain-authored'){
    const placements=structuredClone(c.previousPlacements||c.profile.placements||[]),audit=c.authoredOptionalPlacements?.length?auditEffectiveFootprints({...c,previousPlacements:placements},recipe):null;
    return {recipe,placements,membership:[],diagnostics:recipe.diagnostics,retained:true,...(audit?{protectedDependencyConflicts:audit.protectedDependencyConflicts}:{})};
  }
  const evaluator = createEvaluator(c, recipe), inventory = effectiveInventory(c), index = peerIndex(c, inventory, evaluator), {optional, protectedRow} = protection(c);
  const changes = new Map((c.previousPlacements || c.profile.placements || []).map(r => [r.id, structuredClone(r)])), membership = [], diagnostics = [...recipe.diagnostics], counts = new Map();
  // Unknown/gapped native geometry cannot authorize optional disappearance.
  const unresolved = inventory.filter(v => !v.removed && v.row.role !== 'terrain'&&!nonRenderedAnchorFor(c,v.row) && (!evaluator.envelope(v.row, v.at)||evaluator.reasons(v.row,v.at).some(r=>r.startsWith('native-continuous-'))));
  if (unresolved.length) return {recipe, placements: [...changes.values()].sort((a, b) => cmp(a.id, b.id)), membership,
    diagnostics: [...diagnostics, ...unresolved.map(v => ({id: v.row.id, reason: evaluator.envelope(v.row,v.at)?'hold-incomplete-native-triangle-footprint-proof':'hold-missing-native-envelope-or-support'}))],
    protectedDependencyConflicts: unresolved.filter(v => protectedRow(v.row)).map(v => ({id: v.row.id, protected: true, reasons: evaluator.envelope(v.row,v.at)?evaluator.reasons(v.row,v.at).filter(r=>r.startsWith('native-continuous-')):['missing-native-envelope-or-support']})),
    nativeProofStatus: recipe.nativeProofStatus, blocked: true, groundDisturbance: 0};
  const propCommunities = [...c.propCommunities || []].sort((a, b) => cmp(a.id, b.id));
  for (const p of propCommunities) {assert(p.id && p.purpose && p.models?.length && p.areas?.length && Array.isArray(p.slots), 'Prop community needs a functional purpose, area and explicit solved slots'); p.areas.forEach(validateArea); for (const s of p.slots) assert(s.id && finite(s.x) && finite(s.z), 'Invalid prop slot');}
  const plantPositions=new Map(),plantBins=new Map(),plantCell=16; let maximumPeerSpacing=0;
  function placePlant(id,at){plantPositions.set(id,{at});const n=boundFor(c,id);if(boundsValid(n))maximumPeerSpacing=Math.max(maximumPeerSpacing,2*Math.hypot(n.halfX,n.halfZ)+.3);const key=Math.floor(at.x/plantCell)+','+Math.floor(at.z/plantCell);if(!plantBins.has(key))plantBins.set(key,new Set());plantBins.get(key).add(id);}
  for(const v of inventory)if(!v.removed&&PLANTS.has(v.row.model))placePlant(v.row.id,v.at);
  const unknownCandidates=new Map(),unresolvedRelocations=new Set();
  const naturalPositions=new Map();
  function free(row,at,group){
    // Known impossible XZ candidates are not missing native evidence. Reject
    // their full renderer footprint before requesting any outside-domain soil.
    const n=runtimeBodyFor(c,row)?.bounds||boundFor(c,row.id);
    if(boundsValid(n)){
      const margin=c.clearanceMargin??.15,edge=c.edgeMargin??1,x=at.x+(n.centerX||0),z=at.z+(n.centerZ||0);
      const box={minX:x-n.halfX-margin,maxX:x+n.halfX+margin,minZ:z-n.halfZ-margin,maxZ:z+n.halfZ+margin};
      if(box.minX < -c.profile.width/2+edge || box.maxX > c.profile.width/2-edge || box.minZ < -c.profile.depth/2+edge || box.maxZ > c.profile.depth/2-edge)return false;
      if(group&&!group.areas.some(area=>contained(area,box)))return false;
    }
    const candidateBox=evaluator.envelope(row,at,c.clearanceMargin??.15);if(candidateBox){const support=evaluator.fullSupport(candidateBox);if(support.complete===false&&support.knownInvalidIndexedFootprint===true&&support.negativeEvaluationCapability==='fully-evaluated-indexed-native-footprint-v1')return false;}
    const reasons=evaluator.reasons(row,at,group),unknown=reasons.filter(r=>r.startsWith('native-continuous-')||r==='missing-native-envelope-or-support'||r==='missing-native-surface-proof'||r==='missing-native-standing-base-proof');
    if(unknown.length){if(!unknownCandidates.has(row.id))unknownCandidates.set(row.id,[]);const rows=unknownCandidates.get(row.id);if(rows.length<8)rows.push({at:{x:at.x,z:at.z},reasons:unknown});}
    if(reasons.length||index.conflicts(row.id,evaluator.envelope(row,at,c.clearanceMargin??.15)).length)return false;
    if(group?.naturalResource&&group.spacing>0)for(const[id,peer]of naturalPositions){if(id!==row.id&&Math.hypot(at.x-peer.x,at.z-peer.z)<group.spacing)return false;}
    if(group&&PLANTS.has(row.model)){const radius=Math.max(group.spacing,maximumPeerSpacing),ids=new Set();for(let ix=Math.floor((at.x-radius)/plantCell);ix<=Math.floor((at.x+radius)/plantCell);ix++)for(let iz=Math.floor((at.z-radius)/plantCell);iz<=Math.floor((at.z+radius)/plantCell);iz++)for(const id of plantBins.get(ix+','+iz)||[])ids.add(id);for(const id of ids){if(id===row.id||!plantPositions.has(id))continue;const peer=plantPositions.get(id),n=boundFor(c,id);if(!boundsValid(n))return false;const spacing=Math.max(group.spacing,2*Math.hypot(n.halfX,n.halfZ)+.3);if(Math.hypot(at.x-peer.at.x,at.z-peer.at.z)<spacing)return false;}}
    return true;
  }
  const authoredIDs=new Set((c.authoredOptionalPlacements||[]).map(r=>r.id));
  for (const v of inventory) {
    const row = v.row;
    if (v.removed || authoredIDs.has(row.id) || protectedRow(row) || !optional(row) || (!PLANTS.has(row.model) && !PROPS.has(row.model))) continue;
    const plant = PLANTS.has(row.model), groups = recipe.groups.filter(g => g.models.includes(row.model));
    let chosen = null, owner = null;
    if (plant) {
      for (const g of groups) {
        if ((counts.get(g.id) || 0) >= g.maxPlants) continue;
        if (free(row, v.at, g)) {chosen = v.at; owner = g; break;}
        const random = rng([c.profile.zoneId, g.id, row.id, c.seed || 0]);
        for (let i = 0; i < g.attempts; i++) {const theta = random() * Math.PI * 2, r = (random() + random()) / 2;
          const at = {x: round(g.center.x + Math.cos(theta) * r * g.shape.halfX), z: round(g.center.z + Math.sin(theta) * r * g.shape.halfZ)};
          if (free(row, at, g)) {chosen = at; owner = g; break;}
        }
        if (chosen) break;
      }
    } else {
      if (free(row, v.at)) chosen = v.at;
      else for (const g of propCommunities.filter(g => g.models.includes(row.model) && (!g.objectIds || g.objectIds.includes(row.id)))) {
        const shape = {areas: g.areas, maxSlopeDegrees: g.maxSlopeDegrees ?? 12};
        for (const at of [...g.slots].sort((a, b) => cmp(a.id, b.id))) if (free(row, at, shape)) {chosen = {x: at.x, z: at.z}; owner = g; break;}
        if (chosen) break;
      }
    }
    if (!chosen) {
      if(unknownCandidates.has(row.id)){unresolvedRelocations.add(row.id);diagnostics.push({id:row.id,reason:'hold-unknown-native-relocation-proof',candidates:unknownCandidates.get(row.id)});continue;}
      if (c.protectedReferences?.complete !== true) {diagnostics.push({id: row.id, reason: 'hold-incomplete-reference-closure'}); continue;}
      changes.set(row.id, {id: row.id, remove: true}); index.update(row.id, null); plantPositions.delete(row.id);
      diagnostics.push({id: row.id, reason: plant ? 'no-compatible-habitat-space' : 'optional-prop-no-functional-space'}); continue;
    }
    if (chosen.x !== v.at.x || chosen.z !== v.at.z) changes.set(row.id, {id: row.id, x: chosen.x, z: chosen.z});
    index.update(row.id, evaluator.envelope(row, chosen, c.clearanceMargin ?? .15));
    if(PLANTS.has(row.model))placePlant(row.id,chosen);
    if (owner) {counts.set(owner.id, (counts.get(owner.id) || 0) + 1); membership.push({id: row.id, communityId: owner.id, habitat: owner.habitat || owner.purpose, x: chosen.x, z: chosen.z});}
  }
  // Supplementary loose rubble is not the fixed ore resource. It may clear a
  // measured peer conflict only with complete current native/reference inputs.
  for(const v of inventory){
    const row=v.row,tags=row.tags||[];
    if(v.removed||row.model!=='rubbleRock'||!tags.includes('scatter')||!tags.includes('zone-kit')||!optional(row))continue;
    const peers=index.conflicts(row.id,evaluator.envelope(row,v.at,c.clearanceMargin??.15));
    const fixedOre=peers.filter(id=>{const p=inventory.find(v=>v.row.id===id);return p&&!p.removed&&p.row.resourceType==='ore'&&protectedRow(p.row);});
    if(!fixedOre.length||c.protectedReferences?.complete!==true)continue;
    const reasons=evaluator.reasons(row,v.at);
    if(reasons.some(r=>r.startsWith('native-continuous-')||r==='missing-native-envelope-or-support'||r==='missing-native-surface-proof'||r==='missing-native-standing-base-proof'))continue;
    changes.set(row.id,{id:row.id,remove:true});index.update(row.id,null);
    diagnostics.push({id:row.id,reason:'supplementary-rubble-cleared-from-protected-ore-peer',protectedOreIDs:fixedOre,oreResourcePreserved:true});
  }
  // Natural loose resource inventory may move, never disappear. Engineered,
  // anchored, quest, container and same-owner dependencies remain fixed.
  const resourceReferences = new Set(c.protectedReferences?.objectIds || []);
  const containerVisuals = new Set((c.definition.containers || []).map(r=>r.visualObjectId).filter(Boolean));
  const naturalMovers = inventory.filter(v=>{
    const row=v.row,tags=row.tags||[];
    return !v.removed && ((row.resourceType==='wood'&&['deadwood','deadTreeB'].includes(row.model))||(row.resourceType==='ore'&&row.model==='oreOutcrop')) && tags.includes('zone-kit')
      && !row.entity && !row.interactive && !row.nativeSupport && !row.surfaceAnchor
      && !resourceReferences.has(row.id) && !containerVisuals.has(row.id) && c.protectedReferences?.complete===true
      && !tags.some(t=>['quest','quest-required','fixed-placement','npc','enemy','container','storage','clan-storage','base-fixed','siege-objective','site','city-kit','city-plot','city-wall','facility-kit','bridge','canal','water','river'].includes(t))
      && !(c.profile.foundations||[]).some(f=>f.nativeRoot && (f.id==='urban_support_'+row.id||(f.assemblyRoots||[]).some(a=>a.id===row.id)))
      && !(c.functionalAreas||[]).some(a=>a.ownerObjectIds?.includes(row.id));
  }).sort((a,b)=>Number(!(a.row.tags||[]).includes('scatter'))-Number(!(b.row.tags||[]).includes('scatter'))||cmp(a.row.id,b.row.id));
  for(const v of inventory){const move=changes.get(v.row.id);if(v.removed||move?.remove||(!PLANTS.has(v.row.model)&&!['wood','ore'].includes(v.row.resourceType)))continue;naturalPositions.set(v.row.id,move?{x:move.x,z:move.z}:v.at);}
  function resourceGroup(row,at,sampled){
    const community=sampled?.habitat?.community,spec=COMMUNITIES[community];if(!spec||sampled.wet||!['dry-scrub','dry-woodland-remnant','dry-bank-scrub',...(row.resourceType==='ore'?['open-rock']:[])].includes(community))return null;
    const rockLimit=c.resourceHabitatPolicy?.maximumRockSlopeDegrees,maxSlopeDegrees=row.resourceType==='ore'?Math.min(spec.slope??rockLimit,rockLimit):spec.slope;
    if(!finite(maxSlopeDegrees))return null;
    const n=boundFor(c,row.id);if(!boundsValid(n))return null;const m=c.clearanceMargin??.15,box={minX:at.x+(n.centerX||0)-n.halfX-m,maxX:at.x+(n.centerX||0)+n.halfX+m,minZ:at.z+(n.centerZ||0)-n.halfZ-m,maxZ:at.z+(n.centerZ||0)+n.halfZ+m};
    const unit=localUnits(c).find(u=>(u.community===community||(community==='open-rock'&&u.requiresSpatialHabitat===true&&u.community!=='maintained'))&&u.areas.some(a=>contained(a,box)));if(!unit)return null;
    const group={id:unit.id+'/natural-resource/'+community,habitat:community,areas:unit.areas,maxSlopeDegrees,spacing:spec.spacing??0,naturalResource:true,requiresResourceHabitat:true,requireRigidSupport:row.model==='deadwood'};
    if(community==='dry-bank-scrub'){
      const policy=c.resourceHabitatPolicy,scale=unit.requiresSpatialHabitat?c.profile.gain/160:1;
      if(![policy?.wetMarginDistance,policy?.dryBankDistance,policy?.wetMarginHeight,policy?.dryBankMaxHeight].every(finite))return null;
      group.shoreDistanceRange=[policy.wetMarginDistance,policy.dryBankDistance].map(x=>x*scale);group.heightAboveWaterRange=[policy.wetMarginHeight,policy.dryBankMaxHeight].map(x=>x*scale);
    }return group;
  }
  for(const v of naturalMovers){
    const row=v.row,peers=index.conflicts(row.id,evaluator.envelope(row,v.at,c.clearanceMargin??.15));
    const originalReasons=evaluator.reasons(row,v.at).filter(r=>r!=='functional-or-maintained-area');
    if(!peers.length&&!originalReasons.length)continue;
    // A wet original cannot force a terrestrial resource to stay in wet habitat.
    // Unknown geometry remains unknown; every candidate still needs full proof.
    let chosen=null,chosenGroup=null;
    for(const distance of [2,4,6,8,12,16,24,32]){
      for(let direction=0;direction<16;direction++){
        const angle=direction*Math.PI/8,at={x:round(v.at.x+Math.cos(angle)*distance),z:round(v.at.z+Math.sin(angle)*distance)};
        const sampled=c.sampleSurface(at.x,at.z),group=resourceGroup(row,at,sampled);if(!group)continue;
        if(free(row,at,group)){chosen=at;chosenGroup=group;break;}
      }
      if(chosen)break;
    }
    if(!chosen){diagnostics.push({id:row.id,reason:'protected-natural-resource-no-local-clearance',peers,originalReasons,maximumDistance:32});continue;}
    changes.set(row.id,{id:row.id,x:chosen.x,z:chosen.z});
    index.update(row.id,evaluator.envelope(row,chosen,c.clearanceMargin??.15));naturalPositions.set(row.id,chosen);if(PLANTS.has(row.model))placePlant(row.id,chosen);
    const support=evaluator.fullSupport(evaluator.envelope(row,chosen,c.clearanceMargin??.15));
    diagnostics.push({id:row.id,reason:'protected-natural-resource-relocated',communityGroup:chosenGroup,nativeFullFootprintSupport:support,rigidSupportTolerance:chosenGroup.requireRigidSupport?(c.rigidSupportTolerance??.35):null,from:v.at,to:chosen,originalPeers:peers,originalReasons,habitat:c.sampleSurface(chosen.x,chosen.z).habitat.community,maximumDistance:32,resourcePreserved:true});
  }
  if(unresolvedRelocations.size)return{recipe,placements:structuredClone(c.previousPlacements||c.profile.placements||[]),membership:[],diagnostics,protectedDependencyConflicts:[],nativeProofStatus:recipe.nativeProofStatus,blocked:true,groundDisturbance:0};
  const placements = [...changes.values()].sort((a, b) => cmp(a.id, b.id));
  const finalAudit = auditEffectiveFootprints({...c, previousPlacements: placements}, recipe);
  return {recipe, placements, membership, diagnostics, protectedDependencyConflicts: finalAudit.protectedDependencyConflicts, nativeProofStatus: recipe.nativeProofStatus, groundDisturbance: 0};
}
function compileWorldEcologicalPolicy(context) {
  assert(Array.isArray(context.profiles) && context.profiles.length === 197, 'Ecology needs exactly197 world profiles');
  assert(typeof context.contextForProfile === 'function', 'Per-profile normalized kernel context is required');
  const ids = new Set(), coverage = [];
  for (const profile of [...context.profiles].sort((a, b) => cmp(a.zoneId, b.zoneId))) {
    assert(profile.zoneId && !ids.has(profile.zoneId), 'Duplicate world ecology profile'); ids.add(profile.zoneId);
    const c = context.contextForProfile(profile); assert.equal(c.profile.zoneId, profile.zoneId);
    const recipe = compileEcologicalRecipe(c); coverage.push({zoneId: profile.zoneId, mode: recipe.mode, recipe});
  }
  const preserved = context.preservedZoneIds || [];
  assert(new Set(preserved).size === preserved.length && preserved.every(id => ids.has(id)), 'Invalid preserved ecology scope');
  return {schema: 'roa.worldEcologicalPolicy.v1', coverage, totals: {profiles: coverage.length, retained: coverage.filter(r => r.mode === 'retain-authored').length,
    compiled: coverage.filter(r => r.mode === 'compile-from-kernel').length, blocked: coverage.filter(r => r.mode === 'blocked-input').length},
    changedPreservedZones: preserved.filter(id => coverage.find(r => r.zoneId === id).mode !== 'retain-authored')};
}
module.exports = {compileEcologicalRecipe, auditEffectiveFootprints, reconcileOptionalCommunities, compileWorldEcologicalPolicy, inputFingerprint, authoredRecipeFingerprint, createEvaluator};
