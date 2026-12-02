'use strict';

// Read-only resource geography for the individual-agent economy model. Execute
// the production placement functions, including their collision tests, without
// starting the server, opening saves, or materializing runtime world sites.
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const tiers = require('../src/server/kromka-tiers');
const gathering = require('../src/server/gathering');
const { createZoneRuntime } = require('../src/server/zone-runtime');
const zoneGraph = require('../src/server/zone-graph');
const zoneRules = require('../src/server/zone-rules');
const zoneGrounds = require('../src/server/zone-grounds');
const { normalizeSites } = require('../src/server/zone-sites');
const { deathLootPolicy } = require('../src/server/kromka-death-loot');
const lairPresentation = require('../src/server/lair-presentation');
const collision = require('../src/server/location-collision');
const spatial = require('../src/server/static-collision-spatial-index');
const { loadModelColliderCatalog, transformedModelBlockers } = require('../src/server/model-colliders');
const { TILES: CITY_TILES, WALL_HALF: CITY_WALL_HALF } = require('../src/server/city-builder');
const ROOT = path.resolve(__dirname, '..');
const json = file => JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
const plain = value => JSON.parse(JSON.stringify(value));

function functionSource(source, name) {
  const signature = source.includes(`function ${name}(`) ? `function ${name}(` : `function* ${name}(`;
  const start = source.indexOf(signature);
  assert(start >= 0, `Missing native resource function ${name}`);
  // Parsing candidates also handles one-line functions, defaults containing
  // braces, comments, regex literals, and template strings. Nothing executes.
  for (let end = source.indexOf('}', start); end >= 0; end = source.indexOf('}', end + 1)) {
    const candidate = source.slice(start, end + 1);
    try { new vm.Script(candidate); return candidate; } catch (error) {
      if (!(error instanceof SyntaxError)) throw error;
    }
  }
  throw new Error(`Unterminated native resource function ${name}`);
}
function constSource(source, name) {
  const match = new RegExp(`(?:^|\\n)const ${name}\\s*=`).exec(source);
  assert(match, `Missing native resource constant ${name}`);
  const start = match.index + (match[0].startsWith('\n') ? 1 : 0);
  let depth = 0;
  for (let i = start; i < source.length; i++) {
    if ('([{'.includes(source[i])) depth++;
    if (')]}'.includes(source[i])) depth--;
    if (source[i] === ';' && depth === 0) return source.slice(start, i + 1);
  }
  throw new Error(`Unterminated native resource constant ${name}`);
}

function moduleFiles(module, files = new Set()) {
  if (!module || files.has(module.filename) || !module.filename.startsWith(ROOT + path.sep)) return files;
  files.add(module.filename);
  for (const child of module.children || []) moduleFiles(child, files);
  return files;
}

function enabledLocations(native) {
  const excluded = new Map(), enabled = new Set();
  for (const loc of Object.values(native.locations)) {
    const reason = loc.randomTemplate || loc.encounterOnly ? 'runtime-encounter-template'
      : loc.privateInstance ? 'private-instance-template'
      : loc.id === 'tutorialCaravanYard' ? 'personal-tutorial-instance'
      : loc.id === 'clanSiege' ? 'temporary-siege-instance' : null;
    if (reason) excluded.set(loc.id, { id: loc.id, reason });
  }
  for (const zone of native.graph.zones) {
    enabled.add(zone.city || zone.id);
    for (const place of zone.places || []) {
      if (place.site || place.hidden) excluded.set(place.locationId, { id: place.locationId,
        reason: place.site ? 'embedded-in-sector' : 'hidden-legacy-place', parentLocationId: zone.city || zone.id });
      else if (!excluded.has(place.locationId)) enabled.add(place.locationId);
    }
  }
  // Interior labs have no global marker: retain the actual authored portal
  // chain rather than mistaking them for inaccessible orphan definitions.
  const queue = [...enabled];
  for (let i = 0; i < queue.length; i++) {
    const loc = native.locations[queue[i]];
    assert(loc, `Missing permanent world location ${queue[i]}`);
    for (const target of [...(loc.transitions || []).map(row => row.to), loc.exit?.to].filter(Boolean)) {
      if (!native.locations[target] || excluded.has(target) || enabled.has(target)) continue;
      enabled.add(target); queue.push(target);
    }
  }
  for (const id of Object.keys(native.locations)) if (!enabled.has(id) && !excluded.has(id))
    excluded.set(id, { id, reason: 'not-in-permanent-world-route' });
  return { enabledLocationIds: [...enabled].filter(id => !excluded.has(id)).sort(),
    excludedLocations: [...excluded.values()].sort((a, b) => a.id.localeCompare(b.id)) };
}

