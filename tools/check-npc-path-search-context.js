'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), vm = require('node:vm');
const { NpcPathTileCache } = require('../src/server/npc-path-tile-cache');
const source = fs.readFileSync(require.resolve('../server'), 'utf8');
const production = name => {
  const start = source.indexOf('\nfunction ' + name + '('); assert(start >= 0, name);
  return source.slice(start + 1, source.indexOf('\n}', start) + 2);
};
const room = { id: 'room', dims: { w: 20, h: 20 }, map: Array.from({ length: 20 }, () => Array(20).fill(0)),
  loc: { id: 'fixture', version: 1, bounds: { minX: 0, minZ: 0, maxX: 19, maxZ: 19 } }, blockers: [] };
const profile = {}, probes = [[2, 2], [3, 2], [4, 2], [5, 2]];
const counts = { source: 0, profile: 0, coordinates: 0, recovery: 0 };
const c = vm.createContext({
  npcPathTileCache: new NpcPathTileCache(),
  roomTileDims: r => r.dims, roomLocation: r => r.loc, normalizedLocationPlayableBounds: l => l.bounds,
  inBounds: (x, z, d) => x >= 0 && z >= 0 && x < d.w && z < d.h,
  solidTileValue: v => v === 1,
  tileToWorld: (x, z) => { counts.coordinates++; return { x, z }; },
  roomStaticCollisionObjects: r => { counts.source++; return r.blockers; },
  sectorTerrain: { find: () => { counts.profile++; return profile; } },
  isRoomWalkableWorld: (r, x, z) => !r.blockers.some(p => p.x === x && p.z === z),
  isEnemyBodyBlockedAt: (_r, _actor, x) => { counts.recovery++; return x === 4; },
  roomPlayerCollisionMoveAllowed: () => true,
  findGridPath: options => probes.map(([x, z]) => options.isOpen(x, z))
});
for (const name of ['isRoomWalkableTile', 'isEnemyPathTileOpen', 'findEnemyGridPath'])
  vm.runInContext(production(name), c);
const search = recovery => Array.from(c.findEnemyGridPath(room, 2, 2, 5, 2, recovery));
assert.deepEqual(search(), [true, true, true, true]);
counts.source = counts.profile = counts.coordinates = 0;
assert.deepEqual(search(), [true, true, true, true]);
assert.equal(counts.source, 1, 'The same search reread its static blocker source per tile');
assert.equal(counts.profile, 1, 'The same search reread its surface profile per tile');
assert.equal(counts.coordinates, 0, 'A cached grid answer allocated unnecessary world coordinates');
room.map[2][3] = 1;
assert.deepEqual(search(), [true, false, true, true], 'The live map is read before the cached geometry');
room.map[2][3] = 0; room.blockers = [{ x: 5, z: 2 }];
assert.deepEqual(search(), [true, true, true, false], 'A new search invalidates replaced geometry');
assert.deepEqual(search({ id: 'recovering' }), [true, true, false, false], 'Recovery still checks live actor bodies');
assert(counts.recovery > 0);
room.loc.bounds.maxX = 3;
assert.deepEqual(search(), [true, true, false, false], 'A new search uses current bounds');
room.loc.bounds.maxX = 19; room.blockers = [];
assert.deepEqual(search(), [true, true, true, true]);
assert.equal(c.isEnemyPathTileOpen(room, -1, 2), false);
assert.equal(c.isEnemyPathTileOpen(room, 2.5, 2, 1.1), true, 'Non-grid/radius fallback remains available');
console.log('NPC search context PASS: one source/profile lookup per search, allocation-free warm coordinates, live map/bounds/source edits, recovery bodies and non-grid fallback');
