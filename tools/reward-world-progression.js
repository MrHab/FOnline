'use strict';

// A pure progression adapter for completed native work. The caller's action receipt
// and transaction must commit this packet once, together with the actual work;
// preparing or retrying a packet never mutates an owner or grants access.
const native = require('../src/server/kromka-tiers');
const own = (object, key) => Object.hasOwn(object || {}, key);
const dictionary = value => value && typeof value === 'object' && !Array.isArray(value);
function whole(value, label, minimum = 0) {
  if (!Number.isSafeInteger(value) || value < minimum) throw new TypeError(`Invalid progression ${label}`);
  return value;
}
function add(a, b) { return whole(whole(a, 'sum') + whole(b, 'sum'), 'sum'); }
function multiplier(value, label) {
  if (!Number.isFinite(value) || value < 1 || value > Number.MAX_SAFE_INTEGER)
    throw new TypeError(`Invalid progression ${label}`);
  return value;
}
function xpCopy(value = {}) {
  if (!dictionary(value)) throw new TypeError('Invalid profession XP map');
  const result = {};
  for (const [id, xp] of Object.entries(value)) result[id] = whole(xp, 'saved XP');
  return result;
}
function index(rows, key, label) {
  if (!Array.isArray(rows)) throw new TypeError(`Invalid progression ${label} catalog`);
  const result = new Map();
  for (const row of rows) {
    if (!row || typeof row[key] !== 'string' || !row[key] || result.has(row[key]))
      throw new TypeError(`Invalid progression ${label} identity`);
    result.set(row[key], row);
  }
  return result;
}

