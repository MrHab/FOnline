'use strict';
const assert = require('node:assert/strict');
const lattice = require('../src/server/sector-ground-lattice');
const view = new DataView(new ArrayBuffer(4));
const bits = n => { view.setFloat32(0, n, true); return view.getUint32(0, true); };
const value = n => { view.setUint32(0, n, true); return view.getFloat32(0, true); };
const n = 128, vertexBits = [];
for (let iz = 0; iz <= n; iz++) for (let ix = 0; ix <= n; ix++)
  vertexBits.push(bits(ix === 0 ? -0 : ix - 64), bits(ix / 7 - iz / 11), bits(iz - 64));
const p = { zoneId: 'packed-fixture', terrainSegments: n, hasGroundLattice: true,
  groundLattice: { schema: lattice.SCHEMA, zoneId: 'packed-fixture', segments: n,
    geometryHash: 'a'.repeat(64), profileGeometryHash: 'b'.repeat(64), codeHash: 'c'.repeat(64), vertexBits } };
const first = lattice.regularVertex(p, 0, 0);
assert(Object.is(first.x, -0));
assert.strictEqual(lattice.regularVertex(p, 0, 0), first, 'hot native point was rebuilt');
for (let i = 1; i < 5000; i++) lattice.regularVertex(p, i % 129, Math.floor(i / 129));
const again = lattice.regularVertex(p, 0, 0);
assert.notStrictEqual(again, first, 'visited native point cache did not evict');
assert.deepEqual(again, first, 'eviction changed Float32 values');
const last = lattice.regularVertex(p, n, n), expanded = lattice.decode(p);
assert(Array.isArray(expanded)); assert.equal(expanded.length, 129 ** 2);
assert.strictEqual(expanded[0], again); assert.strictEqual(expanded.at(-1), last);
assert.strictEqual(lattice.decode(p), expanded, 'explicit full-array API changed identity');
assert.strictEqual(lattice.regularVertex(p, n, n), last);
for (let i = 0; i < expanded.length; i++) for (const [axis, offset] of [['x', 0], ['h', 1], ['z', 2]])
  assert(Object.is(expanded[i][axis], value(vertexBits[i * 3 + offset])));
const replacement = { ...p, groundLattice: { ...p.groundLattice, vertexBits: vertexBits.slice() } };
replacement.groundLattice.vertexBits[1] = bits(123);
assert.equal(lattice.regularVertex(replacement, 0, 0).h, 123, 'new native document reused the old decoded buffer');
for (const bad of [0x7f800000, 0x7fc00000, -1, 0x100000000, .5]) {
  const invalid = { ...p, groundLattice: { ...p.groundLattice, vertexBits: vertexBits.slice() } };
  invalid.groundLattice.vertexBits[vertexBits.length - 1] = bad;
  assert.throws(() => lattice.regularVertex(invalid, 0, 0), /Invalid Float32 bits|Non-finite ground lattice vertex/,
    'first query failed to validate unvisited native vertices');
}
let profiles = 0, vertices = 0;
for (const profile of require('../data/kromka/sector-surfaces.json').profiles) {
  if (!profile.hasGroundLattice) continue;
  profiles++; const side = (profile.terrainSegments === 256 ? 256 : 128) + 1;
  const native = profile.groundLattice.vertexBits;
  for (let i = 0; i < native.length / 3; i++) {
    const actual = lattice.regularVertex(profile, i % side, Math.floor(i / side));
    for (const [axis, offset] of [['x', 0], ['h', 1], ['z', 2]])
      assert(Object.is(actual[axis], value(native[i * 3 + offset])), `${profile.zoneId}:${i}:${axis}`);
    vertices++;
  }
}
console.log(`Packed ground lattice PASS: ${vertices} exact native vertices in all ${profiles} cached profiles; signed zero, bounded visited-point cache, full-array API, replacement and invalid unvisited bits preserved.`);
