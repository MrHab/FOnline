'use strict';
const fs = require('node:fs'), path = require('node:path'), assert = require('node:assert/strict');
const { apply, digest } = require('./lib/river133-crossing-plan');
const L = require('../src/server/sector-ground-lattice'), G = require('../src/server/sector-soil-grading');
const soil = require('./lib/sector-soil-grading-producer'), ground = require('../src/server/sector-surface');
const root = path.resolve(__dirname, '..'), work = 'D:/FOnline-work-runtime/river133';
const main = 'data/kromka/sector-surfaces.json', mirror = 'unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json';
const read = file => JSON.parse(fs.readFileSync(file));
const omit = (v, keys) => Object.fromEntries(Object.entries(v).filter(([key]) => !keys.includes(key)));
function rebindSoil(c) {
  const bindings = soil.currentSourceBindings(c);
  for (const p of c.profiles) if (p.soilGrading) {
    assert.equal(p.soilGrading.profileSHA256, bindings.profiles.get(p.zoneId).profileSHA256, 'Foreign soil owner changed');
    p.soilGrading = { ...p.soilGrading, parentSHA256: bindings.parentSHA256 };
    Object.assign(p.soilGrading, G.hashes(p.soilGrading));
  }
}
function prepare() {
  const bytes = fs.readFileSync(path.join(root, main)), c = JSON.parse(bytes), original = structuredClone(c);
  assert.equal(fs.readFileSync(path.join(root, mirror), 'utf8'), bytes.toString());
  const p = c.profiles.find(p => p.zoneId === 'z_10_09'), design = read(work + '/road-design.json');
  assert.equal(require('node:crypto').createHash('sha256').update(bytes).digest('hex'), design.sourceSHA256);
  const packet = read(work + '/native-before.json'), height = require('./lib/saved-road-ground').sampler(packet).height;
  assert.equal(packet.zoneId, p.zoneId);
  const vertices = L.decode(p);
  assert.equal(vertices.length, packet.vertices.length);
  for (let i = 0; i < vertices.length; i++) {
    const a = vertices[i], b = packet.vertices[i];
    assert.equal(a.x, Math.fround(b[0])); assert.equal(a.h, Math.fround(b[1])); assert.equal(a.z, Math.fround(b[2]));
  }
  const roads = [...p.roads.filter(r => design.preserveUntouchedRoadIds.includes(r.id)), ...design.roads];
  const retained = p.corridors.filter(c => design.earthworks.preserveForeignCorridorIds.includes(c.id));
  const bridge = design.bridge;
  const level = point => {
    for (const end of [bridge.a, bridge.b]) if (Math.hypot(point.x - end.x, point.z - end.z) < .01) return end.h;
    const h = height(point.x, point.z); assert(Number.isFinite(h)); return h;
  };
  const corridors = [...retained, ...design.roads.map(r => {
    const points = r.points.map(point => ({ x: point.x, z: point.z, h: level(point) }));
    return { id: p.zoneId + '_' + r.id, halfWidth: r.type === 'road' ? 6 : r.halfWidth + 1,
      blend: 6, points };
  })];
  const boundaryPlan = work + '/boundary-corridor-plan.json';
  if (fs.existsSync(boundaryPlan)) corridors.splice(0, corridors.length, ...read(boundaryPlan).corridors);
  const hydroCuts = [...p.hydroCuts, { id: 'filter_gully_reconnected_river', minX: 204, maxX: 212,
    minY: 191, maxY: 199, blend: .5 }];
  const plan = { schema: 'roa.riverCrossingRepair.v1', zoneId: p.zoneId,
    sourceSHA256: digest({ roads: p.roads, bridges: p.bridges, corridors: p.corridors, hydroCuts: p.hydroCuts }),
    nativeGroundSHA256: digest(packet), roads, bridges: [bridge], corridors, hydroCuts };
  plan.resultSHA256 = digest({ roads, bridges: [bridge], corridors, hydroCuts });
  apply(c, plan); assert.equal(apply(c, plan), false, 'Repair must be repeatable');
  delete p.visibleShore;
  p.visibleShore = require('./lib/sector-shore').visibleShore(p, c.relief);
  rebindSoil(c);
  const request = require('./build-sector-ground-lattices').requestFor(Buffer.from(JSON.stringify(c)), [p.zoneId]);
  fs.writeFileSync(work + '/candidate.json', JSON.stringify(c));
  fs.writeFileSync(work + '/plan.json', JSON.stringify(plan, null, 2) + '\n');
  fs.writeFileSync(work + '/lattice-request.json', JSON.stringify(request));
  if (!fs.existsSync(work + '/before-catalog.json')) fs.writeFileSync(work + '/before-catalog.json', bytes);
  assert.equal(original.sourceHash, c.sourceHash);
  console.log('Prepared one-sector river/bridge candidate; native Unity export required.');
}
function publish() {
  const c = read(work + '/candidate.json'), before = read(work + '/before-catalog.json');
  const parent = fs.existsSync(work + '/publication-parent.json') ? read(work + '/publication-parent.json') : before;
  assert.equal(digest(read(path.join(root, main))), digest(parent), 'Live catalogue changed during repair');
  const bytes = fs.readFileSync(work + '/candidate.json'), request = read(work + '/lattice-request.json');
  const exporter = require('./build-sector-ground-lattices'); exporter.assertRequest(bytes, request);
  const cache = exporter.cacheFor(request, read(work + '/lattice-export.json'));
  const p = c.profiles.find(p => p.zoneId === 'z_10_09'), old = before.profiles.find(q => q.zoneId === p.zoneId);
  const current = cache.zones[0], n = current.segments, previous = old.groundLattice;
  for (let z = 0; z <= n; z++) for (let x = 0; x <= n; x++) if (x === 0 || z === 0 || x === n || z === n)
    for (let component = 0; component < 3; component++) {
      const at = (z * (n + 1) + x) * 3 + component;
      assert.equal(current.vertexBits[at], previous.vertexBits[at], 'Repair changed a neighbouring sector seam');
    }
  p.groundLattice = current; p.hasGroundLattice = true;
  const geometryHash = L.geometryHash(c);
  for (const q of c.profiles) if (q.groundLattice) {
    q.groundLattice = { ...q.groundLattice, geometryHash, profileGeometryHash: L.profileGeometryHash(q, geometryHash) };
    const oldProfile = before.profiles.find(o => o.zoneId === q.zoneId);
    if (q !== p) {
      assert.equal(digest(omit(q, ['groundLattice', 'soilGrading'])), digest(omit(oldProfile, ['groundLattice', 'soilGrading'])), 'Foreign profile changed');
      assert.deepEqual(q.groundLattice.vertexBits, oldProfile.groundLattice.vertexBits, 'Foreign native ground changed');
    }
  }
  const refine = require('./refine-stvor-dam-shores');
  for (const row of c.stvorDamCleanupNativeRefinement.zones) row.fingerprint = refine.fingerprint(c.profiles.find(p => p.zoneId === row.zoneId));
  c.stvorDamCleanupNativeRefinement.geometryHash = geometryHash;
  assert(refine.verifyMarker(c)); L.assertCatalog(c, { expectedZones: c.groundLatticeZones });
  const plan = read(work + '/plan.json');
  const definition = read(path.join(root, 'data/zones/authored/z_10_09.json'));
  // Keep the three resource identities, stocks and models, moving only their
  // placements out of the newly opened channel onto a clear dry bank.
  const acceptedRelocations = plan.relocations || [];
  plan.relocations = [];
  for (const id of ['s26_w1', 's36_w1', 's47_p1']) {
    const authored = definition.objects.find(o => o.id === id), placed = p.placements.find(o => o.id === id);
    assert(authored && authored.tags.includes('resource'));
    const origin = { x: placed?.x ?? authored.position.x, z: placed?.z ?? authored.position.z };
    const radius = id === 's47_p1' ? 3 : 1;
    const accepted = acceptedRelocations.find(row => row.id === id);
    if (accepted && !ground.isWaterAt(p, accepted.x, accepted.z, radius + 1, c.relief)) {
      plan.relocations.push(accepted); continue;
    }
    let found;
    for (let ring = 2; ring <= 120 && !found; ring += 2) for (let i = 0; i < 48; i++) {
      const x = origin.x + Math.cos(i * Math.PI / 24) * ring, z = origin.z + Math.sin(i * Math.PI / 24) * ring;
      if (Math.abs(x) + radius > 148 || Math.abs(z) + radius > 148 || ground.isWaterAt(p, x, z, radius + 1, c.relief)) continue;
      if (p.roads.some(r => ['road', 'track'].includes(r.type) && (r.points || [r.a, r.b]).slice(1).some((b, j) =>
        ground.segmentDistance(x, z, (r.points || [r.a, r.b])[j], b).distance < r.halfWidth + radius + 1))) continue;
      const h = ground.outdoorGroundHeight(p, c.relief, x, z);
      const slope = Math.max(...[0, 1, 2, 3].map(k => Math.abs(ground.outdoorGroundHeight(p, c.relief,
        x + Math.cos(k * Math.PI / 2) * radius, z + Math.sin(k * Math.PI / 2) * radius) - h)));
      if (slope > radius * .2) continue;
      found = { id, x: Number(x.toFixed(5)), z: Number(z.toFixed(5)) }; break;
    }
    assert(found, 'No dry resource bank for ' + id); plan.relocations.push(found);
  }
  apply(c, plan);
  p.navigation = require('./lib/sector-navigation').planNavigation(p, c.relief, definition);
  fs.writeFileSync(work + '/plan.json', JSON.stringify(plan, null, 2) + '\n');
  c.river133CrossingCleanup = { schema: 'roa.river133CrossingCleanup.v1', planSHA256: digest(plan),
    originalSourceHash: before.sourceHash, nativeGroundExportSHA256: digest(read(work + '/lattice-export.json')) };
  c.sourceHash = digest(omit(c, ['sourceHash']));
  const output = JSON.stringify(c) + '\n';
  for (const file of [main, mirror]) fs.writeFileSync(path.join(root, file), output);
  fs.copyFileSync(work + '/plan.json', path.join(root, 'data/kromka/river133-crossing.json'));
  fs.writeFileSync(work + '/publication.json', JSON.stringify({ sourceHash: c.sourceHash, changedSector: p.zoneId,
    foreignNativeGroundUnchanged: true, boundaryFloat32Unchanged: true, nativeExportVerified: true }, null, 2));
  console.log('Published one-sector repair with native ground, unchanged neighbours and matching client/server catalogue.');
}
function reviseNorth() {
  const bytes = fs.readFileSync(path.join(root, main)), c = JSON.parse(bytes);
  const plan = read(work + '/plan.json'), p = c.profiles.find(p => p.zoneId === plan.zoneId);
  assert.equal(digest(plan), c.river133CrossingCleanup.planSHA256);
  const road = plan.roads.find(r => r.id === 'gate_north');
  road.points = [road.a, { x: 80, z: 88 }, { x: 90, z: 145 }, road.b];
  p.roads = structuredClone(plan.roads);
  plan.resultSHA256 = digest({ roads: plan.roads, bridges: plan.bridges, corridors: plan.corridors, hydroCuts: plan.hydroCuts });
  rebindSoil(c);
  const request = require('./build-sector-ground-lattices').requestFor(Buffer.from(JSON.stringify(c)), [p.zoneId]);
  fs.writeFileSync(work + '/publication-parent.json', bytes);
  fs.writeFileSync(work + '/candidate.json', JSON.stringify(c));
  fs.writeFileSync(work + '/plan.json', JSON.stringify(plan, null, 2) + '\n');
  fs.writeFileSync(work + '/lattice-request.json', JSON.stringify(request));
  console.log('Moved northern approach outside the actual saved facility walls; native re-export required.');
}
function finishDerived() {
  const c = read(path.join(root, main)), p = c.profiles.find(p => p.zoneId === 'z_10_09');
  const plan = read(path.join(root, 'data/kromka/river133-crossing.json'));
  const definition = read(path.join(root, 'data/zones/authored/z_10_09.json'));
  const effective = structuredClone(definition);
  for (const placement of plan.relocations) Object.assign(effective.objects.find(o => o.id === placement.id).position, placement);
  require('./lib/sector-obstacles').attachObstacles(p, effective, c.relief, {includeScatter:true,prepared:true});
  const routes = [], cache = {actorWalk:true};
  for (const placement of plan.relocations) {
    const approach = p.interactionApproaches.find(a => a.id === placement.id); assert(approach);
    let found;
    for (const distance of [0,.8,1.2,1.8,2.2,2.8,3.1]) {
      for (let i = 0; i < 16 && !found; i++) {
        const point = {x:+(placement.x+distance*Math.cos(i*Math.PI/8)).toFixed(5),z:+(placement.z+distance*Math.sin(i*Math.PI/8)).toFixed(5)};
        if (ground.isWaterAt(p,point.x,point.z,.48,c.relief) || require('./lib/sector-obstacles').blockedAt(p,point.x,point.z,.48)) continue;
        const path = require('./lib/sector-access').routeOnLand(p,c.relief,p.hub,point,.48,.9,cache);
        if (path) found = {point,path};
      }
      if (found) break;
    }
    assert(found,'Moved resource inaccessible: '+placement.id);
    Object.assign(approach,found.point,{target:{...approach.target,x:placement.x,z:placement.z}});
    routes.push({id:placement.id,zone:p.zoneId,locationId:p.locationId,kind:'interaction',approach:found.point,points:found.path,target:approach.target,radius:approach.radius});
  }
  c.sourceHash = digest(omit(c,['sourceHash']));
  const bytes = JSON.stringify(c)+'\n'; for (const file of [main,mirror]) fs.writeFileSync(path.join(root,file),bytes);
  fs.writeFileSync(work+'/resource-paths.json',JSON.stringify({sourceHash:c.sourceHash,rows:routes}));
  fs.writeFileSync(work+'/derived.json',JSON.stringify({status:'PASS',resources:routes.length,sourceHash:c.sourceHash}));
  console.log('Updated moved resource interaction targets and tested their production land routes.');
}
function syncNavigation() {
  const c = read(path.join(root,main)), p = c.profiles.find(p=>p.zoneId==='z_10_09');
  const file=path.join(root,'data/zones/authored/z_10_09.json'),definition=read(file);
  assert.equal(definition.sectorSurfaceVersion,c.sourceHash,'Bake the current native scene first');
  require('./lib/river133-crossing-plan').synchronizeNavigation(definition,p,c.relief);
  fs.writeFileSync(file,JSON.stringify(definition,null,2)+'\n');
  console.log('Saved actual connected road navigation, including the straight bridge, in sector 133.');
}
if (require.main === module) { const mode = process.argv[2]; if (mode === 'prepare') prepare(); else if (mode === 'publish') publish(); else if (mode === 'revise-north') reviseNorth(); else if (mode === 'finish-derived') finishDerived(); else if (mode === 'sync-navigation') syncNavigation(); else throw Error('Unknown river repair mode'); }
module.exports = { prepare, publish };
