'use strict';

const assert = require('node:assert/strict');
const path = require('node:path');
const { createHash } = require('node:crypto');
const { sceneDocuments, fieldReader, reference } = require('../kromka-scene-markers');
const { readMesh } = require('./unity-authored-mesh');
const { sampler } = require('./saved-road-ground');
const { frame } = require('./sector-saved-transport-roads');
const { assertInstalled } = require('../relocate-reservoir-road-junction');
const { isWaterAt } = require('../../src/server/sector-surface');

const root = path.resolve(__dirname, '../..');
const digest = value => createHash('sha256').update(JSON.stringify(value)).digest('hex');
const sceneCache = new Map();
const stvorRoads = new Set(['stvor_dam_service_access_3', 'stvor_dam_service_access_4']);

function loadSavedSurfaces(locationId) {
  if (sceneCache.has(locationId)) return sceneCache.get(locationId);
  const file = path.join(root, 'unity-client/Assets/Scenes/Kromka/Locations', `${locationId}.unity`);
  const docs = sceneDocuments(file).map(({ fileId, classId, text }) => ({ fileId, classId, field: fieldReader(text) }));
  const objects = new Map(docs.filter(row => row.classId === 1).map(row => [row.fileId, row]));
  const transforms = new Map(docs.filter(row => row.classId === 4).map(row => [row.fileId, row]));
  const objectName = row => row.field('m_Name');
  const damRoot = [...objects.values()].find(row => objectName(row) === 'StvorHydraulicInfrastructure_AUTHORED');

  function meshFor(object, { collider = false, rendered = false, matching = false, allowEmpty = false } = {}) {
    const components = docs.filter(row => reference(row.field('m_GameObject')) === object.fileId);
    let transform = components.find(row => row.classId === 4);
    assert(transform, `Missing saved transform ${locationId}/${objectName(object)}`);
    while (transform) {
      assert.equal(transform.field('m_LocalPosition'), '{x: 0, y: 0, z: 0}');
      assert.equal(transform.field('m_LocalRotation'), '{x: 0, y: 0, z: 0, w: 1}');
      assert.equal(transform.field('m_LocalScale'), '{x: 1, y: 1, z: 1}');
      const owner = objects.get(reference(transform.field('m_GameObject')));
      assert.equal(owner?.field('m_IsActive'), '1', `Inactive native surface ${locationId}/${objectName(object)}`);
      const parent = reference(transform.field('m_Father'));
      if (parent === '0') break;
      transform = transforms.get(parent);
      assert(transform, `Unresolved native surface transform ${locationId}/${objectName(object)}`);
    }
    const filters = components.filter(row => row.classId === 33);
    assert.equal(filters.length, 1, `Missing unique native MeshFilter ${locationId}/${objectName(object)}`);
    const renderMesh = filters[0].field('m_Mesh');
    if (rendered) assert(components.some(row => row.classId === 23 && row.field('m_Enabled') === '1'),
      `No enabled native renderer ${locationId}/${objectName(object)}`);
    let mesh = renderMesh;
    if (collider) {
      const colliders = components.filter(row => row.classId === 64 && row.field('m_Enabled') === '1' && row.field('m_IsTrigger') === '0');
      assert.equal(colliders.length, 1, `Missing unique enabled MeshCollider ${locationId}/${objectName(object)}`);
      mesh = colliders[0].field('m_Mesh');
      if (matching) assert.equal(mesh, renderMesh, `Saved ground render/collision mismatch ${locationId}/${objectName(object)}`);
    }
    const decoded = readMesh(mesh, { allowEmpty });
    assert(decoded.isReadable && (allowEmpty || decoded.indices.length > 0), `Unavailable native triangle data ${locationId}/${objectName(object)}`);
    return decoded;
  }

  function unique(name) {
    const matches = [...objects.values()].filter(row => objectName(row) === name);
    assert.equal(matches.length, 1, `Missing unique saved owner ${locationId}/${name}`);
    return matches[0];
  }

  const ground = sampler(meshFor(unique('Ground_EDITABLE'), { rendered: true, collider: true, matching: true })).height;
  let concrete = [], covers = [], water = [];
  if (locationId === 'z_09_13') {
    assert(damRoot, 'Missing the saved Stvor concrete owner');
    const parent = docs.find(row => row.classId === 4 && reference(row.field('m_GameObject')) === damRoot.fileId);
    const renderedConcrete = [...objects.values()].filter(row => /^Stvor(DamCrestWalkSurface|Abutment_\d+)$/.test(objectName(row)));
    assert(renderedConcrete.some(row => objectName(row) === 'StvorDamCrestWalkSurface')
      && renderedConcrete.some(row => /^StvorAbutment_/.test(objectName(row))), 'Missing the native crest/abutment pair');
    for (const object of renderedConcrete) {
      const transform = docs.find(row => row.classId === 4 && reference(row.field('m_GameObject')) === object.fileId);
      assert.equal(reference(transform?.field('m_Father')), parent?.fileId, 'Concrete cover moved outside its authored dam owner');
      concrete.push(sampler(meshFor(object, { rendered: true, collider: true })).height);
      const mesh = meshFor(object, { rendered: true });
      const top = mesh.vertices.reduce((highest, point) => Math.max(highest, point[1]), -Infinity);
      const indices = [];
      for (let i = 0; i < mesh.indices.length; i += 3) {
        const triangle = mesh.indices.slice(i, i + 3);
        if (triangle.every(index => Math.abs(mesh.vertices[index][1] - top) <= .001)) indices.push(...triangle);
      }
      assert(indices.length, `Missing upper concrete cover ${objectName(object)}`);
      covers.push(sampler({ ...mesh, indices }).height);
    }
    water = ['SectorWater', 'SectorWater_DamFaceJoin']
      .map(name => sampler(meshFor(unique(name), { rendered: true, allowEmpty: true })).height);
  }
  const highest = (samplers, x, z) => samplers.reduce((result, height) => Math.max(result, height(x, z) ?? -Infinity), -Infinity);
  const surfaces = { ground, concrete: (x, z) => highest(concrete, x, z),
    cover: (x, z) => highest(covers, x, z), water: (x, z) => highest(water, x, z) };
  sceneCache.set(locationId, surfaces);
  return surfaces;
}

