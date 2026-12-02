'use strict';

const buildingTiers = require('./building-tiers');
const { frozenJobOutput } = require('./retired-materials-migration');
const retiredRepairStation = require('./retired-repair-station');

const BASE_SCHEMA_VERSION = 1;

function cleanId(value = '', max = 96) {
  return String(value || '').replace(/[^a-zA-Z0-9_:-]/g, '').slice(0, max);
}

function createPersonalBase(accountId = '', now = Date.now()) {
  return {
    schemaVersion: BASE_SCHEMA_VERSION,
    accountId: cleanId(accountId),
    rights: { granted: false, outcomeId: '', questId: 'personal_aktov_air_rights', grantedAt: 0 },
    tier: 1,
    objects: [],
    permissions: {},
    jobs: [],
    residents: [],
    residentStates: {},
    inventory: {},
    inventoryRuntime: {},
    createdAt: Number(now),
    updatedAt: Number(now)
  };
}

function sanitizePersonalBase(input = {}, accountId = '', catalog = {}, now = Date.now()) {
  const base = { ...createPersonalBase(accountId, now), ...(input && typeof input === 'object' ? input : {}) };
  base.schemaVersion = BASE_SCHEMA_VERSION;
  base.accountId = cleanId(accountId || base.accountId);
  const outcomes = new Set((catalog.rightsQuest?.outcomes || []).map(row => row.id));
  base.rights = {
    granted: base.rights?.granted === true,
    outcomeId: outcomes.has(String(base.rights?.outcomeId || '')) ? String(base.rights.outcomeId) : '',
    questId: String(catalog.rightsQuest?.id || 'personal_aktov_air_rights'),
    grantedAt: Math.max(0, Number(base.rights?.grantedAt || 0))
  };
  base.tier = Math.max(1, Math.min((catalog.tiers || []).length || 1, Math.floor(Number(base.tier || 1))));
  const validTypes = new Set((catalog.objects || []).map(row => row.id));
  const seen = new Set();
  base.objects = (Array.isArray(base.objects) ? base.objects : []).map((row, index) => {
    row = retiredRepairStation.personalObject(row || {});
    const id = cleanId(row?.id || `built_${index}`);
    const typeId = cleanId(row?.typeId);
    if (!id || seen.has(id) || !validTypes.has(typeId)) return null;
    seen.add(id);
    const profile = (catalog.objects || []).find(value => value.id === typeId);
    return { id, typeId, x: Number(row.x || 0), z: Number(row.z || 0), rotation: Number(row.rotation || 0), builtAt: Math.max(0, Number(row.builtAt || 0)),
      ...buildingTiers.normalizeBuildingState(row, { legacyCraftMaxTier: profile.category === 'station' ? 5 : 0 }),
      paidMaterials: buildingTiers.costOf(Object.prototype.hasOwnProperty.call(row, 'paidMaterials')
        ? row.paidMaterials : profile.cost || {}, { currency: false }),
      constructionMaterialsSource: row.constructionMaterialsSource === 'paid' ? 'paid' : 'legacyAuthored' };
  }).filter(Boolean);
  base.permissions = Object.fromEntries(Object.entries(base.permissions || {}).slice(0, 32).map(([id, value]) => [cleanId(id), {
    visit: value?.visit === true, build: value?.build === true, storage: value?.storage === true, stations: value?.stations === true
  }]).filter(([id]) => id));
  base.jobs = (Array.isArray(base.jobs) ? base.jobs : []).map(row => ({
    id: cleanId(row?.id), typeId: cleanId(row?.typeId), startedAt: Math.max(0, Number(row?.startedAt || 0)), completesAt: Math.max(0, Number(row?.completesAt || 0)), claimed: row?.claimed === true,
    ...(row?.retiredMaterialOutput === undefined ? {} : { retiredMaterialOutput: frozenJobOutput(row.retiredMaterialOutput) }),
    ...(row?.stationObjectId ? { stationObjectId: cleanId(row.stationObjectId), stationTier: Math.max(1, Math.min(5, Math.floor(Number(row.stationTier || 1)))) } : {})
  })).filter(row => row.id && row.typeId);
  // Never evict paid, unclaimed production when trimming the history.
  base.jobs = [...base.jobs.filter(row => !row.claimed), ...base.jobs.filter(row => row.claimed).slice(-10)];
  base.residents = (Array.isArray(base.residents) ? base.residents : []).map(value => cleanId(value)).filter(Boolean).slice(0, 8);
  base.residentStates = base.residentStates && typeof base.residentStates === 'object' ? base.residentStates : {};
  base.inventory = Object.fromEntries(Object.entries(base.inventory || {}).map(([id, qty]) => [cleanId(id, 64), Math.max(0, Math.floor(Number(qty || 0))) ]).filter(([id, qty]) => id && qty > 0));
  base.inventoryRuntime = base.inventoryRuntime && typeof base.inventoryRuntime === 'object' && !Array.isArray(base.inventoryRuntime)
    ? base.inventoryRuntime : {};
  base.createdAt = Math.max(0, Number(base.createdAt || now));
  base.updatedAt = Math.max(base.createdAt, Number(base.updatedAt || now));
  return base;
}

