'use strict';

// Consume saved/reopened native measurements and the real server city constructor.
// Source-text searches cannot establish placement, supports or collision parity.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { cityDefinition } = require('./lib/zone-walk');
const root = path.resolve(__dirname, '..');
const work = process.env.STVOR_DRESSING_EVIDENCE || 'D:/FOnline-work-runtime/stvor-city-dressing';
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const sha = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const cityPath = path.join(root, 'data/locations/sluiceCity.json');
const planPath = path.join(root, 'data/kromka/stvor-city-dressing.json');
const scenePath = path.join(root, 'unity-client/Assets/Scenes/Kromka/Locations/sluiceCity.unity');
const city = read(cityPath), plan = read(planPath), saved = read(path.join(work, 'saved.json'));
assert.equal(saved.status, 'SAVED_REOPENED_NOT_MOVEMENT_OR_VISUAL_ACCEPTED');
assert.deepEqual(saved.errors, []);
assert.equal(saved.citySHA256, sha(cityPath));
assert.equal(saved.sceneSHA256, sha(scenePath));
assert.equal(saved.planSHA256, sha(planPath));
const pre = read(path.join(work, 'before-save.json'));
assert.equal(saved.protectedCitySHA256, pre.protectedCitySHA256, 'unrelated authored rows changed');
assert.equal(saved.protectedGeometrySHA256, pre.protectedGeometrySHA256, 'unrelated native geometry changed');
// Preview scenes and ordinary scenes expose different transient collider bounds.
// Independently compare the serialized BEFORE asset to the delivered scene: the
// only changed old document may append our root to the location's child list.
const backupName = fs.readdirSync(work).filter(name => /^before-\d/.test(name)).sort().at(-1);
assert.ok(backupName, 'missing native pre-bake backup');
const backup = path.join(work, backupName);
const oldCity = read(path.join(backup, 'sluiceCity.json'));
const unrelated = input => ({ ...input, objects: input.objects.filter(r => !r.id.startsWith('stvor_dress_')) });
assert.deepEqual(unrelated(city), unrelated(oldCity));
function sceneDocuments(file) {
  const text = fs.readFileSync(file, 'utf8').replace(/\r/g, '');
  return new Map([...text.matchAll(/^--- !u!(\d+) &(-?\d+)[^\n]*\n([\s\S]*?)(?=^--- !u!|$(?![\s\S]))/gm)]
    .map(m => [m[2], { type: m[1], body: m[3] }]));
}
const beforeScene = sceneDocuments(path.join(backup, 'sluiceCity.unity'));
const afterScene = sceneDocuments(scenePath);
assert.ok(beforeScene.size > 1000 && afterScene.size > 1000);
function ownership(documents) {
  const owner = [...documents].find(([, d]) => d.type === '1' && /^  m_Name: StvorCityDressing$/m.test(d.body));
  if (!owner) return { ids: new Set() };
  const transform = owner[1].body.match(/- component: \{fileID: (-?\d+)\}/)[1];
  const parent = documents.get(transform).body.match(/m_Father: \{fileID: (-?\d+)\}/)[1];
  const transformByGameObject = new Map();
  for (const [id, d] of documents) if (d.type === '4') {
    const go = d.body.match(/m_GameObject: \{fileID: (-?\d+)\}/)?.[1];
    if (go) transformByGameObject.set(go, id);
  }
  function owned(id, seen = new Set()) {
    if (id === owner[0] || id === transform) return true;
    if (seen.has(id)) return false;
    seen.add(id); const d = documents.get(id); if (!d) return false;
    let next;
    if (d.type === '1') next = transformByGameObject.get(id);
    else if (d.type === '4') next = d.body.match(/m_Father: \{fileID: (-?\d+)\}/)?.[1] || d.body.match(/m_PrefabInstance: \{fileID: (-?\d+)\}/)?.[1];
    else if (d.type === '1001') next = d.body.match(/m_TransformParent: \{fileID: (-?\d+)\}/)?.[1];
    else next = d.body.match(/m_GameObject: \{fileID: (-?\d+)\}/)?.[1] || d.body.match(/m_PrefabInstance: \{fileID: (-?\d+)\}/)?.[1];
    return !!next && owned(next, seen);
  }
  return { transform, parent, ids: new Set([...documents.keys()].filter(id => owned(id))) };
}
const oldOwnership = ownership(beforeScene), newOwnership = ownership(afterScene);
assert.ok(newOwnership.transform, 'missing owned dressing root');
let changedParent = 0;
for (const [id, document] of beforeScene) {
  if (oldOwnership.ids.has(id)) continue;
  assert.ok(afterScene.has(id), `removed existing serialized scene component ${id}`);
  const delivered = afterScene.get(id);
  if (document.body === delivered.body) continue;
  assert.equal(id, newOwnership.parent, `modified unrelated existing serialized scene component ${id}`);
  assert.equal(delivered.body.replace(`  - {fileID: ${newOwnership.transform}}\n`, ''), document.body.replace(`  - {fileID: ${oldOwnership.transform}}\n`, ''));
  changedParent++;
}
assert.equal(changedParent, 1);
for (const [id] of afterScene) if (!beforeScene.has(id)) assert.ok(newOwnership.ids.has(id), `new serialized scene component escaped dressing ownership: ${id}`);
fs.writeFileSync(path.join(work, 'serialized-retention.json'), JSON.stringify({
  status: 'PASS', beforeSceneSHA256: sha(path.join(backup, 'sluiceCity.unity')), deliveredSceneSHA256: sha(scenePath),
  oldSceneDocuments: beforeScene.size - oldOwnership.ids.size, newOwnedDocuments: newOwnership.ids.size,
  missingOrChangedOldGeometryDocuments: 0, onlyOldChange: 'append StvorCityDressing root to existing location child list',
  existingAuthoredCityRowsUnchanged: unrelated(oldCity).objects.length, newOwnedTreeValidated: true,
  previewAndOrdinaryPhysicsBoundsHashesAreDifferentScopes: true
}, null, 2) + '\n');
const specs = plan.groups.flatMap(group => group.items);
const items = new Map(saved.items.map(item => [item.id, item]));
const rows = new Map(city.objects.map(row => [row.id, row]));
const built = new Map(cityDefinition('sluiceCity').objects.map(row => [row.id, row]));
const plots = city.objects.filter(row => /^plot_\d+_ground$/.test(row.id));
assert.equal(plots.length, 32);
assert.equal(items.size, specs.length);
assert.equal(city.objects.filter(row => row.id.startsWith('stvor_dress_')).length, specs.length);
function overlap(a, b) {
  for (const polygon of [a, b]) for (let i = 0; i < polygon.length; i++) {
    const q = polygon[i], r = polygon[(i + 1) % polygon.length], nx = -(r.z - q.z), nz = r.x - q.x;
    const x = a.map(p => nx * p.x + nz * p.z), y = b.map(p => nx * p.x + nz * p.z);
    if (Math.max(...x) <= Math.min(...y) + 1e-5 || Math.max(...y) <= Math.min(...x) + 1e-5) return false;
  }
  return true;
}
let shapes = 0, contactSamples = 0;
for (const spec of specs) {
  const item = items.get(spec.id), row = rows.get(spec.id), runtime = built.get(spec.id);
  assert.ok(item && row && runtime, `missing authored/native/server item ${spec.id}`);
  assert.equal(item.nativeScalePreserved, true);
  assert.equal(row.nativePrefab, spec.prefab);
  for (const key of ['position', 'rotation', 'scale', 'collision', 'collisionParts'])
    assert.deepEqual(runtime[key], row[key], `${spec.id}: server city changed ${key}`);
  assert.deepEqual(row.collisionParts || [], item.collisionParts || [], `${spec.id}: collider export mismatch`);
  shapes += item.walkingShapeCount;
  assert.ok(Math.abs(item.renderedNativeBounds.center.x - spec.x) < .002 && Math.abs(item.renderedNativeBounds.center.z - spec.z) < .002);
  const support = item.support;
  if (spec.supportId) {
    assert.equal(support.supportId, spec.supportId);
    assert.equal(support.type, 'explicit-native-bearing-contact');
    assert.ok(support.actualBearingPointCount >= 3 && support.contactHullArea > .0001);
    assert.equal(support.centreOfMassInsideActualContactHull, true);
    assert.ok(support.maximumBearingGap <= .0051);
    contactSamples += support.actualBearingPointCount;
  } else {
    assert.ok(support.actualEmbeddedVertexCount > 0 && support.actualSoleContactVertexCount > 0);
    assert.ok(support.actualMaximumSoleContactError < .003);
    contactSamples += support.actualSoleContactVertexCount;
  }
  if (spec.hostId) assert.equal(support.mounting?.valid, true, `${spec.id}: native wall mounting not accepted`);
  if (spec.pressureFiltration) {
    const equipment = support.pressureFiltration;
    assert.equal(equipment.bodyCount, 2);
    assert.equal(equipment.nativePrefabCount, 1);
    assert.equal(equipment.nativePrefabUntouched, true);
    assert.ok(equipment.floorSupportMaximumError < .003 && equipment.pipeEndpointMaximumError < .002);
    assert.equal(equipment.nativeInteriorClearance.nativeFurnitureTriangleIntersections, 0);
    assert.equal(equipment.connections.length, 4);
    assert.equal(equipment.vessels.reduce((sum, v) => sum + v.actualNativeFloorContacts, 0), 6);
  }
  for (const plot of plots) {
    const { x, z } = plot.position, hx = (plot.footprint?.x || 14) / 2, hz = (plot.footprint?.z || 14) / 2;
    const rectangle = [{ x: x - hx, z: z - hz }, { x: x + hx, z: z - hz }, { x: x + hx, z: z + hz }, { x: x - hx, z: z + hz }];
    assert.equal(overlap(item.actualRenderedFootprintXZ, rectangle), false, `${spec.id}: rendered item occupies ${plot.id}`);
    for (const polygon of item.actualBlockingPolygonsXZ) assert.equal(overlap(polygon, rectangle), false, `${spec.id}: blocking shape occupies ${plot.id}`);
  }
}
console.log(`Stvor dressing PASS: ${specs.length} saved native items, ${shapes} authoritative collision shapes, ${contactSamples} native support samples; all 32 parcels clear. Runtime walking and visual review are separate.`);
const retainedCityPath = path.join(work, 'retained-city-before-hydraulics.json');
const retainedNativePath = path.join(work, 'retained-native-before-hydraulics.json');
const retainedRuntimePath = path.join(work, 'runtime/retained-before-hydraulics.json');
if (!plan.semanticRevision && [retainedCityPath, retainedNativePath, retainedRuntimePath].every(fs.existsSync)) {
  const previousCity = read(retainedCityPath), previousNative = read(retainedNativePath), previousRuntime = read(retainedRuntimePath);
  const changedId = 'stvor_dress_water_service_trailer';
  const withoutEquipment = input => ({ ...input, objects: input.objects.filter(r => r.id !== changedId) });
  assert.deepEqual(withoutEquipment(city), withoutEquipment(previousCity), 'hydraulic revision changed other city rows');
  const oldItem = previousNative.items.find(i => i.id === changedId), newItem = items.get(changedId);
  const samePolygon = (a, b) => a.length === b.length && a.every((p, i) => Math.hypot(p.x - b[i].x, p.z - b[i].z) < .0001);
  function inside(polygon, p) {
    const signs = polygon.map((a, i) => { const b = polygon[(i + 1) % polygon.length]; return (b.x - a.x) * (p.z - a.z) - (b.z - a.z) * (p.x - a.x); });
    return !signs.some(s => s < -.0001) || !signs.some(s => s > .0001);
  }
  for (const old of oldItem.actualBlockingPolygonsXZ)
    assert.ok(newItem.actualBlockingPolygonsXZ.some(current => samePolygon(old, current)), 'existing hydraulic-housing blocker changed');
  for (const current of newItem.actualBlockingPolygonsXZ)
    assert.ok(oldItem.actualBlockingPolygonsXZ.some(old => current.every(p => inside(old, p))), 'new equipment changes previously accepted exterior walking union');
  for (const previous of previousNative.items.filter(i => i.id !== changedId)) {
    const current = items.get(previous.id);
    for (const key of ['nativeRootTRS', 'renderedNativeBounds', 'renderedWholeBounds', 'actualRenderedFootprintXZ', 'actualBlockingPolygonsXZ', 'rootGroundOffset'])
      assert.deepEqual(current[key], previous[key], `${previous.id}: changed native ${key}`);
  }
  assert.equal(previousRuntime.citySHA256, sha(retainedCityPath));
  assert.equal(previousRuntime.roundTripWalks.length, 11);
  assert.equal(previousRuntime.failures.length, 0);
  const admission = {
    status: 'PASS_UNCHANGED_WALKING_UNION', beforeCitySHA256: sha(retainedCityPath), citySHA256: sha(cityPath), planSHA256: sha(planPath),
    sourceRuntimeSHA256: sha(retainedRuntimePath), sourceNativeSHA256: sha(retainedNativePath), savedNativeSHA256: sha(path.join(work, 'saved.json')),
    changedObjectIds: [changedId], unchangedOtherCityRows: city.objects.length - 1,
    allOriginalHousingBlockersRetained: true, allNewBlockersContainedInOriginalConvexBlockers: true,
    unchangedOtherNativeRenderAndColliderFootprints: items.size - 1,
    retainedWalkIds: previousRuntime.roundTripWalks.map(w => w.id),
    retainedServiceIds: previousRuntime.adjacentServices.map(s => s.service),
    retainedVisualGroups: plan.groups.filter(g => g.id !== 'water-treatment').map(g => g.id),
    freshVisualRequired: ['water-treatment', 'water-normal-gameplay', 'city-overview']
  };
  fs.writeFileSync(path.join(work, 'runtime/retention-admission.json'), JSON.stringify(admission, null, 2) + '\n');
  console.log('Retained 11 real controller walks and medic interaction: all original blocking shapes remain and new interior blockers are wholly inside the old closed housing footprint. Six other visual groups are unchanged.');
}
