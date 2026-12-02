'use strict';

// Pure building progression. Callers collect the quoted cost and atomically
// adopt next together with the owner's inventory; this module owns no wallet.
const VERSION = 1, MAX_TIER = 5;
const own = (value, key) => Object.prototype.hasOwnProperty.call(value || {}, key);
const id = value => typeof value === 'string' && /^[a-zA-Z0-9_:-]{1,170}$/.test(value)
  && !['__proto__', 'prototype', 'constructor'].includes(value);
const dictionary = value => value && typeof value === 'object' && !Array.isArray(value);
const effectBounds = Object.freeze({ craftMaxTier: [1, 5], jobSpeed: [1, 2], supportJobSpeed: [1, 1.1], energyOutputMultiplier: [1, 2],
  waterOutputMultiplier: [1, 2], energyUseMultiplier: [.5, 1], waterUseMultiplier: [.5, 1],
  storageCapacity: [0, 10000], objectCapacity: [0, 16], queueCapacity: [0, 4],
  maintenanceFeePct: [0, .05], defenseMultiplier: [1, 2], productionMultiplier: [1, 2] });
function safe(value, label = 'quantity') {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid building ${label}`);
  return value;
}
function sum(a, b) { return safe(safe(a) + safe(b), 'total'); }
function costOf(raw = {}, { currency = true } = {}) {
  if (!dictionary(raw)) throw new TypeError('Building cost must be an object');
  const result = {};
  for (const [key, qty] of Object.entries(raw)) {
    if (!id(key)) throw new TypeError('Invalid building material ID');
    safe(qty, 'cost');
    if (qty && (currency || key !== 'silver')) result[key] = qty;
  }
  return result;
}
function mergeMaterials(...rows) {
  const result = {};
  for (const row of rows) for (const [key, qty] of Object.entries(costOf(row, { currency: false })))
    result[key] = sum(result[key] || 0, qty);
  return result;
}
function normalizePolicy(raw) {
  if (!dictionary(raw) || raw.version !== VERSION || raw.maxTier !== MAX_TIER
    || !dictionary(raw.profiles) || !dictionary(raw.types)) throw new TypeError('Unsupported building tier policy');
  const profiles = {}, types = {};
  for (const [name, row] of Object.entries(raw.profiles)) {
    if (!id(name) || !dictionary(row?.costs) || !Array.isArray(row.effects) || row.effects.length !== MAX_TIER)
      throw new TypeError('Invalid building tier profile');
    const costs = {};
    for (let tier = 2; tier <= MAX_TIER; tier++) {
      const cost = costOf(row.costs[tier]);
      if (!cost.silver || Object.keys(cost).length < 2) throw new TypeError('Building upgrades require materials and a currency fee');
      costs[tier] = Object.freeze(cost);
    }
    const effects = row.effects.map(effect => {
      if (!dictionary(effect)) throw new TypeError('Invalid building effects');
      const next = {};
      for (const [key, value] of Object.entries(effect)) {
        const bounds = effectBounds[key];
        if (!bounds || !Number.isFinite(value) || value < bounds[0] || value > bounds[1]
          || ['craftMaxTier', 'storageCapacity', 'objectCapacity', 'queueCapacity'].includes(key) && !Number.isSafeInteger(value))
          throw new TypeError('Unbounded building effect');
        next[key] = value;
      }
      return Object.freeze(next);
    });
    profiles[name] = Object.freeze({ costs: Object.freeze(costs), effects: Object.freeze(effects) });
  }
  for (const [scope, rows] of Object.entries(raw.types)) {
    if (!id(scope) || !dictionary(rows)) throw new TypeError('Invalid building scope');
    types[scope] = Object.freeze(Object.fromEntries(Object.entries(rows).map(([typeId, profile]) => {
      if (!id(typeId) || !own(profiles, profile)) throw new TypeError('Unregistered building profile');
      return [typeId, profile];
    })));
  }
  return Object.freeze({ version: VERSION, maxTier: MAX_TIER,
    profiles: Object.freeze(profiles), types: Object.freeze(types) });
}
const DEFAULT_POLICY = normalizePolicy(require('../../data/kromka/building-tiers.json'));
function tierOf(entity = {}, { legacyTier = 1 } = {}) {
  const tier = entity.buildingTierVersion === VERSION ? entity.buildingTier : legacyTier;
  if (!Number.isInteger(tier) || tier < 1 || tier > MAX_TIER) throw new TypeError('Invalid building tier');
  if (own(entity, 'buildingTierVersion') && entity.buildingTierVersion !== VERSION)
    throw new TypeError('Unsupported saved building tier');
  return tier;
}
function normalizeBuildingState(entity = {}, { legacyTier = 1, legacyCraftMaxTier = 0 } = {}) {
  const current = entity.buildingTierVersion === VERSION;
  const result = { buildingTierVersion: VERSION, buildingTier: tierOf(entity, { legacyTier }),
    upgradeMaterials: current ? costOf(entity.upgradeMaterials || {}, { currency: false }) : {},
    upgradeFees: current ? safe(entity.upgradeFees ?? 0, 'paid fees') : 0 };
  const access = current ? entity.legacyCraftMaxTier : legacyCraftMaxTier;
  if (access !== undefined && access !== 0) {
    if (!Number.isInteger(access) || access < 1 || access > MAX_TIER) throw new TypeError('Invalid legacy building access');
    result.legacyCraftMaxTier = access;
  }
  return result;
}
function effectsFor(policy = DEFAULT_POLICY, { scope, typeId, tier, legacyCraftMaxTier = 0 }) {
  const profile = policy.profiles[policy.types[scope]?.[typeId]];
  if (!profile || !Number.isInteger(tier) || tier < 1 || tier > MAX_TIER)
    throw new TypeError('Unregistered building tier effects');
  const result = { ...profile.effects[tier - 1] };
  if (result.craftMaxTier && legacyCraftMaxTier === MAX_TIER) result.craftMaxTier = MAX_TIER;
  return result;
}
function failure(reason) { return { ok: false, reason, error: `Building upgrade: ${reason}` }; }
function previewUpgrade(entity = {}, { policy = DEFAULT_POLICY, scope, typeId, expectedFromTier } = {}) {
  try {
    const state = normalizeBuildingState(entity), fromTier = state.buildingTier;
    if (expectedFromTier !== undefined && expectedFromTier !== fromTier) return failure('stale-tier');
    const profile = policy.profiles[policy.types[scope]?.[typeId]];
    if (!profile) return failure('unregistered-type');
    if (fromTier >= MAX_TIER) return failure('maximum-tier');
    const toTier = fromTier + 1;
    return { ok: true, version: VERSION, entityId: String(entity.id || ''), scope, typeId, fromTier, toTier,
      cost: { ...profile.costs[toTier] }, effects: effectsFor(policy, { scope, typeId, tier: toTier,
        legacyCraftMaxTier: state.legacyCraftMaxTier }) };
  } catch (_) { return failure('invalid-state'); }
}
function sameCost(a, b) {
  const left = Object.entries(costOf(a)).sort(), right = Object.entries(costOf(b)).sort();
  return JSON.stringify(left) === JSON.stringify(right);
}
function applyUpgrade(entity, quote, { policy = DEFAULT_POLICY, scope, typeId, paidCost } = {}) {
  try {
    if (!quote?.ok || quote.version !== VERSION || quote.scope !== scope || quote.typeId !== typeId
      || quote.entityId !== String(entity.id || '')) return failure('invalid-quote');
    const fresh = previewUpgrade(entity, { policy, scope, typeId, expectedFromTier: quote.fromTier });
    if (!fresh.ok) return fresh;
    if (fresh.toTier !== quote.toTier || !sameCost(fresh.cost, quote.cost)) return failure('stale-cost');
    if (!sameCost(fresh.cost, paidCost)) return failure('payment-unconfirmed');
    const state = normalizeBuildingState(entity);
    const next = { ...entity, ...state, buildingTier: fresh.toTier,
      upgradeMaterials: mergeMaterials(state.upgradeMaterials, fresh.cost),
      upgradeFees: sum(state.upgradeFees, fresh.cost.silver) };
    return { ...fresh, next, materials: costOf(fresh.cost, { currency: false }), fee: fresh.cost.silver };
  } catch (_) { return failure('invalid-state'); }
}

module.exports = { VERSION, MAX_TIER, DEFAULT_POLICY, normalizePolicy, costOf, mergeMaterials,
  tierOf, normalizeBuildingState, effectsFor, previewUpgrade, applyUpgrade };