function personalObjectEffects(object = {}, policy = buildingTiers.DEFAULT_POLICY) {
  if (!policy.types.personal?.[object.typeId]) return {};
  const state = buildingTiers.normalizeBuildingState(object);
  return buildingTiers.effectsFor(policy, { scope: 'personal', typeId: object.typeId, tier: state.buildingTier,
    legacyCraftMaxTier: state.legacyCraftMaxTier });
}

function personalBuildingCapacity(base = {}, catalog = {}, policy = buildingTiers.DEFAULT_POLICY) {
  const tier = (catalog.tiers || []).find(row => Number(row.level) === Number(base.tier)) || catalog.tiers?.[0] || {};
  let storage = 0, objects = 0, queue = 0;
  for (const object of base.objects || []) {
    const effects = personalObjectEffects(object, policy);
    storage = Math.min(50000, storage + (effects.storageCapacity || 0));
    objects = Math.min(20, objects + (effects.objectCapacity || 0));
    queue = Math.min(4, queue + (effects.queueCapacity || 0));
  }
  return { storage, objects: Number(tier.objectLimit || 0) + objects, objectBonus: objects, queueBonus: queue };
}

function personalJobSupportSpeed(base = {}, policy = buildingTiers.DEFAULT_POLICY) {
  const bonus = (base.objects || []).reduce((sum, object) =>
    sum + Math.max(0, (personalObjectEffects(object, policy).supportJobSpeed || 1) - 1), 0);
  return Number((1 + Math.min(.1, bonus)).toFixed(6));
}

function publicPersonalBase(base = {}, catalog = {}, now = Date.now(), policy = buildingTiers.DEFAULT_POLICY) {
  const tier = (catalog.tiers || []).find(row => Number(row.level) === Number(base.tier)) || catalog.tiers?.[0] || {};
  const resource = key => Number((base.objects || []).reduce((sum, placed) => {
    const amount = Number((catalog.objects || []).find(row => row.id === placed.typeId)?.[key] || 0);
    const effects = personalObjectEffects(placed, policy);
    return sum + amount * (effects[`${key}${amount >= 0 ? 'Output' : 'Use'}Multiplier`] ?? 1);
  }, 0).toFixed(3));
  return {
    schemaVersion: BASE_SCHEMA_VERSION,
    rights: { ...base.rights }, tier: base.tier, tierProfile: tier,
    objects: (base.objects || []).map(row => ({ ...row, buildingTier: buildingTiers.tierOf(row), effects: personalObjectEffects(row, policy),
      nextUpgrade: buildingTiers.previewUpgrade(row, { policy, scope: 'personal', typeId: row.typeId }) })),
    jobs: (base.jobs || []).map(row => ({ ...row, ready: !row.claimed && Number(row.completesAt || 0) <= now })),
    residents: [...(base.residents || [])], permissions: { ...(base.permissions || {}) },
    energy: resource('energy'), water: resource('water'), capacity: personalBuildingCapacity(base, catalog, policy),
    supportJobSpeed: personalJobSupportSpeed(base, policy), objectCount: (base.objects || []).length,
    inventory: { ...(base.inventory || {}) }, inventoryWeaponRuntime: Object.values(base.inventoryRuntime || {}), updatedAt: base.updatedAt
  };
}

module.exports = { BASE_SCHEMA_VERSION, createPersonalBase, publicPersonalBase, sanitizePersonalBase,
  personalObjectEffects, personalBuildingCapacity, personalJobSupportSpeed };
