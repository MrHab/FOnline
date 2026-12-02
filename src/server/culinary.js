'use strict';

// Authored edible beast trophies and cooking recipes. Buff records contain only
// identity and timestamps; trusted bonuses are always derived from this catalog.
const EFFECT_LIMITS = Object.freeze({
  moveSpeedPct: 10, carryKg: 15, perception: 3, physicalResist: 0.1,
  toxicResist: 0.2, apRegenPct: 25, healthRegenPerSec: 0.1
});
const SPECIES = new Set(['rat', 'lantern', 'gari', 'dustling', 'listener', 'rykhlyak', 'mourner']);
const finite = (value, fallback, min, max) => {
  const number = Number(value);
  return Number.isFinite(number) ? Math.max(min, Math.min(max, number)) : fallback;
};
const integer = (value, fallback, min, max) => Math.floor(finite(value, fallback, min, max));
const variantId = (base, tier) => Number(tier) === 1 ? base : `${base}T${tier}`;

function normalizeCulinaryConfig(raw = {}, tierConfig) {
  const rows = Array.isArray(raw.tiers) ? raw.tiers : [];
  if (rows.length !== 5 || rows.some((row, index) => row?.tier !== index + 1)) {
    throw new Error('Culinary tiers must be authored in order T1–T5');
  }
  const tiers = rows.map(row => Object.freeze({
    tier: row.tier,
    level: integer(row.level, 0, 0, 100),
    heal: integer(row.heal, 10, 1, 40),
    durationSeconds: integer(row.durationSeconds, 300, 60, 600),
    silverFee: integer(row.silverFee, 1, 1, 1000),
    workSeconds: integer(row.workSeconds, 3, 1, 60)
  }));
  const used = new Set();
  const species = (Array.isArray(raw.species) ? raw.species : []).map(row => {
    const id = String(row?.id || '');
    if (!SPECIES.has(id) || used.has(id)) throw new Error(`Invalid culinary beast: ${id}`);
    used.add(id);
    const allowed = tierConfig?.enemies?.species?.[id]?.tiers;
    if (!Array.isArray(allowed) || !allowed.length
      || allowed.some(tier => !Number.isInteger(tier) || tier < 1 || tier > 5)) {
      throw new Error(`Culinary beast ${id} has no valid authored enemy tiers`);
    }
    const speciesTiers = Object.freeze([...new Set(allowed)].sort((a, b) => a - b));
    const effects = {};
    for (const [key, values] of Object.entries(row.effects || {})) {
      if (!(key in EFFECT_LIMITS) || !Array.isArray(values) || values.length !== 5) {
        throw new Error(`Invalid culinary effect ${id}.${key}`);
      }
      effects[key] = Object.freeze(values.map(value => finite(value, 0, 0, EFFECT_LIMITS[key])));
    }
    if (!Object.keys(effects).length) throw new Error(`Culinary meal ${id} has no effect`);
    const names = ['name', 'trophyName', 'mealName'];
    if (names.some(key => !String(row[key] || '').trim())) throw new Error(`Culinary beast ${id} lacks names`);
    return Object.freeze({
      id, tiers: speciesTiers, name: String(row.name).trim().slice(0, 64),
      trophyName: String(row.trophyName).trim().slice(0, 80),
      mealName: String(row.mealName).trim().slice(0, 80),
      trophyPrice: integer(row.trophyPrice, 10, 1, 1000),
      description: String(row.description || '').slice(0, 180), effects: Object.freeze(effects)
    });
  });
  if (used.size !== SPECIES.size) throw new Error('Culinary catalog must cover all seven beast species');
  const ingredients = Object.freeze({
    trophyQty: integer(raw.ingredients?.trophyQty, 2, 1, 10),
    herbsQty: integer(raw.ingredients?.herbsQty, 1, 1, 10),
    woodQty: integer(raw.ingredients?.woodQty, 1, 1, 10)
  });
  const herbs = Object.freeze({
    id: 'culinaryHerbs', name: String(raw.herbs?.name || 'Пряные травы').slice(0, 80),
    weight: finite(raw.herbs?.weight, 0.1, 0.01, 1),
    basePrice: integer(raw.herbs?.basePrice, 3, 1, 1000),
    gatherChance: finite(raw.herbs?.gatherChance, 0.35, 0, 1)
  });
  return Object.freeze({
    schema: 'kromka.culinary.v1', version: integer(raw.version, 1, 1, 1000),
    station: 'cooking_station', profession: 'craftCooking',
    cooldownSeconds: integer(raw.cooldownSeconds, 30, 30, 300),
    tiers: Object.freeze(tiers), species: Object.freeze(species), ingredients, herbs
  });
}

