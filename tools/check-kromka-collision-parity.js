'use strict';

// A Kromka location file and its Unity scene are two copies of one authored world:
// the client draws and collides with the scene, the authoritative server reads the
// data, and KromkaWorldSceneExporter turns one into the other. Where they disagree a
// full export silently rewrites the data — and until then the server and the client
// simply play different levels. Every such drift is asserted here:
//   rows        a static row without a scene object is invisible on the client and used
//               to be deleted by the export (18 story objectives and lab shafts);
//   collision   319 rows said "none" under markers that said "blocks";
//   tags        the export copies them from the marker (a quest antenna would have lost
//               `quest-object`, the tutorial cot would have got its sleep tags back);
//   parts       801 of 802 buildings blocked a 2x2 m placeholder on the server while
//               the client blocked their real colliders; the footprint is their extent.
// The geometry is recomputed from the scene YAML with the exporter's own rules
// (tools/kromka-walk-collision.js) and then rebuilt the way the server does it.

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const {
  collisionBlocksMovement,
  locationScenePath,
  readMarkerColliders,
  readNpcPlacements,
  readPlacedObjectMarkers
} = require('./kromka-scene-markers');
const { colliderFootprint, colliderShapes, MIN_PART_SIZE, walkCollisionParts } = require('./kromka-walk-collision');
const { createLocationCollision } = require('../src/server/location-collision');
const perimeter = require('../src/server/world-perimeter-wall').create(
  require('../data/kromka/world-perimeter-wall.json'), require('../data/kromka/zone-graph.json'));
const damMeshes = require('../data/kromka/stvor-dam-body.json').inputs.nativeAssets;

const ROOT = path.resolve(__dirname, '..');
const locationsDir = path.join(ROOT, 'data', 'locations');
// The exporter rounds to a millimetre; float32 in Unity against float64 here can tip
// a value across a rounding edge, never further.
const TOLERANCE = 0.0015;
// Some authored positions round in both the collider transform and its marker.
const PART_CENTER_TOLERANCE = 0.0025;
const { locationObjectBlockers } = createLocationCollision({ tile: 2 });

// KromkaWorldSceneExporter.IsLiveServerObject: actors are spawned by the server, the
// scene holds no object for them.
function isLiveRow(row) {
  const kind = String(row?.entity?.kind || '');
  if (['npc', 'enemy', 'creature', 'player'].includes(kind)) return true;
  return (Array.isArray(row?.tags) ? row.tags : []).some(tag => ['npc', 'living', 'hostile', 'mutant'].includes(tag));
}

function close(a, b) {
  return Math.abs(Number(a) - Number(b)) <= TOLERANCE;
}

function samePart(expected, actual) {
  if (!actual || typeof actual !== 'object') return false;
  if (!['x', 'z'].every(axis => Math.abs(expected.center[axis] - actual.center?.[axis]) <= PART_CENTER_TOLERANCE)) return false;
  if (expected.radius !== undefined) return actual.size === undefined && close(expected.radius, actual.radius);
  return actual.radius === undefined
    && close(expected.size.x, actual.size?.x) && close(expected.size.z, actual.size?.z)
    && close(expected.rotationY || 0, actual.rotationY || 0);
}

// Parts form a set: Unity lists colliders in hierarchy order, the scene file in
// document order, and the server does not care about either.
function sameSet(expected, actual, same) {
  if (expected.length !== actual.length) return false;
  const used = new Set();
  return expected.every(item => {
    const index = actual.findIndex((candidate, at) => !used.has(at) && same(item, candidate));
    if (index < 0) return false;
    used.add(index);
    return true;
  });
}

// The server's blocker against the scene's shape, both in world space: what finally
// has to be equal, whatever the row's position, yaw and scale did in between.
function sameWorldShape(shape, blocker) {
  const within = 0.02;
  if (Math.hypot(shape.x - blocker.x, shape.z - blocker.z) > within) return false;
  if (shape.radius !== undefined) return blocker.round === true && Math.abs(blocker.halfX - shape.radius) <= within;
  if (blocker.round) return false;
  const turned = Math.abs(Math.sin(shape.yaw + blocker.rotationY));
  const swapped = Math.abs(Math.cos(shape.yaw + blocker.rotationY));
  const sizes = (halfX, halfZ) => Math.abs(halfX * 2 - shape.sizeX) <= within && Math.abs(halfZ * 2 - shape.sizeZ) <= within;
  return (turned <= 0.003 && sizes(blocker.halfX, blocker.halfZ)) || (swapped <= 0.003 && sizes(blocker.halfZ, blocker.halfX));
}