// Cheap route scope for the source graph; it does not paint/scan every room.
// The graph already names every sector/city and every non-site entrance. Only
// interior portal closure needs authored standalone definitions (Core labs).
function buildLocationScope({ dataDir = path.join(ROOT, 'data') } = {}) {
  dataDir = path.resolve(dataDir);
  const graphFile = path.join(dataDir, 'kromka/zone-graph.json'), graph = json(graphFile);
  const locations = {}, files = [__filename, graphFile];
  for (const name of fs.readdirSync(path.join(dataDir, 'locations')).filter(name => /^[a-zA-Z0-9_-]+\.json$/.test(name)).sort()) {
    const file = path.join(dataDir, 'locations', name), loc = json(file); files.push(file);
    assert(loc.id && !locations[loc.id], `Duplicate or missing location identity ${loc.id}`); locations[loc.id] = loc;
  }
  for (const zone of graph.zones) if (!zone.city && !locations[zone.id]) locations[zone.id] = { id: zone.id };
  return { ...enabledLocations({ graph, locations }), sourceFiles: files.sort() };
}

function createResourceRuntime({ catalogs, dataDir = path.join(ROOT, 'data'), respawnMs } = {}) {
  dataDir = path.resolve(dataDir);
  // Terrain is a production singleton tied to this repository's derived data.
  // Refuse a mixed-world adapter instead of silently using foreign geometry.
  assert.equal(dataDir, path.join(ROOT, 'data'), 'Authored resource terrain requires repository data');
  const sectorTerrain = require('../src/server/sector-terrain');
  const sectorBlockers = require('./sector-static-blockers');
  catalogs ||= tiers.readTieredCatalogs(dataDir);
  const files = new Set([path.join(ROOT, 'server.js')]);
  const read = relative => { const file = path.join(dataDir, relative); files.add(file); return json(file); };
  const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
  const locations = {};
  const graph = read('kromka/zone-graph.json');
  const grounds = zoneGrounds.normalizeGrounds(read('kromka/grounds.json'));
  const colliderFile = path.join(ROOT, 'public/assets/models/wasteland/model-colliders.json');
  files.add(colliderFile);
  const terrainCatalog = read('kromka/sector-surfaces.json');
  const blockerFile = path.join(dataDir, 'kromka/sector-static-blockers.json');
  files.add(blockerFile);
  const staticBlockers = sectorBlockers.load(terrainCatalog, sectorTerrain.staticBlockers, blockerFile);
  const context = vm.createContext({
    Object, Array, Map, Set, WeakMap, Math, Number, String, Date,
    clamp: (n, a, b) => Math.max(a, Math.min(b, n)),
    LOCATIONS: locations, KROMKA_TIER_CONFIG: catalogs.config, kromkaTiers: tiers, gathering, lairPresentation,
    ...zoneRules, ...zoneGraph, normalizeSites, deathLootPolicy, zoneGrounds,
    locationObjectPosition: collision.locationObjectPosition,
    locationObjectTags: collision.locationObjectTags,
    circleRotatedBlockerPenalty: collision.circleBlockerPenalty,
    ...spatial, transformedModelBlockers,
    SERVER_MODEL_COLLIDERS: loadModelColliderCatalog(colliderFile),
    sectorTerrain, sectorStaticBlockers: staticBlockers, ZONE_GROUNDS: grounds,
    dangerEcologyState: null,
    CITY_TILES, CITY_INNER_TILE_MARGIN: CITY_TILES / 2 - CITY_WALL_HALF + 3,
    roomLocation: room => locations[room.locationId],
    refreshRoomWorldState: () => {},
    // Geometry-only container initialization calls the native function; loot,
    // clocks, and attached saved bags do not affect new authored node placement.
    currentGameDayIndex: () => 0, securityDifficultyInfo: () => ({}),
    safeName: value => String(value), wastelandSiteStockpileLoot: () => [],
    serverLootRowsForTier: rows => rows, rollWorldContainerLootServer: () => [],
    serverAttachLootBags: () => {},
    process: { env: respawnMs === undefined ? {} : { RESOURCE_RESPAWN_MS: String(respawnMs) } }
  });
  const run = code => vm.runInContext(code, context);
  for (const name of ['TILE', 'MAP_W', 'MAP_H', 'TILE_TYPES', 'DEFAULT_TILE_DIMS',
    'SERVER_FACTION_CAPITAL_LOCATIONS', 'SERVER_FACTION_CAPITAL_LOCATION_IDS',
    'SERVER_CITY_STORAGE_FACTION', 'SERVER_FACTION_CAPITAL_STORAGE', 'SERVER_MODEL_FILE_BY_KEY',
    'ROOM_STATIC_COLLISION_SPATIAL_CELL_SIZE', 'SERVER_RESOURCE_DEFS', 'SERVER_TIER_FAMILY_BY_RESOURCE',
    'SERVER_TIER_RESOURCE_MINIMUM', 'SERVER_TIER_RESOURCE_SKIP', 'TIER_RESOURCE_FILLED_MAP',
    'RESOURCE_RESPAWN_MS']) run(constSource(source, name));
  const functions = [
    'normalizeLocationId', 'safeLocationFileId', 'locationWorldToTilePoint', 'normalizeLocationPoint',
    'locationDefinitionObjectTags', 'locationDefinitionObjectEntity', 'locationDefinitionObjectRole',
    'locationDefinitionObjectModel', 'locationDefinitionObjectIsFactionWarehouse',
    'locationDefinitionObjectIsStorage', 'locationDefinitionObjectIsWarehouse',
    'locationDefinitionObjectIsNpc', 'locationDefinitionObjectIsTrader', 'locationDefinitionPointFromObject',
    'normalizeLocationPvpMode', 'locationPvpMode', 'zoneModeDropsInventory', 'capitalLocationId', 'locationCapitalFaction', 'locationStorageFaction',
    'locationIsFactionCapital', 'locationCapitalStorageObject', 'normalizeLocationDefinition',
    'locationTileDims', 'roomTileDims', 'tileToWorld', 'worldToTile', 'inBounds',
    'normalizedLocationPlayableBounds', 'solidTileValue', 'isRoomWalkableTile', 'isRoomTerrainWalkableTile',
    'isRoomTerrainWalkableWorld', 'isRoomWalkableWorld', 'roomTileHasResource', 'roomTileHasContainer',
    'serverLocationTier', 'serverRoomTier', 'serverResourceYieldItemId', 'normalizeServerResourceType',
    'serverResourceDef', 'serverResourceTile', 'locationObjectResourceType', 'serverModelFileForRef',
    'locationUsesAuthoredRuntime', 'roomStaticCollisionBlockersFromTrader', 'roomStaticCollisionCacheKey',
    'rebuildRoomStaticCollisionSpatialIndex', 'roomStaticCollisionObjects', 'roomStaticCollisionCandidates',
    'circleIntersectsRotatedBlocker', 'roomStaticCollisionBlocksCircle', 'markAuthoredObjectTiles',
    'stableSiteResourceHash', 'clearRoomResourceTile', 'clearSpawnArea', 'spawnRoomWorldContainers',
    'serverResourceKeepClearTiles', 'serverReachableTiles', 'serverReachableTileScan',
    'serverReachableTilesFromEntries', 'serverLocationGrounds', 'serverLocationHotspotFamily',
    'ensureTierResourceNodes', 'updateResourceTile', 'updateRoomResourceRespawns'
  ];
  for (const name of functions) run(functionSource(source, name));
  Object.assign(context, collision.createLocationCollision({ tile: 2, isNpc: context.locationDefinitionObjectIsNpc }));
  context.roomStaticCollisionBlockersFromObject = context.locationObjectBlockers;
  const locationDir = path.join(dataDir, 'locations');
  for (const name of fs.readdirSync(locationDir).filter(name => /^[a-zA-Z0-9_-]+\.json$/.test(name)).sort()) {
    const file = path.join(locationDir, name); files.add(file);
    const raw = json(file), loc = context.normalizeLocationDefinition(raw);
    loc.authored = true; loc.runtimeMode = String(raw.runtimeMode || raw.authoredMode || loc.runtimeMode || 'authored').slice(0, 32);
    if (loc.runtimeMode !== 'procedural' && !Array.isArray(loc.objects)) loc.objects = [];
    assert(!locations[loc.id], `Duplicate authored location ${loc.id}`); locations[loc.id] = loc;
  }
  const zoneRuntime = createZoneRuntime({ graph, zonesDir: path.join(dataDir, 'zones'),
    normalize: context.normalizeLocationDefinition });
  context.ZONE_RUNTIME = zoneRuntime;
  zoneRuntime.registerStubs(locations);
  for (const city of zoneRuntime.cities()) {
    assert(locations[city.locationId], `Missing city ${city.locationId}`);
    locations[city.locationId] = context.normalizeLocationDefinition(zoneRuntime.cityDefinition(city.locationId, locations[city.locationId]));
  }
  for (const id of Object.keys(locations).sort()) {
    if (!zoneRuntime.isZone(id)) continue;
    const authoredFile = path.join(dataDir, 'zones/authored', `${id}.json`);
    if (fs.existsSync(authoredFile)) files.add(authoredFile);
    zoneRuntime.ensure(locations, id);
  }
  // The native runtime loads these generator inputs lazily through its own fs.
  // Include all chunks read by loadZoneCatalog, even if none wins a placement.
  files.add(path.join(dataDir, 'zones/kit.json'));
  for (const name of fs.readdirSync(path.join(dataDir, 'zones/chunks')).filter(name => name.endsWith('.json')).sort())
    files.add(path.join(dataDir, 'zones/chunks', name));
  // Cache validity itself depends on source files read by codeHash(), including
  // the Unity ground contract. Those fs reads are not in Node's require cache.
  const latticeFile = path.join(ROOT, 'src/server/sector-ground-lattice.js');
  const latticeSource = fs.readFileSync(latticeFile, 'utf8');
  for (const relative of vm.runInNewContext(constSource('\n' + latticeSource, 'CODE_FILES') + '\nCODE_FILES;'))
    files.add(path.join(ROOT, relative));
  for (const name of fs.readdirSync(path.join(ROOT, 'unity-client/Assets/Editor')))
    if (/GroundLattice.*\.cs$/i.test(name)) files.add(path.join(ROOT, 'unity-client/Assets/Editor', name));
  // Use the actual authored initializer through its resource initialization.
  // Later actors/world readiness have no role in the initial finite node set.
  const initializer = functionSource(source, 'buildAuthoredRoomWorld');
  const end = initializer.indexOf('  ensureTierResourceNodes(room, loc);');
  assert(end > 0, 'Missing native authored resource initialization');
  run(initializer.slice(0, end + '  ensureTierResourceNodes(room, loc);'.length) + '\n  return true;\n}');
  // Saved world resource sites alter nodes and require explicit world state.
  // The static manifest does not impersonate that runtime state.
  context.ensureWastelandSiteResourceNodes = () => false;
  const nativeRespawnMs = run('RESOURCE_RESPAWN_MS');
  assert(Number.isSafeInteger(nativeRespawnMs) && nativeRespawnMs >= 1000);
  return { catalogs, locations, graph, context, files, nativeRespawnMs, staticBlockerCacheValid: staticBlockers.valid,
    createRoom(id) {
      const loc = locations[id]; assert(loc, `Unknown authored resource location ${id}`);
      const room = { id, locationId: id, resources: new Map(), containers: new Map() };
      return context.buildAuthoredRoomWorld(room, loc) ? room : null;
    },
    respawn: (room, now) => context.updateRoomResourceRespawns(room, now)
  };
}

