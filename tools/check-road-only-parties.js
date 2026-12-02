#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const { zoneRoadRoute, pointAlongZoneRoad } = require('../src/server/zone-road-route');
const { planWorldPartyRoadRoute } = require('../src/server/world-party-road-route');
const { pointToSegmentDistance } = require('../src/server/global-infrastructure');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');

const location = require('../data/zones/authored/z_09_11.json');
const local = zoneRoadRoute(location.zone.nav, location.entryFromSouth, 'gate_north');
assert(local.length > 5, 'the road between gates contains authored turns');
assert.deepEqual(zoneRoadRoute({}, location.entryFromSouth, 'gate_north'), [],
  'a missing road cannot silently become a straight cross-country route');
const midpoint = pointAlongZoneRoad(local, 0.5);
const straightMidpoint = {
  tx: (location.entryFromSouth.tx + location.entryFromNorth.tx) / 2,
  tz: (location.entryFromSouth.tz + location.entryFromNorth.tz) / 2
};
assert(Math.hypot(midpoint.tx - straightMidpoint.tx, midpoint.tz - straightMidpoint.tz) > 8,
  'the offscreen group follows road bends instead of the gate-to-gate chord');

const graph = require('../data/kromka/zone-graph.json');
const segments = [];
for (const zone of graph.zones) {
  const file = path.join(__dirname, '../data/zones/authored', `${zone.id}.json`);
  if (!fs.existsSync(file)) continue;
  const nav = JSON.parse(fs.readFileSync(file, 'utf8')).zone?.nav;
  const nodes = new Map((nav?.nodes || []).map(node => [node.id, node]));
  for (const [a, b] of nav?.links || []) {
    if (!nodes.has(a) || !nodes.has(b)) continue;
    const world = node => ({ x: zone.col * 20 + Number(node.tx) / 8,
      y: (zone.row + 1) * 20 - Number(node.tz) / 8 });
    segments.push([world(nodes.get(a)), world(nodes.get(b))]);
  }
}
function roadDistance(point) {
  let best = Infinity;
  for (const [a, b] of segments) best = Math.min(best, pointToSegmentDistance(point, a, b));
  return best;
}

const map = require('../data/global-map.json');
const node = id => map.nodes.find(row => row.id === id);
for (const [fromId, toId] of [['caravanCamp', 'secondHaven']]) {
  const route = planWorldPartyRoadRoute(node(fromId), node(toId));
  assert(route.length > 10, `${fromId} to ${toId} has a continuous road route`);
  for (const point of route) assert(roadDistance(point) < 0.04,
    `${fromId} to ${toId}: waypoint ${JSON.stringify(point)} left the road`);
  for (let index = 1; index < route.length; index += 1) {
    const mid = { x: (route[index - 1].x + route[index].x) / 2,
      y: (route[index - 1].y + route[index].y) / 2 };
    assert(roadDistance(mid) < 0.65,
      `${fromId} to ${toId}: segment ${index} cut across terrain`);
  }
}
const temp = fs.mkdtempSync(path.join(os.tmpdir(), 'kromka-road-parties-'));
try {
  const sim = createWastelandSimulation({ stateFile: path.join(temp, 'world.json'),
    getGlobalMap: () => map, gameDayRealMs: 3600000 });
  const state = sim.state();
  state.worldHour = 100;
  state.parties = {};
  const start = node('caravanCamp');
  const finish = node('secondHaven');
  const approach = planWorldPartyRoadRoute(start, finish)[70];
  state.sites.road_goal = { id: 'road_goal', name: 'Road goal', type: 'settlement',
    locationId: 'secondHaven', x: finish.x, y: finish.y, owner: 'neutral', security: 30, danger: 1 };
  state.parties.test_patrol = { id: 'test_patrol', name: 'Road patrol', kind: 'patrol',
    faction: 'uprava', state: 'moving', x: approach.x + 0.4, y: approach.y + 0.4, speedKmh: 30,
    baseSpeedKmh: 30, speedProfileVersion: 2, strength: 60, members: 5,
    homeSiteId: 'caravanCamp', destinationSiteId: 'road_goal', nextDecisionHour: 999,
    cargo: {}, playerMembers: [], infrastructureRoutePoints: [] };
  sim.tick(Date.now() + 1000, { hours: 0.001, force: true });
  const moving = state.parties.test_patrol;
  assert(moving?.infrastructureRoutePoints?.length > 10,
    'the live background simulation uses the road route for a patrol: '
    + JSON.stringify({ party: moving && { state: moving.state, x: moving.x, y: moving.y,
      destinationSiteId: moving.destinationSiteId, routeLength: moving.infrastructureRoutePoints?.length },
    site: state.sites.road_goal && { x: state.sites.road_goal.x, y: state.sites.road_goal.y },
    parties: Object.keys(state.parties).slice(0, 8), events: state.events?.slice(-3) }));
  assert(roadDistance(moving) < 0.04, 'the patrol moves on the road after departing a site');
} finally {
  fs.rmSync(temp, { recursive: true, force: true });
}
console.log('PASS caravans and patrols route through authored roads in loaded sectors and the background world');
