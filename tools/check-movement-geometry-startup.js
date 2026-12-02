'use strict';
const assert = require('node:assert/strict');
const { once } = require('node:events');
const { SharedMovementMailbox } = require('../src/server/shared-movement-mailbox');
const { MovementGeometrySpeculator } = require('../src/server/movement-geometry-speculator');
const { roomGeometry, geometryMask, FULL_STEP_ONLY } = require('../src/server/movement-geometry-kernel');
const terrain = require('../src/server/sector-terrain');
const catalog = require('../data/kromka/sector-surfaces.json');
const savedGround=require('../src/server/stvor-street-ground');
const city=terrain.find('sluiceCity'),beforeCitySignature=savedGround.profileHash(city);
const preparedSavedGround=terrain.prepareSavedGroundSupport();
require('../src/server/compact-terrain-vertices').compactSectorPatchVertices(catalog);
assert.equal(savedGround.profileHash(city),beforeCitySignature,'Packing changed the selected city serialized signature');
assert.strictEqual(terrain.prepareSavedGroundSupport(),preparedSavedGround,'Packing changed the prepared profile identity');
if (typeof global.gc === 'function') global.gc();
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
async function until(predicate, spec) {
  const deadline = Date.now() + 60000;
  while (Date.now() < deadline) {
    if (predicate()) return;
    if (spec.closed) throw new Error('Production geometry worker exited before startup/parity completed');
    await delay(5);
  }
  throw new Error('Production geometry startup/parity timed out');
}
(async () => {
  const mailbox = new SharedMovementMailbox(16, undefined, { observe: true, observerOnWrite: false });
  const peer = { id: 'p', slot: 1, generation: 1 };
  const spec = new MovementGeometrySpeculator(mailbox, () => peer);
  spec.worker.ref();
  let source, seq = 0, comparisons = 0;
  try {
    spec.setProvider(() => source);
    await until(() => spec.stats.ready, spec);
    await until(() => spec.stats.terrainReady && spec.workerMetrics?.warmup, spec);
    assert.equal(spec.workerMetrics.queries || 0, 0, 'Preparing terrain must not speculate movements');
    for (const profile of catalog.profiles) {
      const room = {};
      for (let i = 0; i < 3; i++) {
        const x = ((i * 37 + 11) % (profile.width / 2) - profile.width / 4) * 2 + .5;
        const z = ((i * 53 + 29) % (profile.depth / 2) - profile.depth / 4) * 2 + .5;
        const blockers = i === 1 ? [{ x: x + .55, z: z + .15, halfX: 1, halfZ: .3, rotationY: .3 }] : [];
        source = { room, locationId: profile.locationId, blockers, x, z, radius: .48, seq };
        const data = { seq: ++seq, x: x + .25, z: z + .2, angle: 0, vx: 1, vz: 0 };
        const expected = geometryMask(terrain, roomGeometry(profile.locationId, blockers), x, z, data.x, data.z, .48);
        mailbox.write(peer.slot, peer.generation, 0, seq, data);
        spec.request(peer, { ordinal: seq, data });
        let result;
        await until(() => {
          result = spec.lookup(peer.id, room, blockers, x, z, data.x, data.z, .48);
          return result !== null;
        }, spec);
        if (result === FULL_STEP_ONLY) assert.equal(expected & 15, 0, profile.locationId + '/' + i);
        else assert.equal(result, expected, profile.locationId + '/' + i);
        comparisons++;
      }
    }
    await until(() => spec.workerMetrics?.warmup, spec);
    const warmup = spec.workerMetrics.warmup;
    assert.equal(warmup.savedGround?.fullNativeGroundFingerprint,preparedSavedGround.fullNativeGroundFingerprint,'Worker prepared another saved city plane');
    assert.equal(warmup.savedGround?.vertexCount,preparedSavedGround.vertexCount);
    assert(warmup.storage.vertices > 1000000 && warmup.storage.packedBytes > 0);
    assert.equal(warmup.gcRan, typeof global.gc === 'function', 'Startup collection ignored the host GC capability');
    if (warmup.gcRan) {
      assert(warmup.gcMs >= 0);
      assert(warmup.heapAfterGcMiB < warmup.heapBeforeGcMiB,
        'Production startup did not release parsed vertex garbage');
    }
    console.log(JSON.stringify({ status: 'PASS', comparisons, sectors: catalog.profiles.length, warmup,
      scope: 'Actual production terrain worker startup and exact certified candidates against the main geometry kernel; no periodic forced GC' }));
  } finally {
    if (spec.worker.threadId !== -1) {
      const exit = once(spec.worker, 'exit'); spec.close(); await exit;
    }
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
