'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { performance } = require('node:perf_hooks');
const { zoneRoadRoute, pointAlongZoneRoad, pointOnGateRoad } = require('../src/server/zone-road-route');
const { resolveRoadNavigation } = require('../src/server/road-presentation-navigation');
const distance = (a, b) => Math.hypot(a.tx - b.tx, a.tz - b.tz);

// Deliberately simple O(N²) oracle for the former route contract. Insertion
// order at equal cost is part of compatibility, not merely total path length.
function reference(nav, from, target) {
  if (!from || !Number.isFinite(Number(from.tx)) || !Number.isFinite(Number(from.tz))) return [];
  nav = resolveRoadNavigation(nav || {});
  const nodes = new Map((nav.nodes || []).filter(n => n?.id && Number.isFinite(Number(n.tx)) && Number.isFinite(Number(n.tz)))
    .map(n => [n.id, { tx: Number(n.tx), tz: Number(n.tz) }]));
  const edges = new Map([...nodes.keys()].map(id => [id, []]));
  for (const [a, b] of nav.links || []) if (nodes.has(a) && nodes.has(b)) {
    const weight = distance(nodes.get(a), nodes.get(b));
    edges.get(a).push({ id: b, weight }); edges.get(b).push({ id: a, weight });
  }
  if (!nodes.has(target)) return [];
  function shortest(start) {
    const costs = new Map([[start, 0]]), previous = new Map(), pending = new Set(nodes.keys());
    while (pending.size) {
      let current = '', best = Infinity;
      for (const id of pending) if ((costs.get(id) ?? Infinity) < best) { current = id; best = costs.get(id); }
      if (!current || current === target) break;
      pending.delete(current);
      for (const edge of edges.get(current)) {
        const next = best + edge.weight;
        if (next >= (costs.get(edge.id) ?? Infinity)) continue;
        costs.set(edge.id, next); previous.set(edge.id, current);
      }
    }
    if (!Number.isFinite(costs.get(target))) return [];
    const ids = []; for (let id = target; id; id = previous.get(id)) ids.push(id);
    return ids.reverse().map(id => nodes.get(id));
  }
  const point = { tx: Number(from.tx), tz: Number(from.tz) };
  const gate = [...nodes].find(([id, p]) => id.startsWith('gate_') && distance(point, p) < .5)?.[0];
  if (gate) return shortest(gate);
  let nearest = null;
  for (const [a, links] of edges) for (const { id: b } of links) {
    if (a > b) continue;
    const p = nodes.get(a), q = nodes.get(b), dx = q.tx - p.tx, dz = q.tz - p.tz;
    const t = Math.max(0, Math.min(1, ((point.tx - p.tx) * dx + (point.tz - p.tz) * dz) / (dx * dx + dz * dz || 1)));
    const at = { tx: p.tx + dx * t, tz: p.tz + dz * t }, gap = distance(point, at);
    if (!nearest || gap < nearest.gap) nearest = { a, b, point: at, gap };
  }
  if (!nearest) return [];
  const options = [nearest.a, nearest.b].map(id => {
    const tail = shortest(id);
    return { tail, length: tail.length ? distance(nearest.point, nodes.get(id))
      + tail.slice(1).reduce((sum, p, i) => sum + distance(tail[i], p), 0) : Infinity };
  }).sort((a, b) => a.length - b.length);
  return options[0].tail.length ? [nearest.point, ...options[0].tail] : [];
}
let cases = 0;
function check(nav, from, to, label) {
  assert.deepEqual(zoneRoadRoute(nav, from, to), reference(nav, from, to), label); cases++;
}
const diamond = { nodes: [{ id: 'gate_start', tx: 0, tz: 0 }, { id: 'second', tx: 1, tz: -1 },
  { id: 'first', tx: 1, tz: 1 }, { id: 'gate_end', tx: 2, tz: 0 }, { id: 'island', tx: 20, tz: 20 },
  { id: 'zero', tx: 0, tz: 0 }], links: [['gate_start', 'first'], ['gate_start', 'second'],
  ['first', 'gate_end'], ['second', 'gate_end'], ['zero', 'gate_start'], ['first', 'first']] };
