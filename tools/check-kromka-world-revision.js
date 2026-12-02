'use strict';

const fs = require('fs');
const path = require('path');
const { migrateSavedStateToKromka } = require('../src/server/kromka-save-migration');
const {
  normalizeGlobalInfrastructure,
  pointToInfrastructureDistance,
  infrastructureToInfrastructureDistance
} = require('../src/server/global-infrastructure');

const root = path.resolve(__dirname, '..');
const read = (...parts) => JSON.parse(fs.readFileSync(path.join(root, ...parts), 'utf8'));
const assert = (condition, message) => { if (!condition) throw new Error(message); };

const catalog = read('data', 'kromka', 'locations.json');
const seed = read('data', 'kromka', 'world-layout.seed.json');
const map = read('data', 'global-map.json');
const generated = read('data', 'generated', 'kromka', 'world.json');
const migration = read('data', 'generated', 'kromka', 'save-migration.json');
const plan = read('data', 'map-plan', 'plan.json');

assert(map.worldRevision === 'kromka-1' && generated.worldRevision === 'kromka-1',
  'runtime world must use revision kromka-1');
assert(map.grid.cols === 38 && map.grid.rows === 30 && map.grid.cellPoints === 10,
  'Kromka must use the new 380×300 layout, not the legacy 900×900 grid');
// Западного океана прежнего мира у карты нет: столица на западном краю — суша.
{
  const { infrastructurePointIsWater } = require('../src/server/global-infrastructure');
  const westernmost = map.nodes.reduce((a, b) => (Number(a.x) <= Number(b.x) ? a : b));
  assert(!infrastructurePointIsWater(map, { x: 1, y: westernmost.y })
    && !infrastructurePointIsWater(map, { x: westernmost.x, y: westernmost.y }),
  'the western edge of Kromka must be passable land, not the retired ocean mask');
}
assert(map.nodes.length === seed.locations.length && map.nodes.length === 40,
  'all physical Kromka locations must be present on the strategic map');
assert(map.infrastructure.length === seed.routes.length && map.infrastructure.length >= 5,
  'Tesma/Cascade/road/rail infrastructure is incomplete');
assert(Object.keys(map.cells).length === map.grid.cols * map.grid.rows,
  'every Kromka world cell must have an authored regional profile');
assert(!Object.values(map.cells).some(cell => ['water', 'ocean', 'snow'].includes(cell.texture)),
  'legacy ocean or snow geography leaked into Kromka');
assert(new Set(map.nodes.map(node => `${node.x}:${node.y}`)).size === map.nodes.length,
  'Kromka global-map node coordinates must be unique');
assert(seed.regions.length === 8 && new Set(seed.regions.map(row => row.id)).size === 8,
  'exactly eight macroregions are required');
assert(plan.worldRevision === 'kromka-1' && plan.spatialSource === 'unity'
  && plan.forbiddenLegacyMotifs.includes('west-ocean'),
  'data/map-plan was not replaced by the Kromka Unity-first plan');

const catalogById = new Map(catalog.locations.map(row => [row.id, row]));
const seedById = new Map(seed.locations.map(row => [row.id, row]));
const generatedById = new Map(generated.nodes.map(row => [row.id, row]));
for (const node of map.nodes) {
  const location = catalogById.get(node.id);
  const authoredPoint = seedById.get(node.id);
  const generatedNode = generatedById.get(node.id);
  assert(location, `world node ${node.id} has no Kromka location definition`);
  assert(authoredPoint, `world node ${node.id} has no Unity layout point`);
  assert(node.locationId === node.id, `${node.id} entry location id drifted`);
  assert(node.x === authoredPoint.x && node.y === authoredPoint.z,
    `${node.id} server entry point (${node.x}, ${node.y}) drifted from the Unity layout `
    + `(${authoredPoint.x}, ${authoredPoint.z})`);
  assert(generatedNode && generatedNode.x === node.x && generatedNode.y === node.y,
    `${node.id} generated world point drifted from data/global-map.json`);
  assert(node.macroRegion === location.macroRegion, `${node.id} macroregion drifted`);
  assert(node.visualProfile === location.visualProfile, `${node.id} visual profile drifted`);
}

// Junctions belong to road geometry, not to nearby POIs. A retired location must
// not change whether two unchanged road polylines meet.
const roads = normalizeGlobalInfrastructure(map.infrastructure, map)
  .filter(route => route.walkable && route.points.length >= 2);