function coveredByPerimeter(shape, blockers) {
  if (shape.kind !== 'box' || !['Solid perimeter body', 'Water world boundary (no concrete)'].includes(shape.name)) return false;
  return blockers.some(blocker => shape.corners.every(([x, , z]) =>
    Math.abs(x - blocker.x) <= blocker.halfX + TOLERANCE && Math.abs(z - blocker.z) <= blocker.halfZ + TOLERANCE));
}

function externalDamCollision(locationId) {
  const native = damMeshes[locationId];
  if (!native) return undefined;
  // The dam uses native meshes and separately exported server blockers.
  require('./check-stvor-dam-body');
  require('./check-stvor-dam-railings');
  const guid = file => /^guid: ([0-9a-f]{32})/m.exec(fs.readFileSync(path.join(ROOT, file + '.meta'), 'utf8'))[1];
  const body = guid(native.file);
  const rails = guid(`unity-client/Assets/Art/Kromka/DamSafety/${locationId}-guards.asset`);
  const identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0];
  return ({ name, owner, reference, matrix }) => !owner && matrix?.every((value, i) => value === identity[i])
    && ((name === 'StvorCrestGuards' && reference?.includes(`guid: ${rails}`))
      || (/^Stvor(?:Abutment_\d+|DamConcreteBody|DamCrestWalkSurface|OutletConcrete_stvor_flow_gate_\d+)$/.test(name)
        && reference?.includes(`guid: ${body}`)));
}

const failures = {
  unexported: [], unmarked: [], collision: [], flag: [], tags: [], parts: [], strayParts: [], footprint: [], rebuilt: [],
  ground: [], npcs: []
};

// Дружелюбные НПС стоят в сценах префабом KromkaNpc: место, поворот и облик
// правят там, а экспорт пишет их в строку. Разойдись сцена с данными —
// сервер поставит НПС не туда, куда его поставили руками.
const NPC_PREFAB_GUID = (fs.readFileSync(path.join(ROOT, 'unity-client', 'Assets', 'Prefabs', 'Kromka', 'KromkaNpc.prefab.meta'), 'utf8')
  .match(/guid: ([0-9a-f]+)/) || [])[1];
const friendlyNpc = row => row?.entity?.kind === 'npc' && row.entity.hostileToPlayer !== true
  && row.entity.scenePlaced !== false
  && !['monster', 'raider'].includes(String(row.entity.role || ''));
const angleGap = (a, b) => Math.abs(Math.atan2(Math.sin(a - b), Math.cos(a - b)));
let npcCount = 0;
let scenes = 0;
let pairs = 0;
let blocking = 0;
let partCount = 0;
const requested=(process.env.ROA_COLLISION_IDS||'').split(',').filter(Boolean);
const selected=requested.length?new Set(requested):null;
const matched=new Set();
const coreAppearance=JSON.parse(fs.readFileSync(path.join(ROOT,'data','kromka','room-appearance-layouts','coreZone.json'),'utf8'));
const coreRetiredIds=new Set(coreAppearance.remove||[]);
const retiredCoreMarker=id=>id==='market_stairs'
  || ['room_coreZone_transport_','room_coreZone_platform_','room_coreZone_boarding_',
    'platform_','outpostDepot_','outpostPump_','outpostRelay_']
    .some(prefix=>id.startsWith(prefix));

// Секторы мира, закреплённые в своих сценах, — такие же авторские локации,
// только их определения лежат в data/zones/authored: за ними тот же надзор.
const zonesDir = path.join(ROOT, 'data', 'zones', 'authored');
const definitionFiles = [
  ...fs.readdirSync(locationsDir).filter(name => name.endsWith('.json')).sort()
    .map(name => path.join(locationsDir, name)),
  ...(fs.existsSync(zonesDir)
    ? fs.readdirSync(zonesDir).filter(name => name.endsWith('.json')).sort().map(name => path.join(zonesDir, name))
    : [])
];

