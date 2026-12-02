'use strict';

const fs = require('node:fs');
const path = require('node:path');
const graph = require('../../data/kromka/zone-graph.json');
const { zoneRoadRoute } = require('./zone-road-route');

const ZONE_POINTS = 20;
const TILE_COUNT = 160;
const byId = new Map(graph.zones.map(zone => [zone.id, zone]));
const locations = new Map();
const reverse = { north: 'south', south: 'north', east: 'west', west: 'east' };

function location(zone) {
  if (locations.has(zone.id)) return locations.get(zone.id);
  const file = path.join(__dirname, '../../data/zones/authored', `${zone.id}.json`);
  const row = fs.existsSync(file) ? JSON.parse(fs.readFileSync(file, 'utf8')) : null;
  locations.set(zone.id, row);
  return row;
}

function zoneAt(point) {
  const col = Math.floor(Number(point.x) / ZONE_POINTS);
  const row = Math.floor(Number(point.y) / ZONE_POINTS);
  const direct = [...byId.values()].find(zone => zone.col === col && zone.row === row);
  if (direct) return direct;
  return [...byId.values()].reduce((best, zone) => {
    const d = Math.hypot((zone.col + 0.5) * ZONE_POINTS - point.x, (zone.row + 0.5) * ZONE_POINTS - point.y);
    return !best || d < best.d ? { zone, d } : best;
  }, null)?.zone || null;
}

function zonePath(from, to) {
  if (!from || !to) return [];
  const previous = new Map([[from.id, null]]);
  const queue = [from.id];
  for (let head = 0; head < queue.length && !previous.has(to.id); head += 1) {
    const zone = byId.get(queue[head]);
    for (const edge of Object.values(zone.edges || {})) {
      const next = byId.get(edge?.to);
      if (!next || edge.open === false || previous.has(next.id) || (next.city && next.id !== to.id)) continue;
      previous.set(next.id, zone.id);
      queue.push(next.id);
    }
  }
  if (!previous.has(to.id)) return [];
  const ids = [];
  for (let id = to.id; id; id = previous.get(id)) ids.push(id);
  return ids.reverse().map(id => byId.get(id));
}

function directionTo(from, to) {
  return Object.entries(from.edges || {}).find(([, edge]) => edge?.to === to?.id && edge.open !== false)?.[0] || '';
}

function localPoint(zone, point) {
  return { tx: (Number(point.x) - zone.col * ZONE_POINTS) * TILE_COUNT / ZONE_POINTS,
    tz: ((zone.row + 1) * ZONE_POINTS - Number(point.y)) * TILE_COUNT / ZONE_POINTS };
}

function worldPoint(zone, point) {
  return { x: zone.col * ZONE_POINTS + point.tx * ZONE_POINTS / TILE_COUNT,
    y: (zone.row + 1) * ZONE_POINTS - point.tz * ZONE_POINTS / TILE_COUNT };
}

function nearestRoadNode(nav, target) {
  return (nav?.nodes || []).filter(node => Number.isFinite(Number(node.tx)) && Number.isFinite(Number(node.tz)))
    .reduce((best, node) => {
      const d = Math.hypot(Number(node.tx) - target.tx, Number(node.tz) - target.tz);
      return !best || d < best.d ? { node, d } : best;
    }, null)?.node || null;
}

/** World party path through authored sector roads; endpoints at sites join the nearest road. */
function planWorldPartyRoadRoute(from, to) {
  if (![from?.x, from?.y, to?.x, to?.y].every(value => Number.isFinite(Number(value)))) return [];
  const zones = zonePath(zoneAt(from), zoneAt(to));
  if (!zones.length) return [];
  const result = [];
  for (let index = 0; index < zones.length; index += 1) {
    const zone = zones[index];
    const loc = location(zone);
    if (!loc?.zone?.nav) continue; // city: travellers meet its road at the neighbouring gate
    const previous = zones[index - 1];
    const next = zones[index + 1];
    const arrival = previous ? reverse[directionTo(previous, zone)] : '';
    const departure = next ? directionTo(zone, next) : '';
    const startGate = arrival && loc.zone.nav.nodes.find(node => node.id === `gate_${arrival}`);
    const start = startGate || localPoint(zone, from);
    const target = departure ? `gate_${departure}` : nearestRoadNode(loc.zone.nav, localPoint(zone, to))?.id;
    if (!target) return [];
    const segment = zoneRoadRoute(loc.zone.nav, start, target);
    if (!segment.length) return [];
    for (const point of segment) {
      const world = worldPoint(zone, point);
      const last = result[result.length - 1];
      if (!last || Math.hypot(last.x - world.x, last.y - world.y) > 0.001) result.push(world);
    }
  }
  if (result.length === 1) result.push({ ...result[0] });
  return result;
}

module.exports = { planWorldPartyRoadRoute };
