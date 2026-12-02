#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const { build } = require('./lib/world-perimeter-plan');
const { create } = require('../src/server/world-perimeter-wall');
const { circleBlockerPenalty } = require('../src/server/location-collision');
const root = path.resolve(__dirname, '..');
const read = file => JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
const graph = read('data/kromka/zone-graph.json');
const plan = read('data/kromka/world-perimeter-wall.json');
const profiles = read('data/kromka/sector-surfaces.json').profiles;
const wallShape = ({ graphSHA256, contentSHA256, ...shape }) => shape;
assert.deepEqual(wallShape(plan), wallShape(build(graph, profiles)), 'Published wall no longer matches actual source topology and frames');
const wall = create(plan, graph);
const byCell = new Map(profiles.map(p => [Math.floor(p.mapMinX / 20) + ',' + Math.floor(p.mapMinY / 20), p]));
const local = (p, q) => ({ x: (q[0] - p.mapMinX - 10) * p.width / 20, z: (p.mapMinY + 10 - q[1]) * p.depth / 20 });
function penalty(q, radius) {
  const p = byCell.get(Math.floor(q[0] / 20) + ',' + Math.floor(q[1] / 20));
  assert(p, 'Wall leaves the real playable union');
  const v = local(p, q);
  return Math.max(0, ...wall.blockers(p.locationId).map(b => circleBlockerPenalty(v.x, v.z, radius, b)));
}
let samples = 0;
for (let i = 0; i < plan.lines.length; i++) {
  const line = plan.lines[i], next = plan.lines[(i + 1) % plan.lines.length];
  assert.deepEqual(line.b, next.a, 'Open concrete corner');
  const length = Math.hypot(line.b[0] - line.a[0], line.b[1] - line.a[1]);
  const n = Math.ceil(length * 16);
  for (let j = 0; j <= n; j++) {
    const q = line.a.map((v, k) => v + (line.b[k] - v) * j / n);
    assert(penalty(q, .48) > .4, `Player-sized hole in ${line.id}`);
    assert(penalty(q, 1.2) > 1, `Vehicle-sized hole in ${line.id}`);
    samples++;
  }
  const direction = [(line.b[0] - line.a[0]) / length, (line.b[1] - line.a[1]) / length];
  const midpoint = line.a.map((v, k) => (v + line.b[k]) / 2);
  const inside = [midpoint[0] - direction[1] * .12, midpoint[1] + direction[0] * .12];
  assert.equal(penalty(inside, .48), 0, `Unnecessary interior blocker in ${line.id}`);
}
assert.equal(plan.lines.length, 64);
assert.equal(new Set(plan.lines.map(l => l.zoneId)).size, 45);
assert.equal(plan.owners.length, 59);
assert(!plan.lines.some(l => l.id === 'z_10_13_south'), 'Internal closed edge was incorrectly made exterior');
const stvor = plan.owners.find(p => p.locationId === 'sluiceCity');
assert(stvor && stvor.sections.every(s => !s.nativeOwner && s.x < -75 && s.z < -75), 'Stvor corner threatens city gates');
for (const p of plan.owners) {
  assert.equal(wall.blockers(p.locationId).length, p.sections.length);
  const fields = wall.blockers(p.locationId);
  for (const b of fields) {
    assert(Math.abs(b.x) + b.halfX <= p.width / 2 + 1e-6 && Math.abs(b.z) + b.halfZ <= p.depth / 2 + 1e-6, 'Local blocker exceeds its true owner frame');
  }
}
const invalid = structuredClone(plan); invalid.lines.pop();
assert.throws(() => create(invalid, graph), /Stale/);
const openBorder = structuredClone(graph);
const boundary = plan.lines[0];
openBorder.zones.find(zone => zone.id === boundary.zoneId).edges[boundary.side] = { open: true };
assert.throws(() => create(plan, openBorder), /outside edge/);
console.log(JSON.stringify({ status: 'PASS', edges: 64, locations: 59, playerAndVehicleSamples: samples, closedCorners: 64, stvorGatesPreserved: true }));
