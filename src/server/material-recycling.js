'use strict';

const { plotReturnRate } = require('./crafting-plots');
const { previewClanCraftBenefit } = require('./kromka-clan-benefits');
const buildingTiers = require('./building-tiers');

const SHARE = .25;
const isObject = value => value && typeof value === 'object' && !Array.isArray(value);
function finite(value, label, maximum = Number.MAX_SAFE_INTEGER) {
  if (!Number.isFinite(value) || value < 0 || value > maximum)
    throw new TypeError(`Invalid recycling ${label}`);
  return value;
}
function whole(value, label) {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid recycling ${label}`);
  return value;
}
function physicalRows(rows) {
  if (!Array.isArray(rows)) throw new TypeError('Invalid recycling outputs');
  const totals = new Map();
  for (const row of rows) {
    if (!isObject(row) || typeof row.id !== 'string' || !row.id)
      throw new TypeError('Invalid recycling output ID');
    const qty = whole(row.qty, 'output quantity');
    // A salvage operation may recover materials, never mint currency.
    if (!qty || row.id === 'silver') continue;
    totals.set(row.id, whole((totals.get(row.id) || 0) + qty, 'output total'));
  }
  return [...totals].map(([id, qty]) => ({ id, qty }));
}

/**
 * Cached lower bound on consumed primary material value, across every recipe
 * path. Fees and cash inputs are deliberately absent. This is not provenance or
 * a refund entitlement: even a warehouse item uses its cheapest manufacturing
 * path. Missing paths and cycles cannot authorize recovered material.
 */
function createMaterialRecycling({ items = [], recipes = [], maxReturnRate = 0,
  maxOutputQty = recipe => recipe.output.qty, minInputs = recipe => recipe.inputs,
  primaryIds = null } = {}) {
  const itemRows = Array.isArray(items) ? items : items.items;
  const recipeRows = Array.isArray(recipes) ? recipes : recipes.recipes;
  if (!Array.isArray(itemRows) || !Array.isArray(recipeRows)
    || typeof maxOutputQty !== 'function' || typeof minInputs !== 'function')
    throw new TypeError('Invalid recycling catalog');
  finite(maxReturnRate, 'return rate', 1);
  const itemById = new Map(), byOutput = new Map(), cache = new Map();
  for (const item of itemRows) {
    if (!item?.id || itemById.has(item.id)) throw new TypeError('Invalid recycling item ID');
    whole(item.basePrice, 'item price');
    itemById.set(item.id, item);
  }
  for (const recipe of recipeRows) {
    if (!recipe?.id || !recipe.output?.id || !isObject(recipe.inputs))
      throw new TypeError('Invalid recycling recipe');
    const rows = byOutput.get(recipe.output.id) || [];
    rows.push(recipe); byOutput.set(recipe.output.id, rows);
  }
  const explicitPrimary = primaryIds === null ? null : new Set(primaryIds);
  const unknown = reason => Object.freeze({ value: 0, complete: false, reason });
  function basis(itemId, visiting = new Set()) {
    if (cache.has(itemId)) return cache.get(itemId);
    if (visiting.has(itemId)) return unknown('recipe-cycle');
    const item = itemById.get(itemId);
    if (!item) return unknown('unknown-item');
    const paths = byOutput.get(itemId) || [];
    if (!paths.length) {
      const primary = explicitPrimary ? explicitPrimary.has(itemId)
        : ['raw', 'trophy'].includes(item.materialKind);
      const result = primary ? Object.freeze({ value: item.basePrice, complete: true, reason: 'primary' })
        : unknown('unproved-primary');
      cache.set(itemId, result); return result;
    }
    visiting.add(itemId);
    let cheapest = Infinity, reason = 'recipe';
    try {
      for (const recipe of paths) {
        const inputs = minInputs(recipe), qty = maxOutputQty(recipe);
        if (!isObject(inputs) || !Number.isSafeInteger(qty) || qty < recipe.output.qty || qty <= 0)
          throw new TypeError('Invalid recycling recipe bound');
        let consumed = 0;
        for (const [id, count] of Object.entries(inputs)) {
          whole(count, 'recipe input');
          if (!Object.hasOwn(recipe.inputs, id) || count > recipe.inputs[id])
            throw new TypeError('Invalid recycling input bound');
          if (!count || id === 'silver') continue;
          const input = basis(id, visiting);
          if (!input.complete) { reason = input.reason; cheapest = 0; break; }
          consumed = finite(consumed + finite(count * input.value, 'material value'), 'batch value');
        }
        if (reason !== 'recipe') break;
        cheapest = Math.min(cheapest, consumed * (1 - maxReturnRate) / qty);
      }
    } finally { visiting.delete(itemId); }
    const result = reason === 'recipe'
      ? Object.freeze({ value: finite(cheapest, 'primary value'), complete: true, reason }) : unknown(reason);
    cache.set(itemId, result); return result;
  }
  function quote({ itemId, outputs = [], nativeChance = 1 } = {}) {
    finite(nativeChance, 'native chance', 1);
    const rows = physicalRows(outputs), input = basis(itemId);
    let outputValue = 0, complete = input.complete, reason = input.reason;
    for (const row of rows) {
      const item = itemById.get(row.id);
      if (!item || item.category === 'currency' || item.basePrice <= 0) {
        complete = false; reason = 'unpriced-output'; break;
      }
      outputValue = finite(outputValue + finite(row.qty * item.basePrice, 'output value'), 'outputs value');
    }
    const capChance = complete && outputValue > 0 ? Math.min(1, SHARE * input.value / outputValue) : 0;
    return { chance: Math.min(nativeChance, capChance), capChance, nativeChance,
      primaryValue: input.value, outputValue, outputs: rows, complete, reason };
  }
  return Object.freeze({ quote, primaryValue: itemId => basis(itemId).value,
    basis: itemId => ({ ...basis(itemId) }), maxReturnRate, share: SHARE });
}

/** This profile is used only to ask the actual native output callback for its
 * upper bound. No premium, player inventory, clan state, or focus is mutated. */
function maximumCraftActor(progression = {}) {
  if (!Array.isArray(progression.skills?.items) || !Array.isArray(progression.perks?.items))
    throw new TypeError('Recycling requires authored character progression');
  const skillRanks = Object.fromEntries(progression.skills.items.map(row => [row.id, 100]));
  const talentRanks = Object.fromEntries(progression.perks.items.map(row => [row.id, whole(row.maxRank, 'talent rank')]));
  return { skillRanks, talentRanks, scienceNorm: 1, repairNorm: 1,
    special: { str: 10, per: 10, end: 10, cha: 10, int: 10, agi: 10, luck: 10 } };
}

/** Shared server/model adapter. Near-one persisted clan credits bound a single
 * legal batch, rather than assuming fractional bonuses round down forever.
 * Taking each input's minimum independently, plus the maximum plot return,
 * is intentionally conservative even when those maxima cannot coexist. */
function createNativeMaterialRecycling({ items, recipes, plotConfig, clanCatalog,
  buildingPolicy = buildingTiers.DEFAULT_POLICY, progression, outputQty, primaryIds = null } = {}) {
  if (!plotConfig || !Array.isArray(clanCatalog?.bases) || !Array.isArray(clanCatalog.modules)
    || typeof outputQty !== 'function') throw new TypeError('Missing native recycling bounds');
  const maximumActor = maximumCraftActor(progression);
  const modules = {}, moduleTiers = {};
  for (const row of clanCatalog.modules) {
    if (!buildingPolicy.types.clan?.[row.id]) continue;
    for (const socket of row.allowedSockets || []) {
      // Native production effects use max, so one module per compatible socket
      // suffices. The current catalog has one production workshop in the yard.
      if (modules[socket]) continue;
      modules[socket] = row.id;
      moduleTiers[socket] = { id: `recycling:${socket}`, moduleId: row.id,
        buildingTierVersion: buildingTiers.VERSION, buildingTier: buildingTiers.MAX_TIER };
    }
  }
  const boundCache = new Map();
  function bounds(recipe) {
    if (boundCache.has(recipe)) return boundCache.get(recipe);
    const baseQty = outputQty(recipe.id, maximumActor);
    if (!Number.isSafeInteger(baseQty) || baseQty < recipe.output.qty)
      throw new TypeError('Unsafe native recycling output bound');
    const minimum = { ...recipe.inputs };
    let maximum = baseQty;
    for (const profile of [{ benefit: {} }, ...clanCatalog.bases]) {
      const benefitCredits = Object.fromEntries([...Object.keys(recipe.inputs).map(id => `cost:${id}`),
        `output:${recipe.output.id}`].map(key => [key, 1 - 1e-7]));
      const preview = previewClanCraftBenefit(profile, { id: 'recycling', modules, moduleTiers, benefitCredits },
        recipe.id, recipe.inputs, { id: recipe.output.id, qty: baseQty },
        { policy: buildingPolicy, catalog: clanCatalog });
      for (const id of Object.keys(minimum)) minimum[id] = Math.min(minimum[id], preview.requirements[id] || 0);
      maximum = Math.max(maximum, preview.output.qty);
    }
    const result = Object.freeze({ inputs: Object.freeze(minimum), qty: maximum });
    boundCache.set(recipe, result); return result;
  }
  const policy = createMaterialRecycling({ items, recipes, primaryIds,
    maxReturnRate: plotReturnRate(plotConfig, '', '', true, true),
    maxOutputQty: recipe => bounds(recipe).qty, minInputs: recipe => bounds(recipe).inputs });
  return Object.freeze({ ...policy, recipeBounds: recipe => {
    const result = bounds(recipe); return { inputs: { ...result.inputs }, qty: result.qty };
  } });
}

module.exports = { SHARE, createMaterialRecycling, createNativeMaterialRecycling, maximumCraftActor };