for (const definitionFile of definitionFiles) {
  const file = path.basename(definitionFile);
  const definition = JSON.parse(fs.readFileSync(definitionFile, 'utf8'));
  if(selected&&!selected.has(definition.id))continue;
  const scenePath = locationScenePath(definition, ROOT);
  if (!scenePath) continue;
  matched.add(definition.id);
  assert(fs.existsSync(scenePath), `${file}: Unity scene ${definition.unityScene} is missing`);
  const markers = readPlacedObjectMarkers(scenePath);
  assert(markers.size > 0, `${file}: ${definition.unityScene} has no placed-object markers`);
  const colliders = readMarkerColliders(scenePath, { externalMesh: externalDamCollision(definition.id) });
  const perimeterBlockers = perimeter.blockers(definition.id);
  const sceneOwned = colliders.get('') || [];
  const isAuthoredFloor = shape => shape.authoredWalkFloor || shape.kind === 'authored-floor';
  const unowned = sceneOwned.filter(shape => !isAuthoredFloor(shape) && !coveredByPerimeter(shape, perimeterBlockers));
  assert(!unowned.length,
    `${file}: solid colliders without server blockers: ${unowned.map(shape => shape.name).join(', ')}`);
  scenes += 1;

  const rows = new Map((Array.isArray(definition.objects) ? definition.objects : [])
    .filter(row => row && row.id)
    .map(row => [String(row.id), row]));
  for (const [id, row] of rows)
    if (!isLiveRow(row) && !markers.has(id)) failures.unmarked.push(`${file}: ${id} (${row.model || row.role || 'no model'})`);

  // The floor is a marker of its own, and a body that walks off its edge falls out
  // of the world: a camp's 76 m ground under a 160 m city dropped the player at the
  // gate. The map is the walkable rectangle, so the floor has to cover all of it.
  const floor = [...markers.values()].filter(marker => marker.role === 'terrain')
    .flatMap(marker => colliders.get(marker.id) || [])
    .concat(sceneOwned.filter(isAuthoredFloor))
    .flatMap(shape => shape.corners || shape.vertices || []);
  const mapWidth = Number(definition.map?.width) || 0;
  const mapDepth = Number(definition.map?.depth) || 0;
  const npcRows = (Array.isArray(definition.objects) ? definition.objects : []).filter(friendlyNpc);
  const npcPlaced = readNpcPlacements(scenePath, NPC_PREFAB_GUID);
  const npcById = new Map(npcPlaced.map(npc => [npc.id, npc]));
  for (const row of npcRows) {
    npcCount += 1;
    const placed = npcById.get(String(row.id));
    if (!placed) {
      failures.npcs.push(`${file}: ${row.id} has no KromkaNpc in the scene (Кромка → НПС → Расставить НПС во всех сценах)`);
      continue;
    }
    const moved = Math.hypot(placed.x - Number(row.position?.x || 0), placed.z - Number(row.position?.z || 0));
    if (moved > 0.05) failures.npcs.push(`${file}: ${row.id} stands ${moved.toFixed(2)} m from its row — the scene was not exported`);
    if (angleGap(placed.yaw, Number(row.rotation?.y || 0)) > 0.02)
      failures.npcs.push(`${file}: ${row.id} faces another way than its row`);
    const look = row.entity.appearance || {};
    const differs = ['sex', 'hairId', 'hairColorId'].filter(key => look[key] !== placed.appearance[key]);
    if (differs.length) failures.npcs.push(`${file}: ${row.id} looks different in the scene (${differs.join(', ')})`);
    const outfit = row.entity.equipment || {};
    const worn = ['weapon', 'armor', 'helmet', 'boots', 'backpack']
      .filter(slot => (outfit[slot] || (slot === 'weapon' ? 'fists' : '')) !== placed.equipment[slot]);
    if (worn.length) failures.npcs.push(`${file}: ${row.id} is dressed differently in the scene (${worn.join(', ')})`);
  }
  for (const placed of npcPlaced) {
    // Legacy platform guards are editor-only NPC previews. They have no server
    // actor after the Core redesign and are removed by the next scene sync.
    if(definition.id==='coreZone' && retiredCoreMarker(placed.id) && !npcRows.some(row=>String(row.id)===placed.id))continue;
    if (!npcRows.some(row => String(row.id) === placed.id))
      failures.npcs.push(`${file}: the scene holds NPC ${placed.id || '(no id)'} the data does not know`);
  }

  if (mapWidth > 0 && mapDepth > 0) {
    if (!floor.length) failures.ground.push(`${file}: the terrain marker carries no floor collider`);
    else {
      const reach = (index, sign) => sign * floor.reduce((max, corner) => Math.max(max, sign * corner[index]), -Infinity);
      const covered = reach(0, -1) <= -mapWidth / 2 + 0.5 && reach(0, 1) >= mapWidth / 2 - 0.5
        && reach(2, -1) <= -mapDepth / 2 + 0.5 && reach(2, 1) >= mapDepth / 2 - 0.5;
      if (!covered)
        failures.ground.push(`${file}: map ${mapWidth}x${mapDepth} m, floor `
          + `x ${reach(0, -1).toFixed(1)}..${reach(0, 1).toFixed(1)}, z ${reach(2, -1).toFixed(1)}..${reach(2, 1).toFixed(1)}`);
    }
  }

  for (const marker of markers.values()) {
    // The exporter skips terrain markers: the ground has no server row.
    if (marker.role === 'terrain') continue;
    const row = rows.get(marker.id);
    if (!row) {
      // The shipped scene still carries retired architecture until the Core
      // appearance bake removes it. The client deactivates these exact roots
      // (including colliders) on load; a future export must remove them too.
      if(definition.id==='coreZone' && retiredCoreMarker(marker.id) && coreRetiredIds.has(marker.id))continue;
      failures.unexported.push(`${file}: ${marker.id}`);
      continue;
    }
    pairs += 1;
    const where = `${file}: ${marker.id} (${row.model || marker.archetype})`;
    const dataBlocks = collisionBlocksMovement(row.collision);
    if (dataBlocks !== marker.blocksMovement) {
      failures.collision.push(`${where} collision "${row.collision}" vs marker _blocksMovement ${marker.blocksMovement ? 1 : 0}`);
      continue;
    }
    if (JSON.stringify(row.tags || []) !== JSON.stringify(marker.tags))
      failures.tags.push(`${where} data ${JSON.stringify(row.tags || [])} vs marker ${JSON.stringify(marker.tags)}`);

    const solid = colliders.get(marker.id) || [];
    const shapes = solid.flatMap(colliderShapes)
      .filter(shape => (shape.radius !== undefined ? shape.radius * 2 : Math.min(shape.sizeX, shape.sizeZ)) >= MIN_PART_SIZE);
    if (marker.blocksMovement !== shapes.length > 0) {
      failures.flag.push(`${where} marker _blocksMovement ${marker.blocksMovement ? 1 : 0} but the scene has `
        + `${shapes.length ? shapes.length + ' collider shapes' : 'no collider'} at body height`);
      continue;
    }

    const footprint = colliderFootprint(solid);
    const purelyWalkableFloor = !marker.blocksMovement && solid.some(isAuthoredFloor) && row.footprint === undefined;
    if (footprint && !purelyWalkableFloor && !(close(footprint.x, row.footprint?.x) && close(footprint.z, row.footprint?.z)))
      failures.footprint.push(`${where} data ${JSON.stringify(row.footprint)} vs scene ${JSON.stringify(footprint)}`);

    if (!marker.blocksMovement) {
      if (row.collisionParts !== undefined) failures.strayParts.push(where);
      continue;
    }
    blocking += 1;
    const expected = walkCollisionParts(solid, row);
    const actual = Array.isArray(row.collisionParts) ? row.collisionParts : [];
    partCount += actual.length;
    if (!sameSet(expected, actual, samePart)) {
      failures.parts.push(`${where} data has ${actual.length} parts, the scene gives ${expected.length}: `
        + `${JSON.stringify(expected.find(part => !actual.some(candidate => samePart(part, candidate))) || null)} is missing`);
      continue;
    }
    const blockers = locationObjectBlockers(row);
    if (!sameSet(shapes, blockers, sameWorldShape))
      failures.rebuilt.push(`${where} the server builds ${blockers.length} blockers that do not match the scene's ${shapes.length} shapes`);
  }
}

