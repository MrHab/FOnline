'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const culinary = require('../src/server/culinary');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const kromkaTiers = require('../src/server/kromka-tiers');
const { scavengerLoot } = require('../src/server/loot-perks');
const naturalCreatureRetirement = require('../src/server/natural-creature-retirement');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const catalogs = readTieredCatalogs('data');
const index = Object.fromEntries(catalogs.itemCatalog.items.map(item => [item.id, item]));
const mutantIndex = Object.fromEntries(JSON.parse(fs.readFileSync('data/mutants.json')).types.map(type => [type.id, type]));
const source = fs.readFileSync('server.js', 'utf8');
const functionSource = name => {
  const start = source.indexOf(`function ${name}(`);
  assert.ok(start >= 0, name);
  return source.slice(start, source.indexOf('\n}', start) + 2);
};
const recordedFlows = [];
const context = vm.createContext({ Map, culinary, scavengerLoot, naturalCreatureRetirement, npcItemProvenance,
  crypto: require('node:crypto'), WASTELAND_SIM: {}, KROMKA_CULINARY_CATALOG: catalogs.culinaryConfig,
  ECONOMY_RULES: { naturalCreatureTrophies: true, randomLootTables: false },
  KROMKA_MUTANT_BY_ID: mutantIndex, KROMKA_ITEM_INDEXES: { byId: index }, SERVER_ENEMY_LOOT_TABLES: {},
  WORLD_ECONOMY: { lootPerks: { scavengerTrophyChance: 1, trophyItemId: 'trophy' } },
  serverNaturalCreatureKind: () => 'mutant', serverRoomTier: room => room.tier,
  addLootStack: (rows, id, qty) => { assert.ok(index[id], `unknown loot ${id}`); rows.push({ id, qty }); },
  stripServerCreatureInventoryRows: rows => rows, sanitizeServerInventorySnapshot: rows => rows,
  serverNpcIsNaturalCreature: () => true, serverHasTrait: () => true,
  serverEnemyModelKeyForIdentity: enemy => enemy.creatureTypeId,
  serverRecordItemFlow: legs => { recordedFlows.push(legs); return true; },
  serverPrepareNpcCorpseLoot: enemy => { enemy.loot = enemy.inventory; },
  remnantShareMultiplier: () => 1, serverTalentLevel: () => 0
});
for (const name of ['rollServerNaturalCreatureLoot', 'serverNaturalCreatureEquipment',
  'normalizeServerNaturalCreatureState', 'serverStageNpcItemTransition', 'applyEnemyProgressionLoot'])
  vm.runInContext(functionSource(name), context);
const seen = new Set();
for (const species of catalogs.culinaryConfig.species) for (let tier = 1; tier <= 5; tier++) {
  const room = { tier, rng: () => 0 }, type = { creatureTypeId: species.id };
  const rows = context.rollServerNaturalCreatureLoot(room, type, type);
  const trophy = rows.find(row => index[row.id]?.culinaryRole === 'trophy');
  assert.ok(trophy, `${species.id} T${tier} has no edible trophy`);
  assert.equal(index[trophy.id].tier, kromkaTiers.enemyTier(catalogs.config, species.id, tier));
  assert.equal(index[trophy.id].culinarySpecies, species.id);
  assert.ok(trophy.qty > 0);
  seen.add(trophy.id);
  const enemy = { creatureTypeId: species.id, inventory: rows, generatedNaturalLoot: rows.map(row => ({ ...row })) };
  const before = trophy.qty;
  const flowCount = recordedFlows.length;
  assert.equal(context.applyEnemyProgressionLoot(room, enemy, {}), true);
  assert.equal(enemy.loot.find(row => row.id === trophy.id).qty, before + 1, 'scavenger perk lost its effect on new trophies');
  assert.equal(enemy.generatedNaturalLoot.find(row => row.id === trophy.id).qty, before + 1, 'perk bonus missed economic production');
  assert.deepEqual(recordedFlows.at(-1).world, [{ id: trophy.id, qty: 1 }], 'perk bonus missed the world ledger');
  assert.equal(context.applyEnemyProgressionLoot(room, enemy, {}), false, 'corpse revisit added another trophy');
  assert.equal(recordedFlows.length, flowCount + 1, 'corpse revisit recorded another item flow');
}
assert.equal(seen.size, catalogs.culinaryConfig.species.reduce((n, row) => n + row.tiers.length, 0));
assert(!index.trophy_ratT2 && !index.trophy_ratT5, 'Rat meat must only be T1');
context.serverNpcIsNaturalCreature = () => true;
vm.runInContext(functionSource('serverEnemyTierSpecies'), context);
assert.equal(context.serverEnemyTierSpecies({ creatureTypeId: 'rat', hostileByDefault: false }, {}), 'rat',
  'Peaceful rats bypassed their authored tier limit');
