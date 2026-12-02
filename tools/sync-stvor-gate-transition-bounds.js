#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const { syncGateTransitionBounds } = require('./lib/stvor-gate-openings');
const root = path.resolve(__dirname, '..');
const cityFile = path.join(root, 'data/locations/sluiceCity.json');
const layoutFile = path.join(root, 'data/kromka/stvor-infrastructure-layout.json');
const city = JSON.parse(fs.readFileSync(cityFile)), layout = JSON.parse(fs.readFileSync(layoutFile));
const result = syncGateTransitionBounds(city, layout);
assert.deepEqual(syncGateTransitionBounds(result.city, result.layout), result, 'Gate aperture synchronization must be idempotent');
if (process.argv.includes('--write')) {
  fs.writeFileSync(cityFile, JSON.stringify(result.city, null, 2) + '\n');
  fs.writeFileSync(layoutFile, JSON.stringify(result.layout, null, 2) + '\n');
}
console.log(JSON.stringify({ written: process.argv.includes('--write'), gates: result.layout.gates.map(row =>
  ({ direction: row.direction, roadWidth: row.clearWidth, ...row.transitionOpening })) }, null, 2));