function measureRoad(profile, road, field, limits) {
  const native = loadSavedSurfaces(profile.locationId);
  const drySurface = (x, z) => Math.max(native.ground(x, z) ?? -Infinity, native.concrete(x, z));
  const offsets = [-1, -.5, 0, .5, 1].map(fraction => fraction * road.halfWidth);
  let samples = 0, concreteCovers = 0, maximumGrade = 0, crossfall = 0, maximumLaneCrossfall = 0;
  const points = road.points;
  for (let i = 1; i < points.length; i++) {
    const a = points[i - 1], b = points[i], dx = b.x - a.x, dz = b.z - a.z;
    const length = Math.hypot(dx, dz);
    assert(length > 1e-8, 'Degenerate reviewed road segment');
    const steps = Math.ceil(length / .15), run = length / steps;
    let previous;
    for (let k = 0; k <= steps; k++) {
      const x = a.x + dx * k / steps, z = a.z + dz * k / steps;
      const heights = offsets.map(offset => {
        const px = x - dz / length * offset, pz = z + dx / length * offset;
        if (Math.abs(px) > profile.width / 2 + 1e-7 || Math.abs(pz) > profile.depth / 2 + 1e-7) return null;
        const h = drySurface(px, pz);
        assert(Number.isFinite(h), `No saved floor under ${road.id} at ${px},${pz}`);
        assert(native.water(px, pz) < h - .001 && !isWaterAt(profile, px, pz, 0, field), `Wet support under ${road.id} at ${px},${pz}`);
        if (Number.isFinite(native.cover(px, pz))) concreteCovers++;
        samples++;
        return h;
      });
      for (let j = 0; j < heights.length; j++) {
        if (heights[j] === null) continue;
        if (previous && previous[j] !== null) maximumGrade = Math.max(maximumGrade, Math.abs(heights[j] - previous[j]) / run);
        if (j > 0 && heights[j - 1] !== null) maximumLaneCrossfall = Math.max(maximumLaneCrossfall,
          Math.abs(heights[j] - heights[j - 1]) / (offsets[j] - offsets[j - 1]));
      }
      if (heights[0] !== null && heights.at(-1) !== null)
        crossfall = Math.max(crossfall, Math.abs(heights[0] - heights.at(-1)) / (offsets.at(-1) - offsets[0]));
      previous = heights;
    }
  }
  assert(samples > 0 && maximumGrade <= limits.grade && crossfall <= limits.crossfall && maximumLaneCrossfall <= .55,
    `Saved road ${road.id} grade/crossfall exceeds bounds (${maximumGrade}, ${crossfall}, ${maximumLaneCrossfall})`);
  return { samples, maximumGrade, crossfall, maximumLaneCrossfall, concreteCovers };
}

