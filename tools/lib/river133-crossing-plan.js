'use strict';
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
function apply(catalog, plan) {
  assert.equal(plan.schema, 'roa.riverCrossingRepair.v1');
  const p = catalog.profiles.find(p => p.zoneId === plan.zoneId);
  assert(p && p.locationId === plan.zoneId);
  const old = { roads: p.roads, bridges: p.bridges, corridors: p.corridors, hydroCuts: p.hydroCuts };
  const unchanged = digest(old) === plan.resultSHA256;
  if (!unchanged) {
    assert.equal(digest(old), plan.sourceSHA256, 'River crossing source changed; review the new routes first');
    p.roads = structuredClone(plan.roads); p.bridges = structuredClone(plan.bridges);
    p.corridors = structuredClone(plan.corridors); p.hydroCuts = structuredClone(plan.hydroCuts);
  }
  for (const placement of plan.relocations || []) {
    const index = p.placements.findIndex(row => row.id === placement.id);
    if (index < 0) p.placements.push(structuredClone(placement));
    else p.placements[index] = { ...p.placements[index], ...placement };
  }
  assert.equal(digest({ roads: p.roads, bridges: p.bridges, corridors: p.corridors, hydroCuts: p.hydroCuts }), plan.resultSHA256);
  return !unchanged;
}
function gatePath(p, road) {
  const routes = p.roads.filter(r => ['road', 'track'].includes(r.type) && !r.blocked).map(r => r.points || [r.a, r.b]);
  const key = p => p.x.toFixed(5) + ',' + p.z.toFixed(5), nodes = new Map();
  for (const points of routes) for (const v of points) nodes.set(key(v), { x: v.x, z: v.z });
  nodes.set(key(p.hub), p.hub);
  const links = new Map([...nodes.keys()].map(k => [k, new Map()]));
  const { segmentDistance } = require('../../src/server/sector-surface');
  for (const points of routes) for (let i = 1; i < points.length; i++) {
    const a = points[i - 1], b = points[i], length = Math.hypot(b.x - a.x, b.z - a.z);
    const on = [...nodes].map(([id, v]) => ({ id, ...segmentDistance(v.x, v.z, a, b) }))
      .filter(v => v.distance < .0001).sort((a,b) => a.t-b.t);
    for (let j = 1; j < on.length; j++) {
      const from = on[j-1], to = on[j], weight = (to.t-from.t)*length;
      links.get(from.id).set(to.id, weight); links.get(to.id).set(from.id, weight);
    }
  }
  const start = key(p.hub), end = key(road.b), pending = new Set(nodes.keys()), costs = new Map([[start, 0]]), previous = new Map();
  while (pending.size) {
    let at, cost = Infinity;
    for (const id of pending) if ((costs.get(id) ?? Infinity) < cost) { at = id; cost = costs.get(id); }
    assert(at, 'Disconnected road graph: ' + road.id); if (at === end) break;
    pending.delete(at);
    for (const [next, weight] of links.get(at)) if (cost + weight < (costs.get(next) ?? Infinity)) { costs.set(next, cost+weight); previous.set(next, at); }
  }
  const result = []; for (let id = end; id; id = previous.get(id)) result.push(nodes.get(id));
  assert.equal(key(result.at(-1)), start); return result.reverse();
}
function synchronizeNavigation(definition, p, field) {
  const { groundHeight } = require('../../src/server/sector-surface');
  const point = v => ({ tx: Math.max(0, Math.min(p.width/2-1, Math.floor((v.x+p.width/2)/2))),
    tz: Math.max(0, Math.min(p.depth/2-1, Math.floor((v.z+p.depth/2)/2))),
    x: +v.x.toFixed(5), y: +(groundHeight(p,field,v.x,v.z,true)+.1).toFixed(5), z: +v.z.toFixed(5) });
  const nav = definition.zone.nav;
  nav.nodes = nav.nodes.filter(n => !/^surface_/.test(n.id)); nav.links = [];
  const byId = new Map(nav.nodes.map(n => [n.id,n]));
  for (const v of p.navigation.nodes) { assert(byId.has(v.id)); Object.assign(byId.get(v.id), point(v)); }
  function addPath(name, start, end, points) {
    const ids = [start];
    for (let i = 1; i < points.length-1; i++) { const id = 'surface_' + name + '_' + i; nav.nodes.push({id,...point(points[i])}); ids.push(id); }
    ids.push(end);
    for (let i = 1; i < ids.length; i++) nav.links.push([ids[i-1],ids[i]]);
    return ids;
  }
  for (const c of p.navigation.connections) addPath('path_'+c.id, c.from,c.to,c.points);
  for (const road of p.roads.filter(r => r.id.startsWith('gate_'))) {
    const points = gatePath(p,road), ids = addPath(road.id,'hub',road.id,points), turn = byId.get(road.id+'_turn');
    if (turn) {
      const i = points.findIndex(v => Math.hypot(v.x-turn.x,v.z-turn.z)<.0001);
      assert(i >= 0, 'Named gate turn missing from road route'); nav.links.push([turn.id,ids[i]]);
    }
  }
}
module.exports = { apply, digest, gatePath, synchronizeNavigation };