assert(scenes > 0 && pairs > 0, 'no Kromka location row was paired with a Unity scene marker');
if(selected)assert.deepStrictEqual([...selected].filter(id=>!matched.has(id)),[], 'Selected collision scenes are missing');
assert.deepStrictEqual(failures.unexported, [],
  'Unity scene markers without a data/locations row (the scene was never exported)');
assert.deepStrictEqual(failures.unmarked, [],
  'static data/locations rows without a Unity scene object: invisible on the client, and a row the export does not own '
  + '(Unity menu: Кромка/Авторинг/Дополнить сцены маркерами строк data)');
assert.deepStrictEqual(failures.collision, [],
  'data/locations collision disagrees with the Unity marker; a scene export would silently flip it');
assert.deepStrictEqual(failures.flag, [],
  'a marker\'s movement flag disagrees with the scene colliders a walking body can touch');
assert.deepStrictEqual(failures.tags, [],
  'data/locations tags disagree with the Unity marker; a scene export would silently replace them');
assert.deepStrictEqual(failures.strayParts, [], 'rows that do not block movement carry collisionParts');
assert.deepStrictEqual(failures.parts, [],
  'data/locations collisionParts disagree with the scene colliders: the server and the client block different ground');
assert.deepStrictEqual(failures.footprint, [],
  'data/locations footprint disagrees with the extent of the scene colliders; a scene export would rewrite it');
assert.deepStrictEqual(failures.rebuilt, [],
  'the server does not rebuild the scene\'s collider shapes from collisionParts');
assert.deepStrictEqual(failures.npcs, [],
  'friendly NPCs in the scenes disagree with their rows: export the scene or lay the NPCs out again');
assert.deepStrictEqual(failures.ground, [],
  'the scene floor does not cover the location map: a player walking there falls through the world');

console.log(`Kromka scene parity OK: ${pairs} rows in ${scenes} Unity scenes match their markers in row set, collision and tags; `
  + `${blocking} block movement with ${partCount} collision parts the server rebuilds exactly; ${npcCount} friendly NPCs stand, look and dress in their scenes as their rows say.`);
