#!/usr/bin/env node
'use strict';

const assert = require('assert');
const { createHash } = require('node:crypto');
const fs = require('fs');
const path = require('path');

const root = path.resolve(__dirname, '..');
const readJson = relative => JSON.parse(fs.readFileSync(path.join(root, relative), 'utf8'));
const anomalies = readJson('data/anomalies.json');
const locations = readJson('data/kromka/locations.json');

assert.strictEqual(anomalies.schema, 'kromka.anomalies.v1');
assert.deepStrictEqual(anomalies.bolt, {
  rangeMeters: 10,
  cooldownMs: 750,
  magneticRangeMeters: 13,
  magneticEdgeToleranceMeters: 1.5,
  magneticDischargeBonusMs: 2000
}, 'Bolt rules changed without an explicit anomaly schema update');

const expected = new Map([
  ['pull', ['Тяга', 4000]],
  ['seam', ['Шов', 3000]],
  ['carousel', ['Карусель', 5000]],
  ['glass', ['Стекло', 4000]],
  ['dew', ['Роса', 5000]],
  ['sink', ['Провал', 4000]],
  ['chime', ['Звон', 6000]],
  ['mute', ['Молчун', 5000]]
]);
assert.strictEqual(anomalies.types.length, expected.size, 'Exactly eight canonical anomaly types are required');
for (const type of anomalies.types) {
  assert(expected.has(type.id), `Unknown anomaly type: ${type.id}`);
  assert.strictEqual(type.displayName, expected.get(type.id)[0], `Wrong display name for ${type.id}`);
  assert.strictEqual(type.dischargeMs, expected.get(type.id)[1], `Wrong discharge for ${type.id}`);
  assert(type.damagePerSecond > 0 && type.damageType && type.statusEffect,
    `${type.id} needs concrete damage and status gameplay`);
  assert(type.visualProfile && type.audioProfile && type.readability.length >= 35,
    `${type.id} needs a persistent readable audiovisual signature`);
}

const seenFields = new Set();
const usedTypes = new Set();
let trainingFields = 0;
const permanentFields = [];
for (const location of locations.locations) {
  for (const field of location.anomalyFields || []) {
    assert(!seenFields.has(field.id), `Duplicate anomaly id: ${field.id}`);
    seenFields.add(field.id);
    assert(expected.has(field.type), `${location.id}: unknown anomaly type ${field.type}`);
    assert(Number.isFinite(field.x) && Number.isFinite(field.z), `${field.id}: position must be authored`);
    assert(field.radius >= 0.75 && field.radius <= 12, `${field.id}: unreasonable radius`);
    assert(field.placement === 'authored' || field.placement === 'authored-slot'
      || field.placement === 'unity-authored',
      `${field.id}: runtime random placement is forbidden`);
    usedTypes.add(field.type);
    if (field.training === true) trainingFields++;
    if (field.permanentDischarge === true) permanentFields.push(field.id);
  }
}
assert.deepStrictEqual([...usedTypes].sort(), [...expected.keys()].sort(),
  'Every anomaly type must be represented by an authored field');
assert(trainingFields >= 1, 'The caravan-yard tutorial needs a harmlessly staged bolt lesson');
assert.deepStrictEqual(permanentFields, ['twelve-seam-01'],
  'Only the prologue Seam may stay discharged permanently');

// Integrated places keep their protected hazards in the parent sector's frame.
// Exercise the production provider, hit and discharge rather than accepting an ID-only row.
const { createAnomalySystem } = require('../src/server/anomalies');
const { readSectorCatalog } = require('../src/server/sector-catalog');
const { verifyGeneratedSectorProfile } = require('./lib/generated-sector-profile');
const identities = readJson('data/kromka/world-rebuild-identities.json');
const blockerProfiles = readJson('data/kromka/sector-static-blockers.json').profiles;
const surfaceProfiles = new Map(readSectorCatalog(path.join(root, 'data/kromka/sector-surfaces.json'))
  .profiles.map(profile => [profile.locationId, profile]));
