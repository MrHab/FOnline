'use strict';

const { resolveRoadNavigation } = require('./road-presentation-navigation');

const distance = (a, b) => Math.hypot(a.tx - b.tx, a.tz - b.tz);

// Preserve the former pending-Set scan's insertion-order tie break while
// choosing the next Dijkstra node in O(log N), rather than scanning all N.
const earlier = (a, b) => a.cost < b.cost || a.cost === b.cost && a.order < b.order;
function push(queue, item) {
  let index = queue.length; queue.push(item);
  while (index > 0) {
    const parent = (index - 1) >> 1;
    if (!earlier(item, queue[parent])) break;
    queue[index] = queue[parent]; index = parent;
  }
  queue[index] = item;
}
function pop(queue) {
  const first = queue[0], last = queue.pop();
  if (!queue.length) return first;
  let index = 0;
  while (index * 2 + 1 < queue.length) {
    let child = index * 2 + 1;
    if (child + 1 < queue.length && earlier(queue[child + 1], queue[child])) child++;
    if (!earlier(queue[child], last)) break;
    queue[index] = queue[child]; index = child;
  }
  queue[index] = last; return first;
}

function roadGraph(nav = {}) {
  nav = resolveRoadNavigation(nav);
  const nodes = new Map((Array.isArray(nav.nodes) ? nav.nodes : [])
    .filter(node => node?.id && Number.isFinite(Number(node.tx)) && Number.isFinite(Number(node.tz)))
    .map(node => [node.id, { tx: Number(node.tx), tz: Number(node.tz) }]));
  const links = new Map([...nodes.keys()].map(id => [id, []]));
  for (const [a, b] of Array.isArray(nav.links) ? nav.links : []) {
    if (!nodes.has(a) || !nodes.has(b)) continue;
    const weight = distance(nodes.get(a), nodes.get(b));
    links.get(a).push({ id: b, weight });
    links.get(b).push({ id: a, weight });
  }
  return { nodes, links };
}

function shortestPath(graph, startId, endId) {
  if (!graph.nodes.has(startId) || !graph.nodes.has(endId)) return [];
  const costs = new Map([[startId, 0]]);
  const previous = new Map();
  const order = new Map([...graph.nodes.keys()].map((id, index) => [id, index]));
  const settled = new Set(), queue = [];
  push(queue, { id: startId, cost: 0, order: order.get(startId) });
  while (queue.length) {
    const { id: current, cost: best } = pop(queue);
    if (settled.has(current) || best !== costs.get(current)) continue;
    if (current === endId) break;
    settled.add(current);
    for (const edge of graph.links.get(current) || []) {
      const next = best + edge.weight;
      if (next >= (costs.get(edge.id) ?? Infinity)) continue;
      costs.set(edge.id, next);
      previous.set(edge.id, current);
      push(queue, { id: edge.id, cost: next, order: order.get(edge.id) });
    }
  }
  if (!Number.isFinite(costs.get(endId))) return [];
  const ids = [];
  for (let id = endId; id; id = previous.get(id)) ids.push(id);
  return ids.reverse().map(id => graph.nodes.get(id));
}

function closestRoadSegment(graph, position) {
  let nearest = null;
  for (const [a, edges] of graph.links) {
    const from = graph.nodes.get(a);
    for (const { id: b } of edges) {
      if (a > b) continue;
      const to = graph.nodes.get(b);
      const dx = to.tx - from.tx;
      const dz = to.tz - from.tz;
      const t = Math.max(0, Math.min(1, ((position.tx - from.tx) * dx + (position.tz - from.tz) * dz) / (dx * dx + dz * dz || 1)));
      const point = { tx: from.tx + dx * t, tz: from.tz + dz * t };
      const gap = distance(point, position);
      if (!nearest || gap < nearest.gap) nearest = { a, b, point, gap };
    }
  }
  return nearest;
}

/** Navigation links are the authored local roads. A traveller joins the closest link and follows it to a gate. */
function zoneRoadRoute(nav, from, toGateId) {
  if (!from || !Number.isFinite(Number(from.tx)) || !Number.isFinite(Number(from.tz))) return [];
  const graph = roadGraph(nav);
  if (!graph.nodes.has(toGateId)) return [];
  const position = { tx: Number(from.tx), tz: Number(from.tz) };
  const startGate = [...graph.nodes].find(([id, point]) => id.startsWith('gate_') && distance(point, position) < 0.5)?.[0];
  if (startGate) return shortestPath(graph, startGate, toGateId);
  const segment = closestRoadSegment(graph, position);
  if (!segment) return [];
  const options = [segment.a, segment.b].map(id => {
    const tail = shortestPath(graph, id, toGateId);
    return { tail, length: tail.length ? distance(segment.point, graph.nodes.get(id))
      + tail.slice(1).reduce((sum, point, index) => sum + distance(tail[index], point), 0) : Infinity };
  }).sort((left, right) => left.length - right.length);
  return options[0].tail.length ? [segment.point, ...options[0].tail] : [];
}

function pointAlongZoneRoad(points, progress) {
  if (!points.length) return null;
  const total = points.slice(1).reduce((sum, point, index) => sum + distance(points[index], point), 0);
  let remaining = total * Math.max(0, Math.min(1, progress));
  for (let index = 1; index < points.length; index += 1) {
    const from = points[index - 1];
    const to = points[index];
    const segment = distance(from, to);
    if (remaining > segment && index < points.length - 1) { remaining -= segment; continue; }
    const t = segment ? Math.min(1, remaining / segment) : 1;
    return { tx: from.tx + (to.tx - from.tx) * t, tz: from.tz + (to.tz - from.tz) * t };
  }
  return points[points.length - 1];
}

// Travellers repeatedly sample the same entrance-to-exit paths as they move.
// Cache only these fixed paths. Position/progress is always evaluated for this update.
const gatePaths = new WeakMap();
function pointOnGateRoad(nav, from, toGateId, progress) {
  if (!nav) return null;
  const effective = resolveRoadNavigation(nav);
  const topology = JSON.stringify([effective.nodes, effective.links]);
  let entry = gatePaths.get(effective);
  if (!entry || entry.topology !== topology) {
    entry = { topology, paths: new Map() };
    gatePaths.set(effective, entry);
  }
  const key = JSON.stringify([from.tx, from.tz, toGateId]);
  if (!entry.paths.has(key)) {
    if (entry.paths.size >= 16) entry.paths.delete(entry.paths.keys().next().value);
    entry.paths.set(key, zoneRoadRoute(nav, from, toGateId));
  }
  const point = pointAlongZoneRoad(entry.paths.get(key), progress);
  return point && { tx: point.tx, tz: point.tz };
}

module.exports = { zoneRoadRoute, pointAlongZoneRoad, pointOnGateRoad };
