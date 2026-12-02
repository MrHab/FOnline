'use strict';

const assert = require('node:assert/strict');
const path = require('node:path');
const clusterSystem = require('../src/server/anomaly-clusters');
const { createAnomalySystem } = require('../src/server/anomalies');
const { groundHeight, isWaterAt } = require('../src/server/sector-surface');

const root = path.resolve(__dirname, '..');
const catalog = clusterSystem.normalizeCatalog(require('../data/kromka/anomaly-clusters.json'));
const anomalyTypes = require('../data/anomalies.json');
const surfaces = require('../data/kromka/sector-surfaces.json');
const typeIds = new Set(anomalyTypes.types.map(row => row.id));
const overview = require('../unity-client/Assets/Resources/RealmOfAshes/WorldMapOverview.json');
const alife = require('../src/server/open-world-alife');
const outposts = alife.normalizeCatalog(require('../data/kromka/open-world-alife.json')).outposts;

for (const outpost of outposts) {
  const zone = overview.zones.find(row => row.id === outpost.locationId);
  const marker = zone?.alifeSites?.find(row => row.id === outpost.id);
  const place = zone?.places?.find(row => row.id === outpost.siteLocationId);
  assert(marker && place && marker.kind === 'outpost' && marker.active,
    `${outpost.id}: bundled world map lacks its permanent outpost marker`);
  assert.equal(marker.u, place.u, `${outpost.id}: outpost marker must match its authored place`);
  assert.equal(marker.v, place.v, `${outpost.id}: outpost marker must match its authored place`);
  assert.equal(marker.ownerFaction, outpost.ownerFaction,
    `${outpost.id}: bundled map needs a faction colour until live ownership arrives`);
}

for (const cluster of catalog.clusters) {
  const location = require(`../data/zones/authored/${cluster.locationId}.json`);
  const authored = location.anomalyFields || [];
  const fields = clusterSystem.fieldsForLocation(catalog, cluster.locationId, authored);
  assert.equal(fields.length, authored.length + cluster.fields.length);
  assert(cluster.fields.length >= 3, `${cluster.id}: a cluster needs several active hazards`);
  assert(cluster.fields.every(row => typeIds.has(row.type)), `${cluster.id}: unknown hazard type`);
  const ids = new Set(fields.map(row => row.id));
  assert.equal(ids.size, fields.length, `${cluster.id}: duplicate hazard ID`);
  const nodes = new Map((location.zone?.nav?.nodes || []).map(row => [row.id, row]));
  const surface = surfaces.profiles.find(row => row.locationId === cluster.locationId);
  assert(surface, `${cluster.id}: no authored ground profile`);
  for (const field of cluster.fields) {
    let roadDistance = Infinity;
    for (const [startId, endId] of location.zone?.nav?.links || []) {
      const start = nodes.get(startId), end = nodes.get(endId);
      if (!start || !end) continue;
      const dx = end.x - start.x, dz = end.z - start.z;
      const fraction = Math.max(0, Math.min(1,
        ((field.x - start.x) * dx + (field.z - start.z) * dz) / (dx * dx + dz * dz || 1)));
      roadDistance = Math.min(roadDistance,
        Math.hypot(field.x - start.x - fraction * dx, field.z - start.z - fraction * dz));
    }
    assert(roadDistance > field.radius + 6, `${field.id}: hazard intersects a mapped route`);
    assert(!isWaterAt(surface, field.x, field.z, field.radius, surfaces.relief),
      `${field.id}: hazard is submerged`);
    const height = groundHeight(surface, surfaces.relief, field.x, field.z, true);
    for (const [dx, dz] of [[3, 0], [-3, 0], [0, 3], [0, -3]])
      assert(Math.abs(groundHeight(surface, surfaces.relief, field.x + dx, field.z + dz, true) - height) < 1.2,
        `${field.id}: hazard is on a steep slope`);
  }

  // The authoritative anomaly system must expose every added hazard to clients
  // and to artifact births, rather than drawing a harmless map-only polygon.
  const runtime = createAnomalySystem({ catalog: anomalyTypes,
    fieldsForLocation: () => fields });
  const snapshot = runtime.snapshot('cluster-probe', cluster.locationId);
  for (const field of cluster.fields)
    assert(snapshot.fields.some(row => row.id === field.id && row.type === field.type && row.active),
      `${cluster.id}: hazard missing from authoritative snapshot`);

  const mapZone = overview.zones.find(zone => zone.id === cluster.locationId);
  const marker = mapZone?.alifeSites?.find(row => row.id === cluster.id);
  assert(marker && marker.kind === 'anomalyCluster' && marker.outline.length === 5,
    `${cluster.id}: bundled world map lacks its five-sided marker`);
  assert(Math.abs(marker.u - (cluster.x + 160) / 320) < 1e-6
    && Math.abs(marker.v - (160 - cluster.z) / 320) < 1e-6,
    `${cluster.id}: marker does not match the hazard centre`);
}

console.log(`Anomaly clusters OK: ${catalog.clusters.length} regions, server hazards and bundled map markers.`);