check(diamond, diamond.nodes[0], 'gate_end', 'Equal-cost queue order changed');
assert.equal(zoneRoadRoute(diamond, diamond.nodes[0], 'gate_end')[1].tz, -1);
check(diamond, diamond.nodes[0], 'island', 'Disconnected graph');
check(diamond, { tx: .7, tz: .2 }, 'gate_end', 'Projected mid-road join');
check({}, { tx: 0, tz: 0 }, 'missing', 'Missing gate');
check(diamond, { tx: NaN, tz: 0 }, 'gate_end', 'Invalid coordinate');
// Route results remain caller-owned, and live edits are seen without cache invalidation.
const copy = structuredClone(diamond), result = zoneRoadRoute(copy, copy.nodes[0], 'gate_end'); result[0].tx = 999;
check(copy, copy.nodes[0], 'gate_end', 'Caller mutation leaked into a later route');
for (const progress of [0, .5, 1]) {
  const point = pointOnGateRoad(copy, copy.nodes[0], 'gate_end', progress);
  assert.deepEqual(point, pointAlongZoneRoad(reference(copy, copy.nodes[0], 'gate_end'), progress));
  point.tx = 999;
}
copy.nodes[1].tx = 30; copy.links.push(['gate_start', 'gate_end']);
check(copy, copy.nodes[0], 'gate_end', 'Changed navigation remained stale');
assert.deepEqual(pointOnGateRoad(copy, copy.nodes[0], 'gate_end', .5), { tx: 1, tz: 0 });
assert.equal(pointOnGateRoad(copy, copy.nodes[0], 'island', .5), null);

let seed = 76123;
const random = max => { seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0; return seed % max; };
for (let graph = 0; graph < 35; graph++) {
  const nodes = Array.from({ length: 35 }, (_, i) => ({ id: 'gate_' + i, tx: random(14), tz: random(14) }));
  const links = Array.from({ length: 100 }, () => ['gate_' + random(nodes.length), 'gate_' + random(nodes.length)]);
  for (let i = 0; i < 14; i++) check({ nodes, links }, nodes[random(nodes.length)], nodes[random(nodes.length)].id, 'Seeded graph ' + graph);
}
const folder = path.join(__dirname, '../data/zones/authored');
let profiles = 0, largest = null;
for (const file of fs.readdirSync(folder)) {
  if (!file.endsWith('.json')) continue;
  const loc = JSON.parse(fs.readFileSync(path.join(folder, file))), nav = loc.zone?.nav;
  if (!nav?.nodes?.length) continue;
  profiles++;
  if (!largest || nav.nodes.length > largest.nav.nodes.length) largest = { nav, id: loc.id };
  const gates = nav.nodes.filter(n => n.id.startsWith('gate_'));
  for (const from of gates) for (const to of gates) check(nav, from, to.id, loc.id + ' gate route');
  if (gates.length) check(nav, { tx: nav.nodes[0].tx + .7, tz: nav.nodes[0].tz + .7 }, gates[0].id, loc.id + ' mid-road route');
}
const from = largest.nav.nodes.find(n => n.id.startsWith('gate_'));
const to = largest.nav.nodes.filter(n => n.id.startsWith('gate_')).at(-1).id;
const measured = fn => { const start = performance.now(); for (let i = 0; i < 8; i++) fn(largest.nav, from, to); return (performance.now() - start) / 8; };
const oldMs = measured(reference), newMs = measured(zoneRoadRoute);
console.log(`Road routing OK: ${cases} exact paths across ${profiles} authored profiles, seeded graphs, equal-cost/zero edges, disconnection, mid-road joins and mutable inputs. Largest ${largest.id}/${largest.nav.nodes.length} nodes: scan ${oldMs.toFixed(2)} ms, priority queue ${newMs.toFixed(2)} ms per route (diagnostic, no timing gate).`);
