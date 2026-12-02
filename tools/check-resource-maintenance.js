'use strict';
// Execute production maintenance against mutable room fixtures. Terrain policy
// is real; transport, entry reachability and map collision are fixture inputs.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const tiers = require('../src/server/kromka-tiers');
const gathering = require('../src/server/gathering');
const zoneGrounds = require('../src/server/zone-grounds');
const { createResourceGroundPolicy } = require('../src/server/resource-ground-placement');
const config = tiers.readTieredCatalogs(path.join(__dirname, '../data')).config;
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(text, name) {
  const start = text.indexOf('\nfunction ' + name + '(');
  assert(start >= 0, name);
  return text.slice(start + 1, text.indexOf('\n}', start) + 2);
}
function createRuntime(text = source) {
  const tileTypes = { GRASS: 0, DARK: 4, PATH: 5, ORE: 6, WOOD: 7, OIL: 9 };
  const ctx = vm.createContext({ Map, Set, WeakMap, Array, Object, Math, String, Number,
    TIER_RESOURCE_FILLED_MAP: new WeakMap(), RESOURCE_GROUND_VALIDATED: new WeakMap(),
    SERVER_TIER_FAMILY_BY_RESOURCE: new Map(config.families.map(f => [f.resourceType, f])),
    SERVER_TIER_RESOURCE_MINIMUM: { wood: 3, ore: 3, fiber: 3, oil: 2 },
    SERVER_TIER_RESOURCE_SKIP: new Set(['fixture-skip']), KROMKA_TIER_CONFIG: config,
    gathering, zoneGrounds, ZONE_GROUNDS: { hotspotFactor: 2 }, ZONE_RUNTIME: { cityOf: () => false },
    CITY_TILES: 80, CITY_INNER_TILE_MARGIN: 3, TILE_TYPES: tileTypes,
    roomLocation: r => r.loc, roomTileDims: r => r.dims,
    normalizedLocationPlayableBounds: l => l.bounds,
    serverRoomTier: r => r.tier, serverLocationGrounds: () => null, serverLocationHotspotFamily: () => '',
    tileToWorld: (tx, tz, dims) => ({ x: (tx - dims.w / 2 + .5) * 2, z: (tz - dims.h / 2 + .5) * 2 }),
    locationObjectResourceType: row => row.resourceType || '',
    serverResourceDef: type => ['ore', 'wood', 'fiber', 'oil'].includes(type) ? {} : null,
    serverResourceTile: type => ({ ore: 6, wood: 7, fiber: 7, oil: 9 })[type],
    serverResourceKeepClearTiles: () => [], serverReachableTilesFromEntries: () => null,
    isRoomWalkableWorld: () => true, geometryQueries: 0, policyBuilds: 0
  });
  ctx.resourceGroundPolicy = loc => {
    ctx.policyBuilds++;
    const policy = createResourceGroundPolicy({ definition: loc, isWaterAt: () => false });
    return { reason(...args) { ctx.geometryQueries++; return policy.reason(...args); } };
  };
  for (const name of ['stableSiteResourceHash', 'normalizeServerResourceType', 'clearRoomResourceTile',
    'updateResourceTile', 'roomTileHasResource', 'roomTileHasContainer',
    'relocateProceduralResourcesToGround', 'ensureTierResourceNodes']) vm.runInContext(production(text, name), ctx);
  return ctx;
}
function fixture(rows = [], tier = 3) {
  return { locationId: 'fixture', tier, dims: { w: 40, h: 40 }, environmentVersion: 1,
    loc: { id: 'fixture', version: 1, objects: [], bounds: { minX: 0, minZ: 0, maxX: 39, maxZ: 39 } },
    map: Array.from({ length: 40 }, () => Array(40).fill(0)), containers: new Map(),
    resources: new Map(rows.map(row => [row.id, { type: 'ore', tx: 20, tz: 20, tier, hp: 3, maxHp: 3, ...row }])) };
}
const plain = value => JSON.parse(JSON.stringify(value));
function check() {
  const c = createRuntime();
  const room = fixture([{ id: 'moved', respawnAt: 12345 }]);
  room.loc.objects = [{ id: 'foundation', nativeSupport: true, position: { x: 1, z: 1 }, footprint: { x: 6, z: 6 } }];
  const node = room.resources.get('moved');
  assert.equal(c.relocateProceduralResourcesToGround(room, room.loc), true);
  assert.notDeepEqual([node.tx, node.tz], [20, 20]);
  assert.deepEqual([node.id, node.hp, node.maxHp, node.respawnAt], ['moved', 3, 3, 12345]);
  const after = c.geometryQueries;
  assert.equal(c.relocateProceduralResourcesToGround(room, room.loc), false);
  node.hp = 0; node.respawnAt += 500;
  assert.equal(c.relocateProceduralResourcesToGround(room, room.loc), false);
  assert.equal(c.geometryQueries, after, 'Depletion repeated ground geometry');
  node.tx = 20; node.tz = 20;
  assert.equal(c.relocateProceduralResourcesToGround(room, room.loc), true, 'In-place move was not revalidated');
  for (const mutate of [() => room.map = room.map.map(r => [...r]), () => room.loc.version++,
    () => room.environmentVersion++, () => room.loc.objects = [...room.loc.objects],
    () => node.carcass = true, () => node.carcass = false,
    () => node.authoredObjectId = node.id, () => node.authoredObjectId = '',
    () => room.resources.set('new', { ...node, id: 'new', tx: 6, tz: 6 }),
    () => room.resources.delete('new'), () => room.loc = { ...room.loc }]) {
    const builds = c.policyBuilds;
    mutate(); c.relocateProceduralResourcesToGround(room, room.loc);
    assert(c.policyBuilds > builds, 'Changed placement inputs reused stale validation');
  }
  let scenarios = 0;
  for (let tier = 1; tier <= 5; tier++) {
    const ctx = createRuntime(), r = fixture([
      { id: 'full', hp: 5, maxHp: 5, tier: 1 },
      { id: 'empty', type: 'oil', hp: 0, maxHp: 5, tier: 1, respawnAt: 445566 },
      { id: 'partial', type: 'fiber', hp: 2, maxHp: 5, tier: 1 },
      { id: 'authored', authoredObjectId: 'authored', type: 'ore' },
      { id: 'retired', type: 'scrap' }
    ], tier);
    ctx.serverLocationGrounds = () => ({ families: ['ore', 'fiber', 'oil'] });
    r.loc.objects = [{ id: 'authored', resourceType: 'wood' }];
    const charges = gathering.nodeCharges(config, tier);
    assert.equal(ctx.ensureTierResourceNodes(r, r.loc), true);
    assert(!r.resources.has('retired'));
    assert.equal(r.resources.get('authored').type, 'wood', 'Authored family was replaced by biome quota');
    assert.equal(r.resources.get('full').hp, charges);
    assert.equal(r.resources.get('partial').hp, Math.min(2, charges));
    assert.deepEqual([r.resources.get('empty').hp, r.resources.get('empty').respawnAt], [0, 445566]);
    for (const n of r.resources.values()) assert.deepEqual([n.tier, n.maxHp], [tier, charges]);
    const targets = zoneGrounds.nodeTargets(ctx.ZONE_GROUNDS, ctx.serverLocationGrounds(), 11);
    for (const [type, minimum] of Object.entries(targets))
      assert([...r.resources.values()].filter(n => n.type === type).length >= minimum);
    const before = plain([...r.resources]);
    assert.equal(ctx.ensureTierResourceNodes(r, r.loc), false);
    assert.deepEqual(plain([...r.resources]), before, 'Steady maintenance changed resource identity/state');
    // Removing a node must trigger quota repair, including after a warm pass.
    const removed = [...r.resources.values()].find(n => n.type === 'ore');
    r.resources.delete(removed.id); ctx.clearRoomResourceTile(r, removed);
    ctx.ensureTierResourceNodes(r, r.loc);
    assert([...r.resources.values()].filter(n => n.type === 'ore').length >= targets.ore);
    scenarios++;
  }
  console.log(`Resource maintenance PASS: ${scenarios} tier/biome scenarios, relocation and live invalidation, preserved authored identities, depletion/respawn clocks, quotas and warm reuse.`);
}
if (require.main === module) check();
module.exports = { createRuntime, fixture, plain };