const roadGraph = new Map(roads.map(route => [route.id, new Set()]));
for (let left = 0; left < roads.length; left += 1) {
  for (let right = left + 1; right < roads.length; right += 1) {
    if (infrastructureToInfrastructureDistance(roads[left], roads[right]) > 1.25) continue;
    roadGraph.get(roads[left].id).add(roads[right].id);
    roadGraph.get(roads[right].id).add(roads[left].id);
  }
}
const capitals = ['sluiceCity', 'scrapTown', 'relayStation', 'caravanCamp', 'secondHaven'];
const cityRoads = new Map(['settlement', ...capitals].map(id => {
  const city = map.nodes.find(node => node.id === id);
  assert(city, `faction capital ${id} is missing from the strategic map`);
  const nearby = roads.filter(route => pointToInfrastructureDistance(city, route) <= 32)
    .map(route => route.id);
  assert(nearby.length > 0, `faction capital ${id} has no nearby walkable road`);
  return [id, nearby];
}));
const visitedRoads = new Set(cityRoads.get('settlement'));
const queue = [...visitedRoads];
for (let index = 0; index < queue.length; index += 1) {
  for (const neighbor of roadGraph.get(queue[index])) {
    if (visitedRoads.has(neighbor)) continue;
    visitedRoads.add(neighbor);
    queue.push(neighbor);
  }
}
for (const capital of capitals) {
  assert(cityRoads.get(capital).some(id => visitedRoads.has(id)),
    `faction capital ${capital} is disconnected from the walkable road network`);
}

const sceneCatalog = fs.readFileSync(path.join(root, 'unity-client', 'Assets', 'Scripts',
  'Kromka', 'KromkaLocationSceneCatalog.cs'), 'utf8');
const serverRuntime = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
// Место, стоящее площадкой в своей зоне (zone-sites.js), живёт в сцене сектора.
const siteIds = new Set(JSON.parse(fs.readFileSync(path.join(root, 'data', 'kromka', 'zone-graph.json'), 'utf8'))
  .zones.flatMap(zone => (zone.places || []).filter(place => place.site).map(place => place.locationId)));
for (const location of catalog.locations) {
  assert(siteIds.has(location.id) || sceneCatalog.includes(`"${location.id}"`),
    `Unity scene catalog has no ${location.id}`);
}
assert(serverRuntime.includes("const preserveAuthoredNodePoints = String(src.worldRevision || '') === 'kromka-1'"),
  'server normalization must preserve Kromka entry points');
const builder = fs.readFileSync(path.join(root, 'unity-client', 'Assets', 'Editor',
  'KromkaWorldSceneBuilder.cs'), 'utf8');
for (const token of ['MigrationArrival_SAFE', 'KromkaPlacedObjectAuthoring',
  'EditorSceneManager.SaveScene']) {
  assert(builder.includes(token), `Unity world builder is missing ${token}`);
}

for (const row of migration.safeDestinations) {
  const location = catalogById.get(row.targetLocationId);
  assert(location, `migration target ${row.targetLocationId} does not exist`);
  assert(location.locationType !== 'clan_base' && location.locationType !== 'raid_complex',
    `migration target ${row.targetLocationId} is unsafe`);
  assert(row.spawnId === location.migrationSpawnId,
    `migration spawn ${row.spawnId} does not match ${row.targetLocationId}`);
}

const legacyState = {
  currentLocationId: 'retired_location',
  globalMap: { playerX: 720, playerY: 120, route: [{ x: 1, y: 1 }], travelling: true },
  player: { inventory: [{ id: 'silver', qty: 77 }], reputation: { old_klim: 12 } }
};
const migrated = migrateSavedStateToKromka(legacyState, migration, map);
assert(migrated.migrated && legacyState.worldRevision === 'kromka-1',
  'legacy save did not migrate to kromka-1');
assert(legacyState.currentLocationId === 'scrapTown'
  && legacyState.migrationSpawnId === 'razdolye-gate',
  'legacy north-east coordinates did not reach the safe Razdolye arrival');
assert(legacyState.player.inventory[0].qty === 77 && legacyState.player.reputation.old_klim === 12,
  'world migration must not lose inventory or reputation');
assert(legacyState.globalMap.travelling === false && legacyState.globalMap.route.length === 0,
  'unsafe legacy travel state survived migration');

console.log(`Kromka world revision OK: ${map.nodes.length} nodes, ${map.infrastructure.length} routes, ${Object.keys(map.cells).length} cells`);
