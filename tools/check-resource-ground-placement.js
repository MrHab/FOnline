'use strict';
const assert = require('node:assert/strict');
const {createResourceGroundPolicy} = require('../src/server/resource-ground-placement');
const dry = () => false;
const policy = (profile = {}, definition = {}, isWaterAt = dry) => createResourceGroundPolicy({profile, definition, isWaterAt});
const box = (id, x = 0, z = 0) => ({id, x, z, halfX: 2, halfZ: 1, blend: 20});
const square = [{x: 0, z: 0}, {x: 8, z: 0}, {x: 8, z: 8}, {x: 0, z: 8}];
const native = {...box('urban'), shape: 'polygon', points: square, urbanSupport: true};

// Procedural/special locations have no sector profile. The water callback
// remains authoritative and real definition floors still apply without one.
assert.equal(policy(null, null).reason(0, 0), null);
assert.equal(policy(null, null, () => true).reason(0, 0), 'water');
assert.match(policy(null, {objects: [{id: 'procedural-floor', nativeSupport: true,
  position: {x: 0, z: 0}, footprint: {x: 4, z: 4}}]}).reason(0, 0), /^native-object:/);

// A root outside a polygon still fails when the plant's complete radius clips
// it. Rounded-corner distance must not become an expanded axis-aligned square.
const p = policy({foundations: [native]});
assert.match(p.reason(8.6, 4), /^native-foundation:/);
assert.equal(p.reason(8.81, 4), null);
assert.equal(p.reason(8.7, 8.7), null);
assert.match(p.reason(8.5, 8.5), /^native-foundation:/);
assert.equal(p.reason(-.81, 4), null);
const ellipse = policy({foundations: [{id: 'native-ellipse', nativeRoot: true, shape: 'ellipse', x: 0, z: 0, halfX: 10, halfZ: 2}]});
assert.match(ellipse.reason(10.7, 0), /^native-foundation:/);
assert.equal(ellipse.reason(9, 2.7), null);

// Every dam core/abutment is excluded, but the earthwork's broad blend is not
// mislabeled as concrete. Foreign copies have only worldKey, not id.
for (const id of ['stvor_dam_body_supported_crest', 'stvor_dam_abutment_1', 'z_10_13_stvor_dam_abutment_1']) {
  const q = policy({foundations: [{...box(id), worldKey: id}]});
  assert.match(q.reason(0, 0), /^dam:/);
  assert.equal(q.reason(5, 0), null);
}
assert.match(policy({foundations: [{...box(), worldKey: 'z_10_13_stvor_dam_body_supported_crest', foreign: true}]}).reason(0, 0), /^dam:/);
for (const id of ['quarry_working_floor', 'ore_bench', 'penny_logging_bank', 'site_resourceOilPump_000_base']) {
  assert.equal(policy({foundations: [box(id)]}).reason(0, 0), null);
}
assert.equal(policy({foundations: [{...box('soil'), nativePadSupport: true, wholeNativeSoilSource: {schema: 'roa.wholeNativeSoilBench.v1'}}]}).reason(0, 0), null);

// Own industrial footing is a per-call exception, never a location-wide cache
// exemption. A resource cannot claim another owner's floor or a dam.
const oil = {id: 'pump', resourceType: 'oil'};
const own = policy({foundations: [{...box('pump_footing'), nativeRoot: true, resourceObjectId: 'pump'}]}, {objects: [oil]});
assert.equal(own.reason(0, 0, .8, {objectId: 'pump'}), null);
assert.match(own.reason(0, 0, .8, {objectId: 'wood'}), /^native-foundation:/);
assert.match(own.reason(0, 0, .8, {objectId: 'pump', allowOwnFooting: false}), /^native-foundation:/);
assert.equal(own.reason(0, 0, .8, {objectId: 'pump'}), null);
const objectOwned = policy({foundations: [{...box('pump_footing'), nativeRoot: true, objectId: 'pump'}]}, {objects: [oil]});
assert.equal(objectOwned.reason(0, 0, .8, {objectId: 'pump'}), null);
assert.match(policy({foundations: [{...box('building'), nativeRoot: true, objectId: 'house'}]}, {objects: [{id: 'house'}]})
  .reason(0, 0, .8, {objectId: 'house'}), /^native-foundation:/);

