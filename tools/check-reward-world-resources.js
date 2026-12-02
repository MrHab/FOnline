'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const tiers = require('../src/server/kromka-tiers');
const gathering = require('../src/server/gathering');
const { buildResources, createResourceRuntime, enabledLocations, buildLocationScope } = require('./reward-world-resources');
const ROOT = path.resolve(__dirname, '..');
const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const untouched = digest(catalogs), startedAt = Date.now();
const runtime = createResourceRuntime({ catalogs });
const scope = enabledLocations(runtime);
assert.deepEqual(buildLocationScope().enabledLocationIds, scope.enabledLocationIds, 'cheap authored route scope matches native generated runtime');
assert.equal(runtime.graph.zones.length, 197);
assert.equal(runtime.nativeRespawnMs, 900000);
assert.equal(new Set(scope.enabledLocationIds).size, scope.enabledLocationIds.length);
for (const zone of runtime.graph.zones) assert(scope.enabledLocationIds.includes(zone.city || zone.id));
assert(scope.enabledLocationIds.includes('coreLabAlloy'), 'interior lab follows its real portal chain');
for (const id of ['resourceIronMine', 'roadOutpost', 'resourceDryWaterPump']) {
  assert(!scope.enabledLocationIds.includes(id), `${id} already stands inside its actual sector`);
  assert.equal(scope.excludedLocations.find(row => row.id === id).reason, 'embedded-in-sector');
}
for (const id of ['randomAshGrove', 'personalBase', 'clanSiege', 'tutorialCaravanYard'])
  assert(!scope.enabledLocationIds.includes(id), `${id} must not fabricate a permanent shared resource pool`);

// Real authored tutorial fixture deliberately has no native top-up. Preserve
// both native resource IDs, positions, resource groups, and exact tier charges.
const room = runtime.createRoom('tutorialCaravanYard');
const originalIds = [...room.resources.keys()].sort();
assert.deepEqual(originalIds, ['yard_ore', 'yard_wood']);
for (const resource of room.resources.values()) {
  const authored = runtime.locations.tutorialCaravanYard.objects.find(row => row.id === resource.id);
  assert(authored);
  const position = authored.position || authored;
  const tile = runtime.context.worldToTile(position.x, position.z, runtime.context.roomTileDims(room));
  assert.equal(resource.tx, tile.tx); assert.equal(resource.tz, tile.tz);
  assert.equal(resource.hp, gathering.nodeCharges(catalogs.config, 1));
  assert.equal(resource.maxHp, resource.hp);
}
const node = room.resources.get('yard_ore'), initialCharges = node.hp;
const session = gathering.beginGatherSession({ config: catalogs.config, resource: node,
  player: { x: 0, z: 0 }, roomId: room.id, now: 1000 });
let units = 0, now = session.readyAt;
while (node.hp > 0) {
  assert(gathering.checkGatherCycle(catalogs.config, session,
    { resourceId: node.id, roomId: room.id, player: { x: 0, z: 0 }, now }).ok);
  node.hp--; units++;
  gathering.advanceGatherSession(session, now); now = session.readyAt;
}
assert.equal(units, initialCharges, 'one whole charge per native completed cycle');
node.depletedAt = now; node.respawnAt = now + runtime.nativeRespawnMs;
runtime.context.updateResourceTile(room, node);
const depleted = JSON.stringify(node);
assert.equal(runtime.respawn(room, node.respawnAt - 1), false);
assert.equal(JSON.stringify(node), depleted, 'not restored one millisecond early');
const restored = { ...node };
room.resources = new Map(JSON.parse(JSON.stringify([...room.resources])));
const restarted = room.resources.get(node.id);
assert.equal(runtime.respawn(room, restarted.respawnAt), true);
assert.equal(restarted.hp, initialCharges);
assert.equal(restarted.maxHp, initialCharges);
assert.equal(restarted.respawnAt, 0);
assert.equal(restarted.depletedAt, 0);
assert.deepEqual([...room.resources.keys()].sort(), originalIds, 'regeneration preserves local identities');
assert.equal(restarted.id, restored.id); assert.equal(restarted.tx, restored.tx); assert.equal(restarted.tz, restored.tz);
assert.equal(runtime.respawn(room, now + runtime.nativeRespawnMs + 1), false, 'repeated tick creates no extra charges');