context.KROMKA_TIER_CONFIG = catalogs.config;
context.kromkaTiers = kromkaTiers;
context.gathering = require('../src/server/gathering');
context.worldToTile = () => ({ tx: 2, tz: 3 });
context.roomTileDims = () => ({ w: 32, d: 32 });
context.emitResourceUpdate = () => {};
vm.runInContext(functionSource('serverSpawnCarcass'), context);
for (const id of ['lantern', 'gari', 'listener', 'rykhlyak', 'fold']) for (let tier = 1; tier <= 5; tier++) {
  const actual = kromkaTiers.enemyTier(catalogs.config, id, tier);
  const carcass = context.serverSpawnCarcass({ tier, rng: () => 0, resources: new Map() },
    { id: `${id}${tier}`, creatureTypeId: id, x: 1, z: 2, tier: actual }, Date.now());
  assert.equal(carcass.tier, actual, `${id} hide tier bypassed species bounds`);
}
for (const id of ['burned', 'fold']) {
  const rows = context.rollServerNaturalCreatureLoot({ tier: 5 }, { creatureTypeId: id }, { creatureTypeId: id });
  assert.ok(!rows.some(row => index[row.id]?.culinaryRole === 'trophy'), 'humanoid dropped culinary meat');
}
context.calculateArtifactEffects = () => ({ speedPct: 0, apRegenPct: 0, carryKg: 0,
  resistances: {}, flags: {} });
context.KROMKA_ARTIFACT_CATALOG = {};
context.serverCachedResidentBonuses = () => ({});
context.clamp = (value, min, max) => Math.min(max, Math.max(min, value));
context.sanitizeSpecial = () => ({ str: 5, per: 5, end: 5 });
const specialKeys = ['str', 'per', 'end', 'cha', 'int', 'agi', 'luck'];
context.serverSpecialStatSnapshot = require('../src/server/special-stat-snapshot')
  .createSpecialStatSnapshot(specialKeys, context.sanitizeSpecial);
context.SERVER_SPECIAL_TALENTS = Object.fromEntries(specialKeys.map(key =>
  [key, 'special' + key[0].toUpperCase() + key.slice(1)]));
context.SERVER_SPECIAL_MIN = 1;
context.SERVER_SPECIAL_EFFECTIVE_MAX = 15;
context.SERVER_ARMOR_ITEMS = {};
context.DAMAGE_TYPES = require('../src/server/kromka-combat-contract').KROMKA_DAMAGE_TYPES;
for (const name of ['serverStatValue', 'serverArtifactEffects', 'serverArmorProfile'])
  vm.runInContext(functionSource(name), context);
const now = Date.now(), fighter = { hp: 50, maxHp: 100, equipment: {} };
const baseline = context.serverArmorProfile(fighter, 'ballistic').resistance;
culinary.consumeMeal(catalogs.culinaryConfig, fighter, 'meal_gari', { now, maxHp: 100 });
assert.equal(context.serverArmorProfile(fighter, 'ballistic').resistance, baseline + .02,
  'kinetic food resistance did not reach the actual ballistic damage channel');
assert.equal(context.serverArmorProfile(fighter, 'physical').resistance, baseline + .02,
  'mutant melee physical damage alias lost the food protection');
assert.equal(context.serverArmorProfile(fighter, 'toxic').resistance, baseline,
  'kinetic food incorrectly protected from another damage type');
fighter.foodBuff = null;
culinary.consumeMeal(catalogs.culinaryConfig, fighter, 'meal_listenerT5', { now, maxHp: 100 });
assert.equal(context.serverStatValue(fighter, 'per'), 7, 'food perception did not reach server aiming stats');
assert.equal(context.serverStatValue(fighter, 'str'), 5, 'perception food changed another stat');
context.emitAuthoritativePlayerState = (player, options) => { assert.equal(player.foodBuff, null); assert.equal(options.reason, 'foodExpired'); };
context.io = { sockets: { sockets: new Map() } };
vm.runInContext(functionSource('updateServerArtifactRegeneration'), context);
context.updateServerArtifactRegeneration(fighter, fighter.foodBuff.expiresAt);
assert.equal(fighter.foodBuff, null, 'expiry did not reconcile server/client bonus state');
console.log(`Culinary loot OK: actual server species/tier loot, ${seen.size} valid trophic SKUs, peaceful rat T1, no humanoid meat, scavenger bonus counted once.`);
