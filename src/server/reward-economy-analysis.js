'use strict';

const tiers = require('./kromka-tiers');
const plots = require('./crafting-plots');
const rewards = require('./reward-market');
const finite = (value, fallback = 0) => Number.isFinite(Number(value)) ? Number(value) : fallback;

// Opportunity cost includes gathered inputs: self-gathering does not make them
// free. Focus uses the same expected return rate and station fee as the server.
function craftCost(recipe, items, plotConfig, options = {}) {
  const priceOf = id => finite(items.get(id)?.basePrice);
  const entries = Object.entries(recipe.inputs || {});
  if (entries.some(([id]) => !items.has(id))) return { available: false, reason: 'unresolved-input' };
  const returnRate = plots.plotReturnRate(plotConfig, options.locationId || '', recipe.station, !!options.focus);
  const materials = entries.reduce((sum, [id, qty]) => sum + priceOf(id) * qty, 0) * (1 - returnRate);
  const quantity = Math.max(1, finite(recipe.output?.qty, 1));
  const fee = plots.plotCraftFee(options.plot || null, plotConfig, options.characterId || '',
    priceOf(recipe.output.id) * quantity, recipe.silverFee).fee;
  return { available: true, returnRate, materials, fee, quantity,
    unitCost: (materials + fee) / quantity, workSeconds: recipe.workSeconds };
}

// This is an economic stress estimate, not a combat simulator: accuracy,
// healing, repairs and mortality are explicit authored assumptions. Equipment
// rewards and unsold trophies are excluded from guaranteed route revenue.
function huntingRoute(config, tierConfig, items, enemy, weapon, input = {}) {
  const tier = Math.max(1, Math.min(5, Math.floor(finite(input.tier, 1))));
  const mode = input.mode || 'pve', premium = !!input.premium;
  const kills = Math.max(1, Math.floor(finite(input.kills, 30)));
  const species = enemy.creatureTypeId || 'raider';
  const scale = tiers.enemyTierScale(tierConfig, species, tier);
  // The spawn path rounds tier-scaled XP before settling the activity.
  const baseXp = Math.max(0, Math.round(finite(enemy.xp) * scale.xp));
  const baseTier = items.get(weapon.id)?.tier || 1;
  // Existing stress scenarios equip the target tier. An action simulator can
  // instead declare the actual owned weapon tier when fighting weaker foes.
  const weaponTier = Math.max(1, Math.min(5, Math.floor(finite(input.weaponTier, tier))));
  const scaledWeapon = tiers.scaleWeaponForTier(weapon, tierConfig, baseTier, weaponTier, weapon.id);
  const resistance = Math.max(-.9, Math.min(.95, finite(enemy.resistances?.[weapon.damageType])));
  const damage = Math.max(1, (scaledWeapon.dmg[0] + scaledWeapon.dmg[1]) / 2 * (1 - resistance));
  const hits = Math.ceil(enemy.hp * scale.hp / damage);
  const shots = Math.ceil(hits / Math.max(.05, Math.min(1, finite(input.hitRate, .75))));
  const priceOf = id => Math.ceil(finite(items.get(id)?.basePrice) * config.caravanSell[mode]);
  const ammo = weapon.ammoType ? shots * kills * priceOf(weapon.ammoType) : 0;
  const healing = Math.max(0, finite(input.medkits, 1)) * priceOf('medkit');
  const repair = Math.max(0, finite(input.repairKits, 1)) * priceOf('repairKit');
  const gearValue = (input.gearIds || []).reduce((sum, id) => {
    const item = items.get(id);
    const variant = tiers.tierVariantId(item?.tierGroup || id, tier, item?.tier || 1);
    return sum + finite(items.get(variant)?.basePrice);
  }, 0);
  const deathShare = mode === 'pvpBlack' ? 1 : mode === 'pvpFullDrop' ? .2 : .05;
  const expectedLoss = gearValue * deathShare * Math.max(0, Math.min(1, finite(input.deathProbability)));
  const kind = enemy.classification === 'human' || species === 'raider' ? 'enemy' : 'mutant';
  const baseMarks = rewards.baseActivityMarks(config, { kind, creatureTypeId: species });
  const simulation = rewards.normalizeState({ treasury: 0 }, config, 1000);
  let cash = 0, xp = 0;
  for (let i = 0; i < kills; i++) {
    const result = rewards.awardActivity(simulation, config, { eventId: `estimate_${i}`, tier, mode,
      baseMarks, baseXp, allowGear: false,
      participants: [{ id: 'hunter', contribution: 1, marksMultiplier: premium ? 1.5 : 1,
        xpMultiplier: premium ? 1.5 : 1 }] });
    cash += result.awards[0].marks; xp += result.awards[0].xp;
  }
  return { species, tier, weaponTier, mode, premium, kills, shotsPerKill: shots, baseMarks, baseXp, cash, xp,
    funding: simulation.metrics.funded, costs: { ammo, healing, repair, expectedLoss },
    net: cash - ammo - healing - repair - expectedLoss,
    assumptions: { hitRate: input.hitRate, medkits: input.medkits, repairKits: input.repairKits,
      deathProbability: input.deathProbability, excludesEquipmentRewards: true } };
}

module.exports = { craftCost, huntingRoute };
