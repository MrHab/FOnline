'use strict';
// Authored geography only. No running server, accounts, saves or simulation state.
const fs = require('node:fs'), path = require('node:path');
const root = path.resolve(__dirname, '..');
const graph = require('../data/kromka/zone-graph.json');
const runtime = require('../src/server/zone-runtime').createZoneRuntime({
  graph, zonesDir: path.join(root, 'data/zones'), normalize: row => row
});
const world = runtime.worldMap();
const { normalizeCatalog, publicHuntingGroundMapMarker, publicOutpostMapMarker } = require('../src/server/open-world-alife');
const anomalyClusters = require('../src/server/anomaly-clusters');
const { normalizePublicEventCatalog } = require('../src/server/public-events');
const { hash01 } = require('../src/server/danger-ecology');
const alife = normalizeCatalog(JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/open-world-alife.json'), 'utf8')));
const clusters = anomalyClusters.normalizeCatalog(JSON.parse(fs.readFileSync(
  path.join(root, 'data/kromka/anomaly-clusters.json'), 'utf8')));
const publicEvents = normalizePublicEventCatalog(JSON.parse(fs.readFileSync(
  path.join(root, 'data/kromka/public-events.json'), 'utf8')));
const zonesById = new Map(world.zones.map(zone => [zone.id, zone]));
for (const site of alife.huntingGrounds) {
  const zone = zonesById.get(site.locationId);
  if (!zone) throw new Error(`Hunting ground ${site.id} has no world-map zone ${site.locationId}`);
  (zone.alifeSites ||= []).push(publicHuntingGroundMapMarker(site));
}
for (const site of alife.outposts) {
  const zone = zonesById.get(site.locationId);
  const place = (zone?.places || []).find(row => (row.id || row.locationId) === site.siteLocationId);
  if (!place) throw new Error(`Outpost ${site.id} has no authored world-map place ${site.siteLocationId}`);
  (zone.alifeSites ||= []).push(publicOutpostMapMarker(site, place));
}
for (const cluster of clusters.clusters) {
  const zone = zonesById.get(cluster.locationId);
  if (!zone) throw new Error(`Anomaly cluster ${cluster.id} has no world-map zone ${cluster.locationId}`);
  (zone.alifeSites ||= []).push(anomalyClusters.publicMapMarker(cluster));
}
for (const site of publicEvents.raiderBaseSites) {
  const zone = zonesById.get(site.zoneId);
  const definition = runtime.ensure({}, site.zoneId);
  const anchors = definition.zone?.eventAnchors || [];
  if (!zone || !anchors.length) throw new Error(`Raider base ${site.id} needs an event anchor in ${site.zoneId}`);
  const anchor = anchors[Math.floor(hash01(`${site.id}:anchor`) * anchors.length)];
  const width = Number(definition.map?.width || 320);
  const depth = Number(definition.map?.depth || 320);
  const x = (Number(anchor.tx) - width / 4 + 0.5) * 2;
  const z = (Number(anchor.tz) - depth / 4 + 0.5) * 2;
  (zone.alifeSites ||= []).push({ id: site.id, kind: 'raiderBase',
    displayName: 'База налётчиков', u: (x + width / 2) / width,
    v: (depth / 2 - z) / depth, active: false, nextActiveAt: 0, danger: 3 });
}
const dest = path.join(root, 'unity-client/Assets/Resources/RealmOfAshes/WorldMapOverview.json');
fs.writeFileSync(dest, JSON.stringify(world) + '\n');
console.log(`Bundled world overview: ${world.zones.length} zones, ${fs.statSync(dest).size} bytes`);