const route = {id: 'route', halfWidth: 3, a: {x: -10, z: 0}, b: {x: 10, z: 0}};
for (const bridge of [{...route, style: 'concrete'}, {...route, style: 'railViaduct'}]) {
  const q = policy({bridges: [bridge]});
  assert.match(q.reason(0, 3.7), /^bridge:/);
  assert.equal(q.reason(0, 3.81), null);
  assert.match(q.reason(10.7, 0), /^bridge:/);
}
assert.match(policy({roads: [{...route, type: 'road'}]}).reason(0, 3.7), /^road:/);
const narrowRoad = {...route, id: 'narrow', type: 'road', halfWidth: 2.5};
const shoulder = policy({zoneId: 'z_test', roads: [narrowRoad],
  corridors: [{...route, id: 'z_test_narrow', halfWidth: 4.75}]});
assert.match(shoulder.reason(0, 3.2), /^road:/);
assert.equal(shoulder.reason(0, 3.4), null);
assert.equal(policy({roads: [{...route, type: 'pipeline'}]}).reason(0, 0), null);
assert.equal(policy({roads: [{...route, type: 'road', blocked: true}]}).reason(0, 0), null);
const rail = {...route, points: [{x: -10, z: 0, kind: 'tunnel'}, {x: 10, z: 0, kind: 'tunnel'}]};
assert.equal(policy({railInfrastructure: [rail]}).reason(0, 0), null);
assert.match(policy({railInfrastructure: [{...rail, points: rail.points.map(q => ({...q, kind: 'ground'}))}]}).reason(0, 0), /^rail:/);

// Full paved parcels, including their outside tile, are reserved regardless of
// whether the city currently has a tenant. Real city profile dimensions set
// the tile origin, not the old hard-coded 160 m map.
for (const open of [true, false]) {
  const q = policy({width: 320, depth: 240}, {cityPlan: {plots: [{id: 'plot_0', tx: 80, tz: 60, half: 3, open}]}});
  assert.match(q.reason(1, 1), /^city-plot:/);
  assert.match(q.reason(8.7, 1), /^city-plot:/);
  assert.equal(q.reason(8.81, 1), null);
}

// Real floor/structure dimensions are already authored world dimensions; model
// scale must not resize them again. Rotation is radians, as in saved sources.
const floor = {id: 'floor', model: 'roadTile', nativeSupport: true, position: {x: 20, z: 30},
  rotation: {y: Math.PI / 2}, scale: {x: 8, y: 8, z: 8}, footprint: {x: 10, z: 2}};
const f = policy({}, {objects: [floor]});
assert.match(f.reason(20, 34), /^native-object:/);
assert.equal(f.reason(24, 30), null);
assert.match(f.reason(21.6, 30), /^native-object:/);
assert.equal(policy({placements: [{id: 'floor', remove: true}]}, {objects: [floor]}).reason(20, 30), null);
assert.match(policy({placements: [{id: 'floor', x: -20, z: -30}]}, {objects: [floor]}).reason(-20, -30), /^native-object:/);
assert.equal(policy({placements: [{id: 'floor', x: -20, z: -30}]}, {objects: [floor]}).reason(20, 30), null);

const waterCalls = [];
const wet = policy({}, {}, (x, z, radius) => {waterCalls.push([x, z, radius]); return x + radius >= 3;});
assert.equal(wet.reason(2.3, 0), 'water');
assert.equal(wet.reason(2.1, 0), null);
assert.deepEqual(waterCalls, [[2.3, 0, .8], [2.1, 0, .8]]);
assert.equal(wet.reason(NaN, 0), 'invalid-position');
assert.equal(wet.reason(0, 0, -1), 'invalid-position');
assert.equal(policy({width: 20, depth: 20}).reason(9.3, 0), 'outside-ground');

// Frozen constructor inputs remain byte-equivalent. A new current policy
// reflects a changed floor; no global cache reuses an old resource allowance.
function freeze(v) {if (v && typeof v === 'object') {Object.values(v).forEach(freeze); Object.freeze(v);} return v;}
const profile = freeze({width: 160, depth: 160, foundations: [native], placements: []});
const definition = freeze({objects: [floor]});
const before = JSON.stringify({profile, definition});
const frozen = policy(profile, definition);
assert.match(frozen.reason(4, 4), /^native-foundation:/);
assert.equal(JSON.stringify({profile, definition}), before);
assert.equal(policy({foundations: []}).reason(4, 4), null);
assert.throws(() => policy({}, {objects: [{id: 'missing-dimensions', nativeSupport: true, position: {x: 0, z: 0}}]}), /Invalid resource ground footprint/);
console.log('Resource ground placement: PASS (soil exceptions, full footprints, city plots, native floors, water, per-call ownership, immutable inputs).');
