#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { writeAtomicJson } = require('./lib/sector-finalization-io');
const { prepareProfile } = require('./prepare-road-presentation');
const { groundHeight } = require('../src/server/sector-surface');
const route = require('../data/kromka/shandor-east-foot-route.json');
const presentationAsset = path.join(__dirname,
  '../unity-client/Assets/Resources/RealmOfAshes/ShandorEastFootRoute.json');

// Rebind the existing walking corridor on the saved concrete crest.
// The terrain recipe retains the original road.
function rebuildNavigation(profile, definition, relief) {
  assert.equal(route.schema, 'roa.shandorEastFootRoute.v1');
  assert.equal(route.locationId, definition.id);
  assert.equal(route.locationId, profile.locationId);
  const sourceRoad = profile.roads.find(road => road.id === route.roadId);
  assert(sourceRoad, 'Missing the eastern Shandor road source');
  const widths = route.presentationHalfWidths;
  assert.equal(widths.length, route.points.length);
  assert(widths.every(width => Number.isFinite(width) && width >= route.bodyRadius && width <= sourceRoad.halfWidth),
    'Invalid foot-path presentation width');
  assert.equal(widths.at(-1), sourceRoad.halfWidth, 'The presentation must meet the paired dirt road at its full width');
  const generated = id => id.startsWith(`presentation_${route.roadId}_`);
  const original = definition.zone.nav;
  const retained = {
    ...original,
    nodes: original.nodes.filter(node => !generated(node.id)),
    links: original.links.filter(link => !link.some(generated)),
  };
  const base = { ...definition, zone: { ...definition.zone, nav: retained } };
  const turn = retained.nodes.find(node => node.id === `${route.roadId}_turn`);
  assert(turn, 'Missing the existing service anchor on the crest');
  const points = route.points.map(point => Math.hypot(point.x - turn.x, point.z - turn.z) < 0.01
    ? { x: turn.x, z: turn.z }
    : point);
  const { nav, pendingConnectors } = prepareProfile(profile, base, [{ ...route, points }]);
  assert.equal(pendingConnectors.length, 0, 'The retained services must meet the walkable route');
  for (const node of nav.nodes) {
    if (!generated(node.id)) continue;
    // The route consumer converts tile coordinates back to their cell centers.
    node.tx = (node.x + profile.width / 2) / definition.grid.step - 0.5;
    node.tz = (node.z + profile.depth / 2) / definition.grid.step - 0.5;
    node.y = Number((groundHeight(profile, relief, node.x, node.z, true) + 0.1).toFixed(5));
  }
  return { ...definition, zone: { ...definition.zone, nav } };
}

if (require.main === module) {
  const filename = path.join(__dirname, '../data/zones/authored', `${route.locationId}.json`);
  const source = JSON.parse(fs.readFileSync(filename, 'utf8'));
  const catalog = require('../data/kromka/sector-surfaces.json');
  const published = rebuildNavigation(catalog.profiles.find(row => row.locationId === route.locationId), source, catalog.relief);
  if (process.argv.includes('--write')) {
    if (JSON.stringify(published) !== JSON.stringify(source)) writeAtomicJson(filename, published, true);
    writeAtomicJson(presentationAsset, route, true);
  } else {
    assert.deepEqual(published, source, 'Regenerate the eastern Shandor foot navigation with --write');
    assert.deepEqual(JSON.parse(fs.readFileSync(presentationAsset, 'utf8')), route,
      'Regenerate the eastern Shandor paint source with --write');
  }
  console.log(`Shandor: ${route.points.length} approved walking points, existing gate and service anchors retained.`);
}

module.exports = { rebuildNavigation };