function verifiedRoadSupport(catalog, profile, road) {
  if (profile.zoneId === 'z_14_03' && road.id === 'zero_service_line_7') {
    const plan = require('../../data/kromka/terrain-preserved-road-layouts.json');
    const owner = plan.owners.find(row => row.zoneId === profile.zoneId);
    const binding = owner?.roadTransportBindings.find(row => row.roadId === road.id);
    const approved = owner?.roads.find(row => row.id === road.id);
    assert.equal(plan.schema, 'roa.terrainPreservedSavedTransportRoads.v1');
    assert(binding && approved && binding.schema === 'roa.actualTerrainSupportedMotorSourcePoints.v1');
    assert.equal(binding.zoneId, profile.zoneId);
    assert.equal(profile.locationId, 'secondHaven');
    assert.deepEqual(frame(profile), owner.frame);
    assert.equal(digest(profile.gates), owner.pairedGatesSHA256);
    assert.deepEqual(profile.roadTransportBindings.filter(row => row.roadId === road.id), [binding]);
    assert.equal(digest(approved.before), approved.beforeSHA256);
    assert.equal(digest(road), approved.afterSHA256);
    assert.equal(binding.roadSHA256, approved.afterSHA256);
    assert.deepEqual(road, approved.after);
    assert.deepEqual({ a: road.a, b: road.b }, binding.sourceEndpoints);
    assert.deepEqual({ a: approved.before.a, b: approved.before.b }, binding.sourceEndpoints);
    const corridors = profile.corridors.filter(row => row.id === binding.sourceCorridorId);
    assert.equal(corridors.length, 1);
    assert.equal(digest(corridors[0]), binding.sourceCorridorSHA256);
    return { source: 'savedTransportRoad', ...measureRoad(profile, road, catalog.relief, { grade: .55, crossfall: .55 }) };
  }
  if (profile.zoneId === 'z_09_13' && stvorRoads.has(road.id)) {
    const plan = require('../../data/kromka/reservoir-road-junction.json');
    const marker = catalog.reservoirRoadJunction;
    assert(marker?.schema === 'roa.installedReservoirRoadJunction.v1' && marker.zoneId === profile.zoneId);
    assert.equal(marker.planSHA256, digest(plan));
    assert.equal(marker.sourceCatalogHash, plan.sourceCatalogHash);
    assert.equal(digest(profile.gates), plan.sourceGatesSHA256);
    assertInstalled(catalog, plan);
    const original = profile.physicalEarthworkRoads.find(row => row.id === road.id);
    assert(original && road.earthworkId === original.earthworkId && road.halfWidth === original.halfWidth && road.type === original.type);
    const approach = profile.roads.find(row => row.id === 'stvor_dam_service_access_5');
    const road4 = profile.roads.find(row => row.id === 'stvor_dam_service_access_4');
    assert.deepEqual(road4.points.at(-1), approach.points[0]);
    const native = loadSavedSurfaces(profile.locationId);
    const [a, b] = approach.points;
    const length = Math.hypot(b.x - a.x, b.z - a.z), offset = .15 / length;
    const concrete = native.concrete(a.x + (b.x - a.x) * offset, a.z + (b.z - a.z) * offset);
    assert(Number.isFinite(concrete) && Math.abs(concrete - native.ground(a.x, a.z)) <= .252,
      'Reviewed Stvor access lost its dry connection to the saved concrete cover');
    return { source: 'installedReservoirRoadJunction', ...measureRoad(profile, road, catalog.relief,
      { grade: plan.limits.maxNewGrade, crossfall: plan.limits.maxNewCrossfall }) };
  }
  return null;
}

module.exports = { verifiedRoadSupport };