function readCulinaryConfig(dataDir) {
  const fs = require('fs');
  const path = require('path');
  const { normalizeTierConfig } = require('./kromka-tiers');
  const read = name => JSON.parse(fs.readFileSync(path.join(dataDir, 'kromka', name), 'utf8'));
  return normalizeCulinaryConfig(read('culinary.json'), normalizeTierConfig(read('tiers.json')));
}

function allowedTier(species, requested) {
  const tier = integer(requested, 1, 1, 5);
  return species.tiers.reduce((selected, value) => value <= tier ? Math.max(selected, value) : selected, 0)
    || species.tiers[0];
}

/** Compatibility migration only; retired variants are never edible or craftable. */
function canonicalItemId(config, itemId) {
  const id = String(itemId || '');
  const match = /^(trophy|meal)_(rat|lantern|gari|dustling|listener|rykhlyak|mourner)(?:T([1-5]))?$/.exec(id);
  if (!match) return id;
  const species = config.species.find(row => row.id === match[2]);
  if (!species) return id;
  return variantId(`${match[1]}_${species.id}`, allowedTier(species, Number(match[3] || 1)));
}

/** Merge inventory aliases without applying a stack limit or accepting unsafe quantities. */
function migrateItemRows(config, rows) {
  const quantities = new Map();
  for (const row of Array.isArray(rows) ? rows : []) {
    if (typeof row?.id !== 'string' || !row.id) continue;
    const qty = Number(row.qty);
    if (!Number.isSafeInteger(qty) || qty <= 0) continue;
    const id = canonicalItemId(config, row.id);
    const total = (quantities.get(id) || 0) + qty;
    if (!Number.isSafeInteger(total)) throw new RangeError(`Culinary migration quantity overflow for ${id}`);
    quantities.set(id, total);
  }
  return [...quantities].map(([id, qty]) => ({ id, qty }));
}

function mealDefinition(config, itemId) {
  const match = /^meal_(rat|lantern|gari|dustling|listener|rykhlyak|mourner)(?:T([2-5]))?$/.exec(String(itemId || ''));
  if (!match) return null;
  const species = config.species.find(row => row.id === match[1]);
  if (!species) return null;
  const tier = Number(match[2] || 1);
  if (!species.tiers.includes(tier)) return null;
  const row = config.tiers[tier - 1];
  return {
    itemId: String(itemId), species: species.id, tier,
    name: species.mealName, heal: row.heal,
    durationMs: row.durationSeconds * 1000,
    effects: Object.fromEntries(Object.entries(species.effects).map(([key, values]) => [key, values[tier - 1]]))
  };
}

function trophyLoot(config, speciesId, tier = 1, qty = 1) {
  const species = config.species.find(row => row.id === speciesId);
  if (!species) return [];
  const amount = integer(qty, 0, 0, 50);
  if (!amount) return [];
  return [{ id: variantId(`trophy_${speciesId}`, allowedTier(species, tier)), qty: amount }];
}

