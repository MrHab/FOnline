'use strict';

const SIZE = 320;

function inside(x, z, outline) {
  let hit = false;
  for (let i = 0, j = outline.length - 1; i < outline.length; j = i++) {
    const a = outline[i], b = outline[j];
    if ((a[1] > z) !== (b[1] > z) && x < (b[0] - a[0]) * (z - a[1]) / (b[1] - a[1]) + a[0]) hit = !hit;
  }
  return hit;
}

function normalizeCatalog(input = {}) {
  const ids = new Set();
  const locations = new Set();
  const fieldIds = new Set();
  const clusters = (input.clusters || []).map(row => {
    if (!row || !/^cluster_[a-z0-9_]+$/.test(row.id) || ids.has(row.id)
      || !/^z_\d\d_\d\d$/.test(row.locationId) || locations.has(row.locationId)
      || !Number.isFinite(row.x) || !Number.isFinite(row.z)
      || !Array.isArray(row.outline) || row.outline.length !== 5
      || !Array.isArray(row.fields) || row.fields.length < 2)
      throw new Error(`invalid anomaly cluster ${row?.id || ''}`);
    ids.add(row.id);
    locations.add(row.locationId);
    const outline = row.outline.map(pair => {
      if (!Array.isArray(pair) || pair.length !== 2 || !pair.every(Number.isFinite)
        || Math.abs(row.x + pair[0]) > SIZE / 2 - 4 || Math.abs(row.z + pair[1]) > SIZE / 2 - 4)
        throw new Error(`invalid anomaly outline ${row.id}`);
      return pair;
    });
    const fields = row.fields.map(field => {
      if (!field?.id || fieldIds.has(field.id) || !field.type
        || !Number.isFinite(field.x) || !Number.isFinite(field.z)
        || !Number.isFinite(field.radius) || field.radius < 0.75
        || !inside(field.x - row.x, field.z - row.z, outline))
        throw new Error(`invalid anomaly cluster field ${field?.id || row.id}`);
      fieldIds.add(field.id);
      return Object.freeze({ ...field, placement: 'authored' });
    });
    return Object.freeze({ ...row, outline, fields });
  });
  return Object.freeze({ clusters, byLocation: new Map(clusters.map(row => [row.locationId, row])) });
}

function publicMapMarker(cluster) {
  return {
    id: cluster.id, kind: 'anomalyCluster', displayName: cluster.displayName,
    x: cluster.x, z: cluster.z, outline: cluster.outline,
    fieldCount: cluster.fields.length,
    u: (cluster.x + SIZE / 2) / SIZE, v: (SIZE / 2 - cluster.z) / SIZE,
    active: true
  };
}

function fieldsForLocation(catalog, locationId, original = []) {
  const cluster = catalog.byLocation.get(locationId);
  return cluster ? original.concat(cluster.fields) : original;
}

module.exports = { normalizeCatalog, publicMapMarker, fieldsForLocation, inside };
