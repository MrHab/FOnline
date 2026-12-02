#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const plan = require('./lib/stvor-population');
const root = path.resolve(__dirname, '..');
for (const [file, apply] of [['data/locations/sluiceCity.json', plan.build], ['data/npc-routines.json', plan.routines]]) {
  const absolute = path.join(root, file);
  const source = fs.readFileSync(absolute, 'utf8');
  const next = JSON.stringify(apply(JSON.parse(source)), null, 2) + '\n';
  if (process.argv.includes('--write') && next !== source) fs.writeFileSync(absolute, next);
  console.log((next === source ? 'Unchanged: ' : process.argv.includes('--write') ? 'Updated: ' : 'Candidate: ') + file);
}