function expandCulinaryCatalog(itemSource, recipeSource, tierConfig, config) {
  const items = [...(itemSource.items || [])];
  const recipes = [...(recipeSource.recipes || [])];
  const byId = new Map(items.map(row => [row.id, row]));
  const wood = tierConfig.families.find(row => row.id === 'wood');
  if (!wood) throw new Error('Cooking requires tiered wood');
  const add = item => {
    if (byId.has(item.id)) throw new Error(`Duplicate culinary item ${item.id}`);
    items.push(item); byId.set(item.id, item);
  };
  add({
    id: config.herbs.id, name: config.herbs.name, description: 'Пряные травы с диких растений. Ингредиент для кулинарии.',
    tier: 1, weight: config.herbs.weight, basePrice: config.herbs.basePrice,
    category: 'materials', stackLimit: 200, slot: '', compatibleSlots: [], conditionMode: 'none',
    acquisition: ['resource', 'trade'], materialKind: 'raw', family: 'culinary',
    visualId: 'food', culinaryRole: 'herbs'
  });
  for (const species of config.species) {
    const trophyBase = `trophy_${species.id}`;
    const mealBase = `meal_${species.id}`;
    const firstTrophyId = variantId(trophyBase, species.tiers[0]);
    const firstMealId = variantId(mealBase, species.tiers[0]);
    for (const row of config.tiers) {
      const tier = row.tier;
      if (!species.tiers.includes(tier)) continue;
      const trophyId = variantId(trophyBase, tier);
      const mealId = variantId(mealBase, tier);
      const priceRatio = tierConfig.tiers[tier - 1].price / tierConfig.tiers[0].price;
      add({
        id: trophyId, name: species.trophyName,
        description: `Пищевой трофей: ${species.name}. Ингредиент блюда «${species.mealName}» своего тира.`,
        tier, weight: 0.5, basePrice: Math.max(1, Math.round(species.trophyPrice * priceRatio)),
        category: 'misc', stackLimit: 100, slot: '', compatibleSlots: [], conditionMode: 'none',
        acquisition: ['loot', 'trade'], materialKind: 'trophy', family: 'culinary',
        tierGroup: trophyBase, variantOf: trophyId === firstTrophyId ? '' : firstTrophyId, visualId: 'trophy',
        culinaryRole: 'trophy', culinarySpecies: species.id
      });
      const inputs = {
        [trophyId]: config.ingredients.trophyQty,
        [config.herbs.id]: config.ingredients.herbsQty,
        [wood.raw.ids[tier - 1]]: config.ingredients.woodQty
      };
      const cost = Object.entries(inputs).reduce((sum, [id, qty]) => sum + Number(byId.get(id)?.basePrice || 0) * qty, row.silverFee);
      const meal = mealDefinition(config, mealId);
      add({
        id: mealId, name: meal.name, description: species.description,
        tier, weight: 0.65, basePrice: Math.ceil(cost * tierConfig.refining.priceMarkup),
        category: 'misc', stackLimit: 100, slot: '', compatibleSlots: [], conditionMode: 'none',
        acquisition: ['craft', 'trade', 'loot'], materialKind: 'cooked', family: 'culinary',
        tierGroup: mealBase, variantOf: mealId === firstMealId ? '' : firstMealId, visualId: 'food',
        culinaryRole: 'meal', culinarySpecies: species.id,
        food: { heal: meal.heal, durationSeconds: row.durationSeconds, effects: { ...meal.effects } }
      });
      recipes.push({
        id: `${mealId}cook`, name: meal.name, station: config.station, inputs,
        silverFee: row.silverFee, workSeconds: row.workSeconds, output: { id: mealId, qty: 1 },
        tier, recipeGroup: `${mealBase}cook`, profession: config.profession, level: row.level
      });
    }
  }
  return { items: { ...itemSource, items }, recipes: { ...recipeSource, recipes }, culinaryConfig: config };
}

function sanitizeFoodBuff(config, raw, now = Date.now()) {
  if (!raw || typeof raw !== 'object' || !Number.isSafeInteger(now) || now < 0) return null;
  const meal = mealDefinition(config, raw.itemId);
  const consumedAt = Number(raw.consumedAt);
  if (!meal || !Number.isSafeInteger(consumedAt) || consumedAt < 0 || consumedAt > now) return null;
  const expiresAt = consumedAt + meal.durationMs;
  // A forged expiry cannot extend or shorten the authored buff across restarts.
  if (!Number.isSafeInteger(expiresAt) || Number(raw.expiresAt) !== expiresAt || expiresAt <= now) return null;
  return { itemId: meal.itemId, consumedAt, expiresAt };
}

function foodEffects(config, player, now = Date.now()) {
  const buff = sanitizeFoodBuff(config, player?.foodBuff, now);
  return buff ? mealDefinition(config, buff.itemId).effects : {};
}

function consumeMeal(config, player, itemId, { now = Date.now(), maxHp, healingDisabled = false } = {}) {
  const meal = mealDefinition(config, itemId);
  if (!meal) return { ok: false, error: 'not_meal' };
  if (!player || !Number.isSafeInteger(now) || now < 0) return { ok: false, error: 'invalid_player' };
  const hp = Number(player.hp);
  if (!Number.isFinite(hp) || hp <= 0 || player.dead) return { ok: false, error: 'dead' };
  const previous = sanitizeFoodBuff(config, player.foodBuff, now);
  const readyAt = previous ? previous.consumedAt + config.cooldownSeconds * 1000 : 0;
  if (now < readyAt) return { ok: false, error: 'meal_cooldown', retryAt: readyAt };
  const ceiling = finite(maxHp, hp, 1, 1e9);
  const heal = healingDisabled ? 0 : Math.max(0, Math.min(meal.heal, ceiling - hp));
  player.hp = hp + heal;
  player.foodBuff = { itemId: meal.itemId, consumedAt: now, expiresAt: now + meal.durationMs };
  return { ok: true, heal, foodBuff: { ...player.foodBuff }, effects: { ...meal.effects } };
}

module.exports = {
  EFFECT_LIMITS, normalizeCulinaryConfig, readCulinaryConfig, expandCulinaryCatalog,
  canonicalItemId, migrateItemRows,
  trophyLoot, mealDefinition, sanitizeFoodBuff, foodEffects, consumeMeal
};
