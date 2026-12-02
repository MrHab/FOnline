'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), path = require('node:path'), vm = require('node:vm');
const { NpcPathTileCache } = require('../src/server/npc-path-tile-cache');
const cache = new NpcPathTileCache(), room = { map: [] }, loc = { id: 'fixture', version: 1 };
let bounds = {}, dims = { w: 20, h: 20 }, profile = {}, blockers = [];
const tiles = () => cache.tiles(room, loc, bounds, dims, profile, blockers);
let previous = tiles(); previous[12] = 1;
assert.equal(tiles()[12], 1);
for (const change of [() => room.map = [], () => loc.version++, () => bounds = {},
  () => dims = { w: 21, h: 20 }, () => profile = {}, () => blockers = [],
  ...['waterVertices', 'waterIndices', 'waterEdges', 'bridges', 'railInfrastructure'].map(key => () => profile[key] = [])]) {
  change(); const next = tiles(); assert.notEqual(next, previous); assert.equal(next[12], 0); previous = next; previous[12] = 1;
}
assert.equal(cache.tiles(room, loc, bounds, { w: 100000, h: 100000 }, profile, blockers), null);
assert.equal(cache.tiles(room, loc, bounds, { w: 1.5, h: 2 }, profile, blockers), null);

// Execute the production tile helper and compare every answer with its actual
// uncached terrain/collision path, including the authored lake/bridge sectors.
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = source.indexOf('\nfunction ' + name + '('); assert(start >= 0);
  const firstLine = source.slice(start + 1, source.indexOf('\n', start + 1));
  return firstLine.endsWith('}') ? firstLine : source.slice(start + 1, source.indexOf('\n}', start) + 2);
}
const terrain = require('../src/server/sector-terrain');
const { circleBlockerPenalty } = require('../src/server/location-collision');
let waterQueries = 0;
const context = vm.createContext({ TILE: 2,
  TILE_TYPES: { GRASS: 0, TREE: 1, ROCK: 2, WATER: 3, DARK: 4, PATH: 5, ORE: 6, WOOD: 7, RUIN: 8, OIL: 9 },
  npcPathTileCache: new NpcPathTileCache(),
  roomTileDims: r => r.dims, roomLocation: r => r.loc, normalizedLocationPlayableBounds: l => l.bounds,
  inBounds: (x, z, d) => x >= 0 && z >= 0 && x < d.w && z < d.h,
  tileToWorld: (x, z, d) => ({ x: (x - d.w / 2 + .5) * 2, z: (z - d.h / 2 + .5) * 2 }),
  sectorTerrain: { find: terrain.find, isWaterAt(...args) { waterQueries++; return terrain.isWaterAt(...args); } },
  roomStaticCollisionObjects: r => r.blockers,
  roomStaticCollisionBlocksCircle: (r, x, z, radius) => r.blockers.some(b => circleBlockerPenalty(x, z, radius, b) > .0001)
});
for (const name of ['solidTileValue', 'isRoomWalkableTile', 'isRoomTerrainWalkableWorld', 'isRoomWalkableWorld', 'isEnemyPathTileOpen'])
  vm.runInContext(production(name), context);
let comparisons = 0;
const compare = (r, tx, tz, radius = .32) => {
  const pos = context.tileToWorld(tx, tz, r.dims);
  const expected = context.isRoomWalkableTile(r, tx, tz) && context.isRoomWalkableWorld(r, pos.x, pos.z, radius);
  assert.equal(context.isEnemyPathTileOpen(r, tx, tz, radius), expected, `${r.loc.id}:${tx},${tz}/${radius}`);
  const before = waterQueries;
  assert.equal(context.isEnemyPathTileOpen(r, tx, tz, radius), expected);
  if (radius === .32 && Number.isInteger(tx) && Number.isInteger(tz)) assert.equal(waterQueries, before, 'Warm path tile repeated water geometry');
  comparisons++;
};
for (const p of require('../data/kromka/sector-surfaces.json').profiles) {
  const w = p.width / 2, h = p.depth / 2;
  const r = { dims: { w, h }, loc: { id: p.locationId, version: 1, bounds: { minX: 0, minZ: 0, maxX: w - 1, maxZ: h - 1 } },
    map: Array.from({ length: h }, () => Array(w).fill(0)), blockers: [
      { x: 1, z: 1, halfX: 3, halfZ: .3, rotationY: .7 }
    ] };
  for (let i = 0; i < 160; i++) compare(r, (i * 37 + 11) % w, (i * 53 + 29) % h);
  for (const [x, z] of [[-1, 0], [w, 0], [25.5, 42], [w - 1, h - 1]]) compare(r, x, z);
  compare(r, 25.5, 42, 1.1);
  compare(r, 25, 42); r.map[42][25] = 1; compare(r, 25, 42); r.map[42][25] = 0; compare(r, 25, 42);
  r.blockers = [{ ...r.blockers[0], ...context.tileToWorld(25, 42, r.dims), halfX: 1, halfZ: 1 }]; compare(r, 25, 42);
  r.blockers = []; compare(r, 25, 42);
}
console.log(`NPC path tile cache PASS: ${comparisons} authoritative comparisons over all 197 sectors, warm-query reuse, live tile changes, source invalidation and allocation bounds.`);