const carcass = gathering.carcassResource(catalogs.config,
  { enemyId: 'actual_dead_beast', tx: 10, tz: 11, tier: 3, charges: 2, now: 100 });
room.resources.set(carcass.id, carcass);
assert.equal(runtime.respawn(room, carcass.expiresAt), true);
assert(!room.resources.has(carcass.id), 'native carcass expires rather than regenerating');

// Full deterministic authored world; all checks below exercise the manifest,
// not spellings of source code. Build the expensive geometry only once.
const manifest = buildResources({ catalogs, runtime });
assert.deepEqual(manifest.enabledLocationIds, scope.enabledLocationIds);
assert.equal(manifest.summary.locationCount, scope.enabledLocationIds.length);
assert(manifest.resources.length > 1000, 'native zone objects are not four artificial nodes per family/tier');
assert.equal(new Set(manifest.resources.map(row => row.id)).size, manifest.resources.length);
const itemById = new Map(catalogs.itemCatalog.items.map(row => [row.id, row]));
for (const resource of manifest.resources) {
  assert.equal(resource.id, `${resource.locationId}:${resource.sourceId}`);
  assert.equal(itemById.get(resource.itemId)?.tier, resource.tier);
  assert.equal(resource.charges, gathering.nodeCharges(catalogs.config, resource.tier));
  assert.equal(resource.maxCharges, resource.charges);
  assert.equal(resource.respawnMs, runtime.nativeRespawnMs);
  assert.equal(resource.mode, runtime.context.locationPvpMode(runtime.locations[resource.locationId]));
  assert.equal(resource.requiredToolTier, gathering.requiredToolTier(catalogs.config, resource.tier));
  assert.equal(resource.quantityMode, 'native-tier-raw');
  assert(['ore', 'wood', 'fiber', 'oil'].includes(resource.type));
  assert(Number.isFinite(resource.x) && Number.isFinite(resource.z));
}
for (let tier = 1; tier <= 5; tier++) assert(manifest.summary.byTier[tier] > 0);
assert(!manifest.resources.some(row => ['water', 'scrap', 'food', 'hide'].includes(row.type)));
assert(manifest.resources.some(row => row.sourceKind === 'authored-object'));
assert(manifest.resources.some(row => row.sourceKind === 'native-tier-top-up'));
assert(!manifest.resources.some(row => row.locationId === 'resourceIronMine'));
const actualSector = manifest.resources.filter(row => row.locationId === 'z_02_12');
assert(actualSector.length > 11, 'native sector keeps its many authored resource objects');
const retry = buildResources({ catalogs, runtime, locationIds: ['z_02_12'] });
assert.deepEqual(retry.resources, actualSector, 'same native seed/collision map preserves every ID and position');
assert.equal(digest(catalogs), untouched, 'manifest must not mutate caller catalogs');
assert.equal(JSON.stringify(JSON.parse(JSON.stringify(manifest))), JSON.stringify(manifest), 'restart-safe JSON');
for (const file of manifest.sourceFiles) assert(fs.statSync(file).isFile(), `missing consumed input ${file}`);
for (const relative of ['server.js', 'data/kromka/zone-graph.json', 'data/kromka/grounds.json',
  'data/zones/authored/z_02_12.json', 'data/kromka/sector-surfaces.json', 'data/kromka/sector-static-blockers.json',
  'src/server/zone-builder.js', 'src/server/location-collision.js', 'src/server/sector-terrain.js',
  'unity-client/Assets/Scripts/World/RoaSectorSurface.cs'])
  assert(manifest.sourceFiles.includes(path.join(ROOT, relative)), `consumed source omitted: ${relative}`);

const legacy = buildResources({ catalogs, mode: 'legacy' });
assert.equal(legacy.resources.length, 80);
assert.deepEqual(legacy.resources[0], { id: 'node_metal_1_0', itemId: 'ore', charges: 5, maxCharges: 5 });
assert.equal(legacy.coverage.authoredGeography, false);
console.log(JSON.stringify({ ok: true, check: 'reward-world-resources', durationMs: Date.now() - startedAt,
  summary: manifest.summary, excludedLocations: manifest.excludedLocations.length,
  sourceFiles: manifest.sourceFiles.length, fiberByproduct: manifest.coverage.fiberByproduct,
  limitations: manifest.coverage.limitations }));