function buildResources(options = {}) {
  const mode = options.mode || 'actual';
  assert(['actual', 'legacy'].includes(mode), 'Unknown resource manifest mode');
  const catalogs = options.catalogs || options.runtime?.catalogs || tiers.readTieredCatalogs(options.dataDir || path.join(ROOT, 'data'));
  if (mode === 'legacy') {
    const count = options.nodesPerFamilyTier ?? 4;
    assert(Number.isSafeInteger(count) && count >= 0 && count <= 10000, 'Invalid legacy nodesPerFamilyTier');
    const resources = [];
    for (const family of catalogs.config.families) if (family.resourceType && family.resourceType !== 'hide')
      for (let tier = 1; tier <= 5; tier++) for (let i = 0; i < count; i++) {
        const charges = gathering.nodeCharges(catalogs.config, tier);
        resources.push({ id: `node_${family.id}_${tier}_${i}`, itemId: family.raw.ids[tier - 1], charges, maxCharges: charges });
      }
    const files = new Set([__filename]);
    for (const moduleId of ['../src/server/kromka-tiers', '../src/server/gathering'])
      for (const file of moduleFiles(require.cache[require.resolve(moduleId)])) files.add(file);
    for (const relative of ['kromka/items.json', 'kromka/field-recipes.json', 'kromka/tiers.json', 'kromka/culinary.json'])
      files.add(path.join(options.dataDir || path.join(ROOT, 'data'), relative));
    return { version: 1, mode, resources, sourceFiles: [...files].sort(),
      coverage: { scope: 'abstract-family-tier-pools', authoredGeography: false, nodesPerFamilyTier: count } };
  }
  const native = options.runtime || createResourceRuntime({ ...options, catalogs });
  assert.equal(native.catalogs, catalogs, 'Resource runtime must use the requested catalog');
  const scope = enabledLocations(native);
  const resources = [], locations = [], skipped = [], byTier = {}, byType = {}, byLocation = {};
  const selected = new Set(options.locationIds || scope.enabledLocationIds);
  for (const id of selected) assert(native.locations[id], `Unknown selected resource location ${id}`);
  for (const id of Object.keys(native.locations).sort()) {
    if (selected && !selected.has(id)) continue;
    const room = native.createRoom(id);
    if (!room) { skipped.push(id); continue; }
    const loc = native.locations[id], tier = native.context.serverRoomTier(room), locationMode = native.context.locationPvpMode(loc);
    const row = { id, tier, mode: locationMode, kind: native.graph.zones.some(zone => zone.id === id) ? 'sector' : (loc.cityZone ? 'city' : 'location'),
      counts: {}, charges: 0, generated: !!loc.generated, frozen: !!loc.frozen };
    for (const resource of room.resources.values()) {
      assert(!resource.carcass, 'Initial authored resource cannot be a carcass');
      const itemId = native.context.serverResourceYieldItemId(resource, room);
      const family = catalogs.config.families.find(family => family.resourceType === resource.type);
      assert(family && itemId, `Unsupported native permanent resource ${resource.type}`);
      const position = native.context.tileToWorld(resource.tx, resource.tz, native.context.roomTileDims(room));
      resources.push({ id: `${id}:${resource.id}`, sourceId: resource.id, locationId: id,
        itemId, tier: resource.tier, type: resource.type, mode: locationMode, tx: resource.tx, tz: resource.tz, x: position.x, z: position.z,
        charges: resource.hp, maxCharges: resource.maxHp, respawnMs: native.nativeRespawnMs,
        quantityMode: 'native-tier-raw', toolId: family.tool?.id || native.context.serverResourceDef(resource.type).toolId,
        requiredToolTier: gathering.requiredToolTier(catalogs.config, resource.tier),
        cycleMs: gathering.gatherCycleMs(catalogs.config, resource.tier, 0),
        toolCycleMs: gathering.gatherCycleMs(catalogs.config, resource.tier, resource.tier),
        sourceKind: resource.authoredObjectId ? 'authored-object' : 'native-tier-top-up',
        ...(resource.authoredObjectId ? { authoredObjectId: resource.authoredObjectId } : {}) });
      row.counts[resource.type] = (row.counts[resource.type] || 0) + 1; row.charges += resource.hp;
      byTier[tier] = (byTier[tier] || 0) + 1; byType[resource.type] = (byType[resource.type] || 0) + 1;
    }
    byLocation[id] = room.resources.size; locations.push(row);
  }
  assert.equal(new Set(resources.map(row => row.id)).size, resources.length, 'Duplicate global resource identity');
  for (const file of moduleFiles(require.cache[__filename])) native.files.add(file);
  // These are consumed by the provided catalog, and are intentionally recorded
  // even when the caller supplies the already-built deterministic catalog.
  for (const relative of ['kromka/items.json', 'kromka/field-recipes.json', 'kromka/tiers.json', 'kromka/culinary.json'])
    native.files.add(path.join(ROOT, 'data', relative));
  const herbs = catalogs.culinaryConfig?.herbs;
  return plain({ version: 1, mode, resources, sourceFiles: [...native.files].sort(),
    enabledLocationIds: [...selected].sort(), excludedLocations: scope.excludedLocations,
    summary: { nodeCount: resources.length, locationCount: locations.length, byTier, byType, byLocation,
      totalCharges: resources.reduce((n, row) => n + row.charges, 0), respawnMs: native.nativeRespawnMs },
    locations, coverage: { scope: options.locationIds ? 'explicit-location-fixture' : 'one-initial-room-per-enabled-permanent-location', authoredGeography: true,
      nativePlacement: true, nativeTerrainAndStaticCollision: true, nativeInitialContainers: true,
      staticBlockerCacheValid: native.staticBlockerCacheValid, runtimeWorldSites: false,
      transientCarcasses: 'created by actual kills, not seeded', unsupportedWaterNodes: true,
      excludedProceduralLocations: skipped,
      fiberByproduct: herbs ? { itemId: herbs.id || 'culinaryHerbs', chance: herbs.gatherChance,
        scope: 'native gathering executor must apply; not extra seeded stock' } : null,
      limitations: ['No saved site output overrides or ephemeral room multiplicity',
        'Initial map nodes do not assert travel reachability between locations or competition with NPC workers'] } });
}

module.exports = { buildResources, createResourceRuntime, enabledLocations, buildLocationScope };
