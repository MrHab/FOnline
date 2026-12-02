'use strict';

const assert = require('node:assert/strict');
const { createAnomalySystem } = require('../src/server/anomalies');

const catalog = {
  types: [
    { id: 'weak', damagePerSecond: 10, damageType: 'electric', dischargeMs: 1000 },
    { id: 'strong', damagePerSecond: 30, damageType: 'toxic', dischargeMs: 2000 }
  ]
};
const locations = { locations: [{ id: 'yard', anomalyFields: [
  { id: 'first', type: 'weak', x: 0, z: 0, radius: 3 },
  { id: 'strong', type: 'strong', x: 2, z: 0, radius: 3 },
  { id: 'last', type: 'weak', x: 0, z: 0, radius: 3 },
  { id: 'permanent', type: 'strong', x: 20, z: 0, radius: 2, permanentDischarge: true }
] }] };
const system = createAnomalySystem({ catalog, locations });
const request = (playerId, now, x = 0, z = 0, extra = {}) => ({
  roomId: 'room', locationId: 'yard', playerId, now, x, z, ...extra
});

assert.equal(system.evaluatePlayer(request('p', 1000)).anomalyId, 'strong',
  'The highest active damage wins where fields overlap');
const discharged = system.throwBolt({ roomId: 'room', locationId: 'yard', playerId: 'thrower',
  from: { x: 4, z: 0 }, target: { x: 4.1, z: 0 }, now: 1100 });
assert.equal(discharged.anomaly.id, 'strong');
assert.equal(system.evaluatePlayer(request('p', 1500)).anomalyId, 'first',
  'Live discharge immediately exposes the weaker field; equal damage keeps authored order');
assert.equal(system.evaluatePlayer(request('other', 1500, 0, 0, { roomId: 'other-room' })).anomalyId, 'strong',
  'Discharge state is isolated by room');
assert.equal(system.evaluatePlayer(request('p', 3099)).anomalyId, 'first');
assert.equal(system.evaluatePlayer(request('expiry', 3100)).anomalyId, 'strong',
  'The stronger field returns at the exact discharge deadline');
assert.equal(system.evaluatePlayer(request('edge', 4000, -3)).anomalyId, 'first',
  'The exact circle edge remains hazardous');
assert.equal(system.evaluatePlayer(request('edge-outside', 4000, -3 - Number.EPSILON * 4)), null);

const permanent = system.throwBolt({ roomId: 'room', locationId: 'yard', playerId: 'permanent-thrower',
  from: { x: 20, z: 0 }, target: { x: 20.1, z: 0 }, now: 5000 });
assert.equal(permanent.anomaly.permanentlyDischarged, true);
assert.equal(system.evaluatePlayer(request('permanent', 500000, 20)), null);
assert.equal(system.snapshot('room', 'yard', 500000).fields.find(row => row.id === 'permanent').revision, 1);

const prepared = system.authoredFields('yard');
const preparedRequest = (playerId, now, x = 30) => request(playerId, now, x, 0, { authoredFields: prepared });
assert.equal(system.evaluatePlayer(preparedRequest('moving', 6000)), null);
prepared[0].x = 30;
assert.equal(system.evaluatePlayer(preparedRequest('moving', 6001)).anomalyId, 'first',
  'A prepared field moved into reach must take effect immediately');
prepared[0].radius = 1;
assert.equal(system.evaluatePlayer(preparedRequest('radius', 6100, 31.1)), null);
prepared[0].radius = 2;
assert.equal(system.evaluatePlayer(preparedRequest('radius', 6101, 31.1)).anomalyId, 'first',
  'Changing prepared geometry is not hidden by a proximity cache');
assert.equal(system.evaluatePlayer(request('empty', 7000, 0, 0, { authoredFields: [] })), null,
  'An explicitly empty prepared list must not fall back to authored fields');

assert.equal(system.evaluatePlayer(preparedRequest('boundary', 8000)).damage, 5);
assert.equal(system.evaluatePlayer(preparedRequest('boundary', 8010, 100)), null);
assert.equal(system.evaluatePlayer(preparedRequest('boundary', 8020)), null,
  'Stepping out and back does not bypass the damage cooldown');
assert.equal(system.evaluatePlayer(preparedRequest('boundary', 8500)).damage, 5);
assert.equal(system.evaluatePlayer(preparedRequest('boundary', 11000)).damage, 10,
  'Continuous exposure damage is capped at one second');
system.evaluatePlayer(preparedRequest('boundary', 11001, 100));
assert.equal(system.evaluatePlayer(preparedRequest('boundary', 13000)).damage, 5,
  'Time spent outside is not charged as exposure on return');
system.releasePlayer('boundary');
assert.equal(system.evaluatePlayer(preparedRequest('boundary', 13001)).damage, 5,
  'Releasing a player clears previous exposure state');

for (const extra of [{ playerId: '' }, { locationId: '' }, { roomId: '' }, { x: NaN }, { z: Infinity }]) {
  assert.equal(system.evaluatePlayer({ ...request('invalid', 14000), ...extra }), null);
}

console.log('Anomaly exposure OK: overlapping damage/ties, room isolation, exact discharge expiry, permanent discharge, '
  + 'circle boundaries, live prepared geometry, cooldown, re-entry, elapsed cap and player release');
