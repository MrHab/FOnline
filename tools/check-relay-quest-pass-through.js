'use strict';

// The server already treats this exact interactive quest antenna as pass-through.
// Its saved Unity movement mask must agree while preserving quest and sight rules.
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const { createLocationCollision } = require('../src/server/location-collision');
const {
  readPlacedObjectMarkers,
  readMarkerColliders,
  locationScenePath
} = require('./kromka-scene-markers');

const root = path.resolve(__dirname, '..');
const definition = JSON.parse(fs.readFileSync(path.join(root, 'data/zones/authored/z_13_10.json')));
const row = definition.objects.find(item => item.id === 'relay_outpost_antenna');
assert(row, 'Canonical relay quest antenna must remain present.');
assert.strictEqual(row.model, 'relayAntenna');
assert.strictEqual(row.interactive.kind, 'questObject');
assert.strictEqual(row.interactive.questObjective, 'recover_measurement_block');
assert(row.tags.includes('interactive') && row.tags.includes('quest-object'));
assert.strictEqual(row.vision.blocks, true, 'Pass-through must preserve vision blocking.');

const blockers = createLocationCollision({ tile: 2 }).locationObjectBlockers(row);
assert.strictEqual(blockers.length, 0, 'The real authoritative server must allow overlap.');

const scene = locationScenePath(definition, root);
const marker = readPlacedObjectMarkers(scene).get(row.id);
const shapes = readMarkerColliders(scene).get(row.id) || [];
assert(marker, 'The antenna must remain a saved placed object.');
assert.strictEqual(marker.blocksMovement, false);
assert.strictEqual(marker.blocksVision, true);
assert.deepStrictEqual(marker.tags, row.tags);
assert.strictEqual(shapes.length, 0, 'No enabled inherited or scene movement collider may remain.');
assert.strictEqual(row.collision, 'none');
assert.strictEqual((row.collisionParts || []).length, 0);

console.log('Relay quest pass-through: authoritative server, saved collider/flags, quest and vision PASS.');
