'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs'), vm = require('node:vm');
const mesh = require('../src/server/sector-mesh-patches');

function fixture() {
  const patches = [];
  const regular = (ix, iz) => ({ x: ix - 64, z: iz - 64, h: 2 * (ix - 64) + 3 * (iz - 64) });
  for (let iz = 20; iz < 40; iz++) for (let ix = 20; ix < 40; ix++) patches.push({ ix, iz,
    vertices: [regular(ix, iz), regular(ix + 1, iz), regular(ix, iz + 1), regular(ix + 1, iz + 1)],
    indices: [0, 2, 1, 1, 2, 3] });
  const profile = { zoneId: 'bounded-fixture', width: 128, depth: 128, terrainSegments: 128, surfacePatches: patches };
  const first = mesh.triangles(profile, 20, 20, regular);
  assert.strictEqual(mesh.triangles(profile, 20, 20, regular), first);
  for (const p of patches.slice(1)) mesh.triangles(profile, p.ix, p.iz, regular);
  const rebuilt = mesh.triangles(profile, 20, 20, regular);
  assert.notStrictEqual(rebuilt, first, 'live callback retained all400 visited stitched cells');
  assert.deepEqual(rebuilt, first, 'eviction changed the native triangles');
  assert.strictEqual(mesh.triangles(profile, 20, 20, regular), rebuilt, 'hot cell is not reused');
  profile.surfacePatches = profile.surfacePatches.slice();
  const changed = mesh.triangles(profile, 20, 20, regular);
  assert.notStrictEqual(changed, rebuilt, 'replacement authored document retained old cached cells');
  assert.deepEqual(changed, rebuilt);
}
function createCatalogProbe() {
  const catalog = require('../data/kromka/sector-surfaces.json');
  const file = require.resolve('../src/server/sector-terrain');
  const box = { exports: {} };
  vm.runInNewContext(fs.readFileSync(file, 'utf8') + '\nmodule.exports.probe={meshVertex};', {
    module: box, exports: box.exports, require: require('node:module').createRequire(file)
  }, { filename: file });
  return { catalog, vertex: (profile, ix, iz) => box.exports.probe.meshVertex(profile, ix, iz) };
}
function realCatalog() {
  const { catalog, vertex } = createCatalogProbe(); let cells = 0, rebuiltCells = 0;
  for (const profile of catalog.profiles) {
    const regular = (ix, iz) => vertex(profile, ix, iz), patches = profile.surfacePatches || [];
    if (!patches.length) continue;
    const p = patches[0], first = mesh.triangles(profile, p.ix, p.iz, regular);
    // This includes every authored refined cell, so dense city/river profiles
    // force eviction while keeping their own exact native regular callback.
    for (const patch of patches) { mesh.triangles(profile, patch.ix, patch.iz, regular); cells++; }
    const rebuilt = mesh.triangles(profile, p.ix, p.iz, regular);
    assert.deepEqual(rebuilt, first, profile.zoneId + ' rebuilt a different native seam');
    if (patches.length > 256) { assert.notStrictEqual(rebuilt, first); rebuiltCells++; }
  }
  assert(rebuiltCells > 0);
  console.log(`Bounded terrain stitches PASS: all ${cells} authored cells in ${catalog.profiles.length} sectors, ${rebuiltCells} dense profiles evicted/rebuilt exactly; hot reuse and authored replacement preserved.`);
}
if (require.main === module) { fixture(); realCatalog(); }
module.exports = { createCatalogProbe };
