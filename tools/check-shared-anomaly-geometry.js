'use strict';
const assert = require('node:assert/strict');
const { createAnomalySystem } = require('../src/server/anomalies');
const catalog = require('../data/anomalies.json');
const locations = require('../data/kromka/locations.json');
let checked = 0;
for (const location of locations.locations.filter(row => row.anomalyFields?.length)) {
  const options = { catalog, locations };
  const direct = createAnomalySystem(options), shared = createAnomalySystem(options);
  const fields = shared.authoredFields(location.id);
  for (const field of fields) {
    const base = { roomId: 'shared-' + field.id, locationId: location.id, playerId: field.id,
      x: field.x, z: field.z };
    const compare = (now, extra = {}) => assert.deepEqual(
      shared.evaluatePlayer({ ...base, now, ...extra, authoredFields: fields }),
      direct.evaluatePlayer({ ...base, now, ...extra }));
    compare(10000); compare(10100); compare(10500);
    compare(10600, { x: 10000, z: 10000 }); compare(10700);
    const bolt = { ...base, now: 11000, from: { x: field.x, z: field.z }, target: { x: field.x + .1, z: field.z } };
    assert.deepEqual(shared.throwBolt(bolt), direct.throwBolt(bolt));
    compare(11500); compare(11000 + field.dischargeMs); compare(12000 + field.dischargeMs);
    direct.releasePlayer(base.playerId); shared.releasePlayer(base.playerId);
    compare(13000 + field.dischargeMs);
    checked++;
  }
}
assert(checked > 0);
console.log(`Shared anomaly geometry OK: ${checked} fields preserve exposure, leaving/re-entry, discharge, recharge, permanent discharge and player release.`);
