#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const { build } = require('./lib/world-perimeter-plan');
const root = path.resolve(__dirname, '..');
const read = file => JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
const plan = build(read('data/kromka/zone-graph.json'), read('data/kromka/sector-surfaces.json').profiles);
const text = JSON.stringify(plan, null, 2) + '\n';
fs.writeFileSync(path.join(root, 'data/kromka/world-perimeter-wall.json'), text);
// Shared visual contour; collision authority remains in the server module.
fs.writeFileSync(path.join(root, 'unity-client/Assets/Resources/RealmOfAshes/WorldPerimeterWall.json'), text);
console.log(JSON.stringify({ edges: plan.lines.length, locations: plan.owners.length,
  edgeOwners: new Set(plan.lines.map(l => l.locationId)).size, contentSHA256: plan.contentSHA256 }));
