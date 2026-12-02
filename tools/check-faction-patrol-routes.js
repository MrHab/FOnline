#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { pointDistanceKm } = require('../src/server/wasteland-map-geometry');
const { planRoute } = require('../src/server/danger-ecology');

const root = path.resolve(__dirname, '..');
const map = JSON.parse(fs.readFileSync(path.join(root, 'data', 'global-map.json'), 'utf8'));
const config = JSON.parse(fs.readFileSync(path.join(root, 'data', 'kromka', 'world-simulation.json'), 'utf8'));
const graph = JSON.parse(fs.readFileSync(path.join(root, 'data', 'kromka', 'zone-graph.json'), 'utf8'));
const factions = JSON.parse(fs.readFileSync(path.join(root, 'data', 'kromka', 'factions.json'), 'utf8')).factions;
const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'realm-faction-patrol-'));
const stateFile = path.join(scratch, 'state.json');
const ids = Object.keys(config.patrols.routes);

try {
  const create = () => createWastelandSimulation({ stateFile, getGlobalMap: () => map,
    worldSimulationConfig: config, gameDayRealMs: 3_600_000 });
  const sim = create();
  const state = sim.state();
  for (const id of ids) {
    const party = state.parties[id];
    const authored = config.patrols.routes[id];
    const home = state.sites[authored.homeSiteId];
    assert(party && home, `${id}: patrol and its capital exist`);
    assert.equal(party.homeSiteId, home.id);
    assert.equal(party.faction, authored.faction);
    assert.deepEqual(party.route, authored.stops);
    for (const stopId of party.route) {
      const stop = state.sites[stopId];
      assert(stop && pointDistanceKm(home, stop, map) <= config.patrols.homeRadiusKm,
        `${id}: ${stopId} is a reachable authored site near its capital`);
    }
    party.destinationSiteId = '';
    party.nextDecisionHour = 0;
  }

  const zones = graph.zones;
  const byId = new Map(zones.map(zone => [zone.id, zone]));
  const byCell = new Map(zones.map(zone => [`${zone.col}:${zone.row}`, zone]));
  const roads = new Set(zones.filter(zone => !zone.city &&
    ((zone.roads || []).length || (zone.places || []).some(place => place.road)))
    .map(zone => zone.id));
  for (const faction of factions) {
    const capital = zones.find(zone => zone.city === faction.capitalLocationId
      || (zone.places || []).some(place => place.locationId === faction.capitalLocationId));
    assert(capital, `${faction.id}: authored capital has a sector`);
    const near = cell => Math.max(Math.abs(cell.sx - capital.col), Math.abs(cell.sy - capital.row)) <= 2;
    const stops = zones.filter(zone => !zone.city && near({ sx: zone.col, sy: zone.row }))
      .flatMap(zone => (zone.places || []).filter(place => place.road
        && place.kind !== 'lair' && !place.locationId.startsWith('coreBase'))
        .map(place => ({ zone, place })));
    assert(stops.some(({ zone }) => {
      if (zone.id === capital.id) return false;
      return !!planRoute({ sx: capital.col, sy: capital.row }, { sx: zone.col, sy: zone.row },
        (sx, sy) => Object.values(byCell.get(`${sx}:${sy}`)?.edges || {})
          .filter(edge => edge && edge.open !== false)
          .map(edge => byId.get(edge.to))
          .filter(next => next && near({ sx: next.col, sy: next.row })
            && (roads.has(next.id) || next.id === capital.id))
          .map(next => ({ sx: next.col, sy: next.row })),
        () => 0, { through: (sx, sy) => !byCell.get(`${sx}:${sy}`)?.city });
    }), `${faction.id}: a nearby point of interest is reachable by road from its capital`);
  }
  sim.tick(state.lastTickAt + 600_000);
  for (const id of ids) {
    const party = state.parties[id];
    const home = state.sites[party.homeSiteId];
    const target = state.sites[party.destinationSiteId];
    assert(target && pointDistanceKm(home, target, map) <= config.patrols.homeRadiusKm,
      `${id}: autonomous target remains near its capital`);
  }

  // An old save keeps its NPCs and progress, but loses the obsolete world-wide route.
  const saved = JSON.parse(fs.readFileSync(stateFile, 'utf8'));
  const old = saved.parties.klim_road_patrol;
  old.faction = 'old_klim';
  old.homeSiteId = 'settlement';
  old.route = ['roadOutpost', 'oilPump', 'settlement'];
  old.destinationSiteId = 'oilPump';
  old.assignment = null;
  old.patrolTerritoryVersion = 0;
  fs.writeFileSync(stateFile, JSON.stringify(saved));
  const migrated = create().state().parties.klim_road_patrol;
  assert.equal(migrated.faction, 'uprava');
  assert.equal(migrated.homeSiteId, 'sluiceCity');
  assert.deepEqual(migrated.route, config.patrols.routes.klim_road_patrol.stops);
  assert.equal(migrated.destinationSiteId, 'sluiceCity');
  console.log('PASS six capital patrol areas, local autonomous targets and legacy save migration');
} finally {
  const resolved = path.resolve(scratch);
  if (resolved.startsWith(`${path.resolve(os.tmpdir())}${path.sep}`)
    && path.basename(resolved).startsWith('realm-faction-patrol-')) {
    fs.rmSync(resolved, { recursive: true, force: true });
  }
}
