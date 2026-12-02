'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), path = require('node:path');
const crypto = require('node:crypto'), vm = require('node:vm');
const { compactSectorPatchVertices } = require('../src/server/compact-terrain-vertices');
const catalog = require('../data/kromka/sector-surfaces.json');
const file = path.resolve(__dirname, '../src/server/sector-terrain.js');
const moduleBox = { exports: {} };
vm.runInNewContext(fs.readFileSync(file, 'utf8') + '\nmodule.exports.probe={cellTriangles};',
  { module: moduleBox, exports: moduleBox.exports, require: require('node:module').createRequire(file) }, { filename: file });
const probe = moduleBox.exports.probe;
const digest = () => crypto.createHash('sha256').update(JSON.stringify(catalog)).digest('hex');
const nextTurn = () => new Promise(resolve => setImmediate(resolve));
(async () => {
  const expected = digest(), cases = [];
  for (const profile of catalog.profiles) {
    const patches = profile.surfacePatches || [], n = profile.terrainSegments || 128;
    if (!patches.length) continue;
    const selected = [patches[0], patches[Math.floor(patches.length / 2)], patches.at(-1)];
    for (const patch of selected) for (const [dx, dz] of [[0, 0], [-1, 0], [1, 0], [0, -1], [0, 1]]) {
      const ix = patch.ix + dx, iz = patch.iz + dz;
      if (ix < 0 || iz < 0 || ix >= n || iz >= n) continue;
      cases.push({ profile, ix, iz, triangles: probe.cellTriangles(profile, ix, iz) });
    }
  }
  await nextTurn(); global.gc?.();
  const before = process.memoryUsage();
  const storage = compactSectorPatchVertices(catalog);
  await nextTurn(); global.gc?.();
  const after = process.memoryUsage();
  for (const row of cases) {
    // A new profile identity forces actual mesh production through packed data.
    const fresh = { ...row.profile, surfacePatches: row.profile.surfacePatches.slice() };
    assert.deepEqual(probe.cellTriangles(fresh, row.ix, row.iz), row.triangles,
      `${row.profile.locationId} ${row.ix},${row.iz} changed a native terrain triangle`);
  }
  assert.equal(digest(), expected, 'Packing changed the full authored catalogue JSON');
  const result = { status: 'PASS', storage, exactCatalogSHA256: expected, nativeTriangleCells: cases.length,
    heapBeforeMB: before.heapUsed / 1048576, heapAfterMB: after.heapUsed / 1048576,
    heapSavedMB: (before.heapUsed - after.heapUsed) / 1048576,
    externalBufferAddedMB: (after.external - before.external) / 1048576,
    explicitGcAvailable: typeof global.gc === 'function' };
  if (process.env.COMPACT_TERRAIN_REPORT) fs.writeFileSync(process.env.COMPACT_TERRAIN_REPORT, JSON.stringify(result, null, 2) + '\n');
  console.log('Compact terrain catalogue OK: ' + JSON.stringify(result));
})().catch(error => { console.error(error); process.exitCode = 1; });