function createProgressionAdapter({ tierConfig, items, recipes, harvestXp } = {}) {
  if (!Array.isArray(tierConfig?.professions?.skills) || !Array.isArray(tierConfig?.families)
    || typeof harvestXp !== 'function') throw new TypeError('Missing native progression contracts');
  const itemById = index(items instanceof Map ? [...items.values()] : Array.isArray(items) ? items : items?.items, 'id', 'item');
  const recipeById = index(recipes instanceof Map ? [...recipes.values()] : Array.isArray(recipes) ? recipes : recipes?.recipes, 'id', 'recipe');
  const config = tierConfig;
  function gatherContext(itemId) {
    const item = itemById.get(itemId), family = config.families.find(row => row.raw.ids.includes(itemId));
    if (!item || !family?.resourceType) throw new TypeError('Unknown native main gather item');
    const tier = whole(item.tier, 'node tier', 1);
    if (tier > 5) throw new TypeError('Invalid progression node tier');
    return { item, family, tier, skill: native.professionForFamily(config, 'gather', family.id) };
  }
  function recipeContext(recipeId) {
    const recipe = recipeById.get(recipeId);
    if (!recipe) throw new TypeError('Unknown progression recipe');
    const tier = whole(recipe.tier || 1, 'recipe tier', 1);
    if (tier > 5) throw new TypeError('Invalid progression recipe tier');
    const skill = recipe.profession && config.professions.skills.find(row => row.id === recipe.profession);
    if (recipe.profession && !skill) throw new TypeError('Unknown recipe profession');
    return { recipe, tier, skill: skill || null };
  }
  function grant(xp, skill, amount, tier) {
    if (!skill) return null;
    add(xp[skill.id] || 0, amount);
    return native.grantProfessionXp(config, xp, skill.id, amount, { tier });
  }
  function gather({ professionXp = {}, itemId, actualQty, premiumGather = 1, premiumXp = 1 } = {}) {
    const nextProfessionXp = xpCopy(professionXp), context = gatherContext(itemId);
    whole(actualQty, 'completed gathered quantity', 1);
    multiplier(premiumGather, 'gather multiplier'); multiplier(premiumXp, 'XP multiplier');
    // Exact native harvestResource work basis, after native whole-quantity
    // rounding. Herb byproducts are not another main resource-work grant.
    const workUnits = whole(Math.max(1, Math.round(actualQty / premiumGather)), 'gather work', 1);
    const professionAmount = whole(native.professionXpForWork(config, context.tier, workUnits), 'profession award');
    const characterXpBase = whole(harvestXp(workUnits), 'native harvest XP');
    const characterXpAward = whole(Math.floor(characterXpBase * premiumXp), 'character award');
    const professionAward = grant(nextProfessionXp, context.skill, professionAmount, context.tier);
    return { kind: 'gather', itemId, tier: context.tier, workUnits, nextProfessionXp,
      professionAward, characterXpBase, characterXpAward };
  }
  function craft({ professionXp = {}, recipeId, requirementsByBatch } = {}) {
    const nextProfessionXp = xpCopy(professionXp), { recipe, tier, skill } = recipeContext(recipeId);
    if (!Array.isArray(requirementsByBatch) || !requirementsByBatch.length)
      throw new TypeError('Craft XP needs actual requirements for each completed batch');
    let workUnits = 0, gained = 0, professionAward = null, leveledUp = false;
    for (const requirements of requirementsByBatch) {
      if (!dictionary(requirements)) throw new TypeError('Invalid completed craft requirements');
      let tagged = 0;
      for (const [id, qty] of Object.entries(requirements)) {
        whole(qty, 'completed craft input');
        const item = itemById.get(id);
        if (!item || id !== 'silver' && (!own(recipe.inputs, id) || qty > recipe.inputs[id]))
          throw new TypeError('Unproved completed recipe input');
        if (item.materialKind) tagged = add(tagged, qty);
      }
      const units = Math.max(1, tagged);
      workUnits = add(workUnits, units);
      const amount = whole(native.professionXpForWork(config, tier, units), 'profession award');
      const award = grant(nextProfessionXp, skill, amount, tier);
      if (award) {
        gained = add(gained, award.gained); leveledUp ||= award.leveledUp;
        professionAward = { ...award, gained, leveledUp };
      }
    }
    // Native crafting grants profession XP, without a general character-XP
    // reward or a premium profession multiplier.
    return { kind: 'craft', recipeId, tier, batches: requirementsByBatch.length, workUnits,
      nextProfessionXp, professionAward, characterXpBase: 0, characterXpAward: 0 };
  }
  function access({ professionXp = {}, recipeId, itemId, stationCraftMaxTier = 0 } = {}) {
    const xp = xpCopy(professionXp);
    if (!!recipeId === !!itemId) throw new TypeError('Choose one recipe or gather access query');
    whole(stationCraftMaxTier, 'declared station tier');
    if (stationCraftMaxTier > 5) throw new TypeError('Invalid declared station tier');
    const context = recipeId ? recipeContext(recipeId) : gatherContext(itemId);
    const skill = context.skill, experience = skill ? xp[skill.id] || 0 : 0;
    const requiredLevel = itemId ? native.professionGatherLevel(config, context.tier)
      : skill ? native.tierRow(config, context.tier).level : 0;
    const level = skill ? native.professionLevel(config, experience) : 0;
    const professionAllowed = !skill || level >= requiredLevel;
    const requiredStationTier=recipeId?native.requiredStationTier(config,context.recipe):null;
    const stationAllowed = !recipeId || stationCraftMaxTier >= requiredStationTier;
    const reasons = [];
    if (!professionAllowed) reasons.push('profession-tier-locked');
    if (!stationAllowed) reasons.push(stationCraftMaxTier ? 'station-tier-locked' : 'station-access-unproved');
    return { allowed: professionAllowed && stationAllowed, professionAllowed, stationAllowed,
      professionId: skill?.id || null, level, requiredLevel,
      requiredStationTier, declaredStationTier: recipeId ? stationCraftMaxTier : null,
      reasons, scope: 'profession-and-declared-station-only' };
  }
  return Object.freeze({ gather, craft, access, summary: xp => native.publicProfessions(config, xpCopy(xp)) });
}

module.exports = { createProgressionAdapter };
