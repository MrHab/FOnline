'use strict';

const loreNames = new Map(require('../../data/kromka/locations.json').locations
  .map(location => [location.id, location.displayName]));
const { isDeepStrictEqual } = require('node:util');

function hasActualMoney(value) {
  if (!value || typeof value !== 'object') return false;
  if (Array.isArray(value)) return value.some(hasActualMoney);
  if ((value.id === 'silver' || value.itemId === 'silver') && Number(value.qty ?? value.count ?? 0) !== 0) return true;
  if (Object.hasOwn(value, 'silver') && Number(value.silver) !== 0) return true;
  if (Object.hasOwn(value, 'caps') && Number(value.caps) !== 0) return true;
  return Object.values(value).some(hasActualMoney);
}

function withoutMonetaryIdentities(value) {
  if (Array.isArray(value)) return value.map(withoutMonetaryIdentities);
  if (!value || typeof value !== 'object') return value;
  return Object.fromEntries(Object.entries(value)
    .filter(([key]) => !['monetaryWalletEpoch', 'monetaryEpochs', 'monetaryEpoch'].includes(key))
    .map(([key, row]) => [key, withoutMonetaryIdentities(row)]));
}

function preserveArchiveGeneration(target, id, row) {
  const previous = target[id];
  if (!previous) { target[id] = row; return; }
  if (previous === row || isDeepStrictEqual(previous, row)) return;
  // Empty authored defaults can be imported again on restart. An identical
  // empty record is no new holding; don't grow the archive on every boot.
  if (!hasActualMoney(row) && Object.values(target).some(saved => saved?.id === row.id
    && !hasActualMoney(saved) && isDeepStrictEqual(withoutMonetaryIdentities(saved), withoutMonetaryIdentities(row)))) return;
  const epoch = row.monetaryEpochs?.treasury || row.monetaryEpochs?.inventory || row.monetaryEpochs?.cargo;
  const oldEpoch = previous.monetaryEpochs?.treasury || previous.monetaryEpochs?.inventory || previous.monetaryEpochs?.cargo;
  if (epoch && epoch === oldEpoch) { target[id] = row; return; }
  // Preserve original IDs inside records. The archive key distinguishes
  // generations when a retired authored ID is reused later.
  let generation = 1;
  while (target[`${id}#retired_${generation}`]) generation++;
  target[`${id}#retired_${generation}`] = row;
}

// Spatial authority belongs to Unity. The procedural generator remains available
// only to legacy-map fixtures; a missing flag must never revive it in Kromka.
function usesAuthoredWorldSites(map = {}) {
  return map.worldRevision === 'kromka-1' || map.sitePlacement === 'unity-authored';
}

function authoredNodeForSite(map = {}, site = {}) {
  const keys = new Set([site.id, site.locationId].filter(Boolean));
  return (Array.isArray(map.nodes) ? map.nodes : []).find(node => node
    && (keys.has(node.id) || keys.has(node.locationId))) || null;
}

// Места, которые остались на карте, но больше не живут в симуляции поселений:
// «Баланс» — подземелье Комитета, а не город (библия, 4.4), в нём нет ни
// торговца, ни охраны, ни жителей. Их прежняя запись уходит в архив, как у
// снятых с карты мест.
const RETIRED_SITE_IDS = new Set(['balanceBunker']);

function isPlacedWorldSite(map, site) {
  return !!site && !site.districtInterest && !String(site.id || '').startsWith('district_interest_')
    && !RETIRED_SITE_IDS.has(String(site.id || ''))
    && !!authoredNodeForSite(map, site);
}

function authoredSiteName(map, site) {
  const node = authoredNodeForSite(map, site);
  return node ? String(node.label || loreNames.get(node.locationId || node.id) || site.name || site.id).slice(0, 96) : site.name;
}

// Preserve the complete old records, including inventories and progress, without
// letting obsolete procedural sites participate in new simulation/events. No
// authored location IDs, character saves or quest histories are rewritten.
function archiveUnplacedWorldSites(state, map) {
  if (!usesAuthoredWorldSites(map)) return false;
  const removed = Object.entries(state.sites || {}).filter(([, site]) => !isPlacedWorldSite(map, site));
  if (!removed.length) return false;
  const archive = state.retiredWorldSites ||= {
    schema: 'realm.retiredWorldSites.v1', reason: 'unity-authored-placement',
    sites: {}, parties: {}, worldTasks: [], worldZones: [], cargoLedger: {}
  };
  const refs = new Set();
  for (const [id, site] of removed) {
    preserveArchiveGeneration(archive.sites, id, site);
    refs.add(id);
    if (site.locationId) refs.add(site.locationId);
    delete state.sites[id];
  }
  const referenceKeys = new Set(['siteId', 'worldSiteId', 'sourceSiteId', 'targetSiteId',
    'fromSiteId', 'toSiteId', 'homeSiteId', 'destinationSiteId', 'originSiteId', 'locationId', 'roomId', 'route',
    'partyId', 'caravanId', 'escortPartyId', 'targetPartyId', 'worldZoneId', 'zoneId']);
  function referencesRetired(value, key = '') {
    if (typeof value === 'string') return (referenceKeys.has(key) || key.endsWith('SiteId')) && refs.has(value);
    if (Array.isArray(value)) return value.some(row => referencesRetired(row, key));
    return value && typeof value === 'object'
      && Object.entries(value).some(([field, row]) => referencesRetired(row, field));
  }
  for (const key of ['parties', 'cargoLedger']) {
    archive[key] ||= {};
    for (const [id, row] of Object.entries(state[key] || {})) {
      if (!referencesRetired(row)) continue;
      preserveArchiveGeneration(archive[key], id, row);
      if (key === 'parties') refs.add(id);
      delete state[key][id];
    }
  }
  for (const key of ['worldZones', 'worldTasks']) {
    archive[key] ||= [];
    state[key] = (state[key] || []).filter(row => {
      if (!referencesRetired(row)) return true;
      archive[key].push(row);
      if (row.id) refs.add(row.id);
      return false;
    });
  }
  return true;
}

module.exports = { usesAuthoredWorldSites, authoredNodeForSite, authoredSiteName, isPlacedWorldSite, archiveUnplacedWorldSites };