const runtimeLocations = new Map();
let integratedHazards = 0;
for (const source of identities.definitions) {
  const protectedHazards = source.objects.filter(row => row.payload.role === 'anomaly');
  if (!protectedHazards.length) continue;
  const alias = readJson(source.file);
  if (alias.runtimeMode !== 'zone-site') continue;
  const layout = readJson(`data/kromka/site-layouts/${source.id}.json`);
  const parent = readJson(`data/zones/authored/${alias.site.zone}.json`);
  const profile = surfaceProfiles.get(parent.id);
  assert(profile, `${parent.id}: missing canonical terrain profile`);
  verifyGeneratedSectorProfile(profile);
  const serverProfile = blockerProfiles.find(row => row.locationId === parent.id);
  assert.strictEqual(createHash('sha256').update(JSON.stringify(profile)).digest('hex'), serverProfile?.profileSHA256,
    `${parent.id}: the saved terrain profile must match the server's source`);
  runtimeLocations.set(parent.id, parent);
  const radians = Number(layout.site.rotationY || 0) * Math.PI / 180;
  for (const old of protectedHazards) {
    const legacy = locations.locations.find(row => row.id === source.id).anomalyFields
      .find(row => row.id === old.payload.id);
    assert(legacy, `${source.id}/${old.payload.id}: canonical field is missing`);
    const sitePoint = {
      x: layout.site.center.x + legacy.x * Math.cos(radians) + legacy.z * Math.sin(radians),
      z: layout.site.center.z - legacy.x * Math.sin(radians) + legacy.z * Math.cos(radians)
    };
    const rows = parent.anomalyFields.filter(row => row.id === old.payload.id);
    assert.strictEqual(rows.length, 1, `${parent.id}: protected hazard must appear exactly once`);
    assert.deepStrictEqual(rows[0].siteSourcePoint, { x: legacy.x, z: legacy.z });
    const expected = { ...legacy, ...sitePoint };
    const placement = profile.functionalPlacements.find(point => point.kind === 'anomaly' && point.id === legacy.id);
    if (placement) {
      assert.deepStrictEqual(placement.source, sitePoint, `${legacy.id}: saved placement belongs to the migrated field`);
      assert.deepStrictEqual(rows[0].surfaceSourcePoint, sitePoint);
      expected.x = Number(placement.x.toFixed(5));
      expected.z = Number(placement.z.toFixed(5));
      expected.y = placement.y;
    }
    for (const [key, value] of Object.entries(expected)) {
      assert.deepStrictEqual(rows[0][key], value, `${old.payload.id}: migrated ${key}`);
    }
    integratedHazards++;
  }
}
const runtimeSystem = createAnomalySystem({
  catalog: anomalies, locations,
  fieldsForLocation: id => runtimeLocations.get(id)?.anomalyFields
});
const legacySystem = createAnomalySystem({ catalog: anomalies, locations });
assert.deepStrictEqual(runtimeSystem.authoredFields('solarArray'), legacySystem.authoredFields('solarArray'),
  'No runtime definition keeps the legacy lore behavior');
for (const parent of runtimeLocations.values()) {
  assert.deepStrictEqual(runtimeSystem.authoredFields(parent.id).map(row => row.id),
    parent.anomalyFields.map(row => row.id), 'Runtime provider keeps every existing authored sector field');
  for (const field of parent.anomalyFields.filter(row => row.site === 'solarArray')) {
    const roomId = `${parent.id}:${field.id}`, playerId = `probe-${field.id}`, now = 10000;
    const hit = runtimeSystem.evaluatePlayer({ roomId, locationId: parent.id, playerId,
      x: field.x, z: field.z, now });
    assert.strictEqual(hit?.anomalyId, field.id, 'Actual sector position hits the migrated hazard');
    assert.strictEqual(hit.damageType, anomalies.types.find(row => row.id === field.type).damageType);
    const bolt = runtimeSystem.throwBolt({ roomId, locationId: parent.id, playerId,
      from: { x: field.x, z: field.z }, target: { x: field.x + 0.1, z: field.z }, now: now + 1000 });
    assert(bolt.ok && bolt.hit && bolt.anomaly.id === field.id, 'The original ID is bolt-discharged');
    assert.strictEqual(bolt.anomaly.dischargedUntil, now + 1000 + field.dischargeMs);
    assert.strictEqual(runtimeSystem.evaluatePlayer({ roomId, locationId: parent.id, playerId,
      x: field.x, z: field.z, now: now + 1500 }), null, 'Discharge prevents the actual hit');
    assert.strictEqual(runtimeSystem.snapshot(roomId, parent.id, bolt.anomaly.dischargedUntil)
      .fields.find(row => row.id === field.id).active, true, 'The original discharge duration recharges exactly');
  }
}

console.log(`Kromka anomaly data OK: ${expected.size} visible types, ${seenFields.size} authored fields, `
  + `${integratedHazards} retained integrated hazards, runtime hit/discharge and legacy fallback, one reusable bolt`);
