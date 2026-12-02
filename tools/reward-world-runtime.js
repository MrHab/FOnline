'use strict';

// Read-only production formula adapter. It never starts server.js or imports
// the former pooled cohort model. Unsupported world logistics stay explicit.
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const tiers = require('../src/server/kromka-tiers');
const culinary = require('../src/server/culinary');
const gathering = require('../src/server/gathering');
const { harvestBonusChance } = require('../src/server/harvest-bonus');
const { rollQuantity, zoneGatherYield } = require('../src/server/world-economy');
const analysis = require('../src/server/reward-economy-analysis');
const npcInventory = require('../src/server/npc-inventory');
const npcProvenance = require('../src/server/npc-item-provenance');
const { normalizeHandEquipment } = require('../src/server/equipment-hands');
const { npcRemnantRows } = require('../src/server/world-economy');
const { remnantShareMultiplier } = require('../src/server/loot-perks');
const startingLoadout = require('../src/server/starting-loadout');
const { initialKromkaOnboarding } = require('../src/server/kromka-onboarding');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const { activeWeaponSlot, activeWeaponId } = require('../src/server/equipment-hands');
const ROOT = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
function fn(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert.ok(start >= 0 && end > start, `Missing production formula ${name}`);
  return source.slice(start, end + 2);
}
function createTutorialEndowment(catalogs, weapons) {
  const clone = value => JSON.parse(JSON.stringify(value));
  const onboarding = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/onboarding.json')));
  const modifications = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/generated/kromka/weapon-modifications.json')));
  const physicalMods = createWeaponModifications(modifications, catalogs.itemCatalog.items);
  const nativeFunctions = ['serverBaseItemId', 'serverItemStackLimit', 'sanitizeServerInventorySnapshot',
    'serverInventoryQty', 'serverInventoryAdd', 'sanitizeServerItemConditions', 'serverPlayerItemCondition',
    'serverSetPlayerItemCondition', 'sanitizeServerWeaponModifications', 'serverApplyWeaponModificationEffects',
    'serverActiveWeaponSlot', 'serverActiveWeaponId', 'serverRuntimeItemKey', 'serverWeaponDef',
    'serverEnsureCombatState', 'serverCombatWeaponStateKey', 'serverWeaponState', 'serverTakeTutorialSupplies'];
  const script = new vm.Script(nativeFunctions.map(fn).join('\n'), { filename: 'native-tutorial-endowment.vm.js' });
  return (input = {}) => {
    const previous = input.previous ? clone(input.previous) : null;
    const ownerId = String(input.ownerId || previous?.characterId || 'tutorial-owner');
    const now = input.now ?? 1;
    assert.ok(Number.isSafeInteger(now) && now > 0, 'Tutorial fixture time must be a positive safe integer');
    assert.ok(!previous || previous.characterId === ownerId, 'Tutorial replay cannot change owner');
    const opening = startingLoadout.buildTutorialStartingLoadout();
    const player = previous || { id: `tutorial-fixture:${ownerId}`, characterId: ownerId,
      inventory: opening.inventory, itemRuntime: opening.itemRuntime, equipment: opening.equipment,
      itemConditions: {}, kromkaOnboarding: initialKromkaOnboarding(onboarding, { now }) };
    if (input.traits !== undefined || !previous) player.traits = clone(input.traits || []);
    assert.ok(Array.isArray(player.traits), 'Tutorial fixture traits must be an array');
    const savesDb = { monetaryLedger: { issued: 0 }, blackMarket: { world: [] } };
    class FixtureDate extends Date { static now() { return now; } }
    const ctx = vm.createContext({ Object, String, Number, Array, Math, JSON, Date: FixtureDate,
      clamp: (n, a, b) => Math.min(b, Math.max(a, n)), savesDb,
      KROMKA_ITEM_CATALOG: catalogs.itemCatalog,
      KROMKA_CULINARY_CATALOG: catalogs.culinaryConfig, culinary,
      SERVER_ITEM_IDS: new Set(catalogs.itemCatalog.items.map(row => row.id)),
      SERVER_ITEM_STACK_LIMITS: Object.fromEntries(catalogs.itemCatalog.items.map(row => [row.id, row.stackLimit])),
      SERVER_REPAIRABLE_ITEM_IDS: new Set(catalogs.itemCatalog.items.filter(row => row.conditionMode !== 'none').map(row => row.id)),
      SERVER_WEAPONS: weapons, SERVER_PHYSICAL_WEAPON_MODS: physicalMods,
      SERVER_WEAPON_MODIFICATION_CATALOG: Object.fromEntries(modifications.modifications.map(row => [row.id, row])),
      equipmentActiveWeaponSlot: activeWeaponSlot, equipmentActiveWeaponId: activeWeaponId,
      buildTutorialSupplies: startingLoadout.buildTutorialSupplies,
      // This fixture has no account, cost-basis sidecar, disk save or sockets.
      // Only replacement and observed flow sinks are substituted; inventory,
      // condition, combat and the complete issue handler execute native code.
      serverReplacePlayerInventory: (p, rows) => { p.inventory = rows; return rows; },
      serverRecordMonetaryFlow: (_kind, flow) => { savesDb.monetaryLedger = { issued: savesDb.monetaryLedger.issued + flow.issued }; },
      serverRecordItemFlow: flow => { savesDb.blackMarket = { world: [...savesDb.blackMarket.world, ...clone(flow.world)] }; },
      publicAuthoritativePlayerState: clone,
      persistActivePlayerState: () => { throw new Error('Tutorial fixture must not persist'); },
      emitKromkaOnboardingState: () => { throw new Error('Tutorial fixture must not emit'); },
      emitAuthoritativePlayerState: () => { throw new Error('Tutorial fixture must not emit'); }
    });
    script.runInContext(ctx);
    // The native skip plan uses the same durable first-issue quantities and
    // suppresses practice recovery. Lesson completion/carry are not simulated.
    const plan = startingLoadout.planTutorialSupplies(player, onboarding,
      id => ctx.serverInventoryQty(player.inventory, id), { skip: true });
    const result = clone(ctx.serverTakeTutorialSupplies(player, null, plan.rows,
      { plan, skip: true, deferCommit: true }));
    assert.equal(result?.ok, true, 'Native tutorial fixture issue failed');
    const inventory = player.inventory.filter(row => row.id !== 'silver').map(row => {
      const records = Object.entries(player.serverCombat?.weapons || {})
        .filter(([, record]) => record.weaponId === row.id).map(([key, record]) => ({
          ...clone(record), baseId: row.id, nativeKey: key, ...(key !== row.id ? { id: key } : {})
        }));
      return { ...row, ...(Object.hasOwn(player.itemConditions || {}, row.id) ? { condition: player.itemConditions[row.id] } : {}),
        ...(records.length ? { records } : {}) };
    });
    return clone({ inventory, wallet: ctx.serverInventoryQty(player.inventory, 'silver'), issued: result.issued,
      fixtureState: player, effects: { marksIssued: savesDb.monetaryLedger.issued, world: savesDb.blackMarket.world },
      coverage: { grant: 'serverTakeTutorialSupplies full native body', plan: 'native skip plan; no practice recovery',
        serverSourceHash: crypto.createHash('sha256').update(source).digest('hex'),
        instanceIdentity: 'native base combat keys have no instance id; core opening allocator must assign owner-scoped IDs',
        carry: false, lessonProgression: false, actorInteraction: false, persistence: false, liveAccount: false } });
  };
}
function createRuntime(catalogs, economy, raw) {
  const items = new Map(catalogs.itemCatalog.items.map(row => [row.id, row]));
  const creatures = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/mutants.json'))).types;
  const recipes = new Map(catalogs.recipeCatalog.recipes.map(row => [row.output.id, row]));
  const routeCache = new Map();
  const humanSources = new Map();
  const encounters = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/encounters.json'))).encounters;
  for (const [id, encounter] of Object.entries(encounters)) for (const [index, actor] of (encounter.actors || []).entries()) {
    const creature = creatures.find(row => row.id === actor.creatureTypeId);
    if (actor.hostileToPlayer !== true || actor.service || actor.lootFromTradeStock
      || actor.creatureTypeId && creature?.classification !== 'human') continue;
    humanSources.set(`encounter:${id}:${index}`, { ...actor });
  }
  for (const file of fs.readdirSync(path.join(ROOT, 'data/locations')).filter(file => file.endsWith('.json')).sort()) {
    const location = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/locations', file)));
    for (const object of location.objects || []) {
      const entity = object.entity;
      if (entity?.kind !== 'npc' || entity.hostileToPlayer !== true || entity.service || entity.tradeProfile) continue;
      const creature = creatures.find(row => row.id === entity.creatureTypeId);
      if (entity.creatureTypeId && creature?.classification !== 'human') continue;
      humanSources.set(`location:${location.id}:${object.id}`, { ...entity,
        name: object.name || entity.name, authoredEquipment: entity.equipment });
    }
  }
  const ctx = vm.createContext({ Object, String, Number, Array, Math,
    clamp: (n, a, b) => Math.min(b, Math.max(a, n)),
    KROMKA_MUTANT_BY_ID: Object.fromEntries(creatures.map(row => [row.id, row])),
    KROMKA_MUTANT_TYPE_ORDER: creatures.map(row => row.id),
    KROMKA_ITEM_INDEXES: { byId: Object.fromEntries(items), basePrices: Object.fromEntries([...items].map(([id, row]) => [id, row.basePrice])) },
    KROMKA_ITEM_CATALOG: catalogs.itemCatalog, KROMKA_TIER_CONFIG: catalogs.config, kromkaTiers: tiers,
    KROMKA_CULINARY_CATALOG: catalogs.culinaryConfig, culinary,
    SERVER_ITEM_IDS: new Set(items.keys()),
    SERVER_CRAFT_RECIPE_OUTPUTS: Object.fromEntries([...recipes.values()].map(row => [row.id, { id: row.output.id, qty: row.output.qty }])),
    SERVER_REPAIRABLE_ITEM_IDS: new Set([...items].filter(([, row]) => row.conditionMode !== 'none').map(([id]) => id)),
    serverBaseItemId: id => id, serverItemTierGroup: id => items.get(id)?.tierGroup || id,
    serverSkillPercent: (actor, id) => 20 + 80 * (actor[`${id}Norm`] || 0),
    serverTalentRankFrom: (ranks, id) => ranks[id] || 0,
    serverSetPlayerItemCondition: (player, id, value) => { player.condition = value; },
    serverCachedResidentBonuses: actor => actor.residentBonuses || {},
    SERVER_REPAIRMAN_PRICE_PCT: +source.match(/const SERVER_REPAIRMAN_PRICE_PCT = ([\d.]+);/)[1],
    SERVER_REPAIRMAN_MIN_PRICE: +source.match(/const SERVER_REPAIRMAN_MIN_PRICE = ([\d.]+);/)[1],
    authoredApocalypseWeapons: JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/apocalypse-weapons.json'))).weapons,
    serverRoomTier: room => room.tier,
    sanitizeServerInventorySnapshot: rows => rows.map(row => ({ ...row })),
    serverNaturalCreatureText: () => '', process: { env: {} },
    WORLD_ECONOMY: economy, npcRemnantRows,
    normalizeServerHandEquipment: normalizeHandEquipment,
    roomLocation: room => room, locationPvpMode: room => room.mode || 'pve'
  });
  const weapons = source.match(/^const SERVER_WEAPONS = \{[\s\S]*?^\};/m)[0];
  vm.runInContext(weapons, ctx);
  const augment = source.indexOf('for (const row of KROMKA_APOCALYPSE_WEAPONS) {', source.indexOf(weapons));
  vm.runInContext(fn('serverExpandApocalypseWeaponRows')
    + '\nconst KROMKA_APOCALYPSE_WEAPONS = serverExpandApocalypseWeaponRows(authoredApocalypseWeapons, KROMKA_ITEM_CATALOG);\n'
    + source.slice(augment, source.indexOf('const SERVER_WEAPON_MODIFICATION_DATA', augment)), ctx);
  const armorStart = source.indexOf('const SERVER_ARMOR_ITEMS = {');
  vm.runInContext(source.slice(armorStart, source.indexOf('const SERVER_SPECIAL_KEYS', armorStart)), ctx);
  vm.runInContext(fn('serverEnemyTypeFromKromkaCreature') + '\n' + fn('serverSkillNorm') + '\n' + fn('serverTalentLevel')
    + '\n' + fn('serverRepairmanPrice') + '\n' + fn('serverCraftOutputQty') + '\n' + fn('serverHarvestXp'), ctx);
  const outputStart = source.indexOf("  if (SERVER_REPAIRABLE_ITEM_IDS.has(serverBaseItemId(crafted.output?.id || ''))) {");
  const outputEnd = source.indexOf('  // Опыт профессии', outputStart);
  const wear = source.match(/    const wear = Math.max\(0.25, 0.55[\s\S]*?;\r?\n    entry.row.condition/)[0].split(/\r?\n    entry.row.condition/)[0];
  const field = source.match(/    restored = 40 \+ Math.round\(serverSkillNorm\(player, 'repair'\) \* 40\)[\s\S]*?;\r?\n    mode = 'repairKit';/)[0];
  const resident = source.match(/^  restored = Math.round\(restored .*residentBonuses\.repairCostPct.*;$/m)[0];
  const armorLike = source.match(/  const armorLike = \['leather'[\s\S]*?\.includes\(id\);/)[0];
  vm.runInContext(`function outputCondition(id, actor) { const player={},crafted={output:{id}},outputGroup=serverItemTierGroup(id);
    ${source.slice(outputStart, outputEnd)} return player.condition ?? 100; }
    function weaponShotWear(p) { ${wear} return wear; }
    function fieldRepairRestore(player,id) { const weaponOrTool=!!SERVER_WEAPONS[id]; ${armorLike}
      let restored=0,mode=''; ${field} const residentBonuses=player.residentBonuses||{}; ${resident} return restored; }
    globalThis.weapons=SERVER_WEAPONS;`, ctx);
  vm.runInContext(source.match(/^const ECONOMY_RULES = Object.freeze\(\{[\s\S]*?^\}\);/m)[0]
    + '\nconst SERVER_ENEMY_LOOT_TABLES=' + JSON.stringify(JSON.parse(fs.readFileSync(path.join(ROOT, 'data/loot-tables.json'))).enemies) + ';\n'
    + 'const SERVER_NPC_WEAPON_ITEM_IDS=new Set(Object.keys(SERVER_WEAPONS));\n'
    + 'const SERVER_NPC_AMMO_ITEM_IDS=new Set(Object.values(SERVER_WEAPONS).map(row=>row.ammoType).filter(Boolean));\n'
    + [fn('addLootStack'), fn('rollIntRange'), fn('rollServerLootTable'), fn('serverNaturalCreatureKind'),
      fn('stripServerCreatureInventoryRows'), fn('rollServerNaturalCreatureLoot')].join('\n'), ctx);
  vm.runInContext(fn('serverCatalogItemIdsForSlot') + '\n'
    + source.slice(source.indexOf('const VALID_HAND_EQUIPMENT ='), source.indexOf('\nfunction sanitizeEquipment(')) + '\n'
    + ['serverNpcIsNaturalCreature', 'serverNaturalCreatureEquipment', 'sanitizeServerNpcEquipment',
      'serverNpcEquipmentSnapshot', 'rollServerNpcDefaultEquipment', 'serverEquipmentForTier',
      'addServerNpcEquipmentLoot', 'normalizeEnemyLootTier', 'rollEnemyStartingInventoryServer',
      'serverNpcGearKind', 'serverApplyNpcCorpseEconomy', 'serverNpcRewardSupplyItem'].map(fn).join('\n')
    + '\nfunction serverWeaponDef(id){return SERVER_WEAPONS[id];}\n'
    + 'globalThis.npcWeaponDefs=SERVER_WEAPONS;\n'
    + source.slice(source.indexOf('const SERVER_ENEMY_TYPES = ['), source.indexOf('// Вид для обычного случайного спавна:')), ctx);
  const human = (species, tier, random, options = {}) => {
    // Only authored NPC definitions are accepted. Never import a player, trader
    // wallet or persisted inventory as a freshly generated source of goods.
    const definition = options.sourceId ? humanSources.get(options.sourceId) : null;
    if (options.sourceId && !definition) throw new Error('Unknown authored hostile NPC source');
    const actualSpecies = definition?.creatureTypeId || species;
    const type = actualSpecies === 'raider' ? vm.runInContext('SERVER_ENEMY_TYPES[0]', ctx)
      : ctx.serverEnemyTypeFromKromkaCreature(actualSpecies);
    if (actualSpecies !== 'raider' && !creatures.some(row => row.id === actualSpecies && row.classification === 'human'))
      throw new Error('Not a human NPC route');
    const faction = definition?.faction || type.faction || 'raiders', role = definition?.role || '';
    // Empty faction state is an explicit lower coverage bound; authored actors
    // retain their actual equipment. Live faction production is not invented.
    const catalog = npcInventory.buildFactionSupplyCatalog({}, faction);
    const seed = String(options.seed || 'world-npc').replace(/[^a-zA-Z0-9_-]/g, '_').slice(0, 64);
    const rolled = ctx.rollServerNpcDefaultEquipment(type, { ...definition, faction, role }, random);
    const chosen = npcInventory.chooseFactionEquipment({ faction, role, seed, catalog,
      requested: definition?.equipment || {}, fallback: rolled });
    const equipment = definition?.authoredEquipment
      ? ctx.sanitizeServerNpcEquipment(definition.authoredEquipment, { weapon: 'fists' })
      : ctx.serverEquipmentForTier(ctx.sanitizeServerNpcEquipment(chosen, rolled), tier);
    const inventory = definition?.loot ? definition.loot.filter(row => items.has(row.id) || row.id === 'silver').map(row => ({ ...row }))
      : JSON.parse(JSON.stringify(ctx.rollEnemyStartingInventoryServer({ rng: random }, type)));
    ctx.addServerNpcEquipmentLoot(inventory, equipment, definition?.dropEquipment !== false);
    const personal = npcInventory.buildFactionPersonalInventory({ seed, role, faction, equipment,
      catalog, weaponDefs: ctx.npcWeaponDefs, itemIds: new Set(items.keys()) });
    for (const row of personal) {
      const old = inventory.find(entry => entry.id === row.id);
      if (old) old.qty = Math.max(old.qty, row.qty); else inventory.push({ ...row });
    }
    const corpse = JSON.parse(JSON.stringify(ctx.serverApplyNpcCorpseEconomy(inventory, { mode: options.mode || 'pve' },
      random, null, { remnantShareMultiplier: remnantShareMultiplier(economy.lootPerks, options.scroungerRank || 0) })));
    const converted = npcProvenance.conversion(inventory, corpse, ctx.serverNpcGearKind);
    const natural = inventory.filter(row => flowsNatural(items.get(row.id)));
    const supplies = corpse.filter(row => ctx.serverNpcRewardSupplyItem(row.id));
    return { species: actualSpecies, inventory: npcProvenance.rows(inventory), corpse: npcProvenance.rows(corpse),
      natural: npcProvenance.rows(natural), converted, supplies: npcProvenance.rows(supplies),
      retained: npcProvenance.rows(corpse.filter(row => !ctx.serverNpcRewardSupplyItem(row.id))),
      premiumNatural: npcProvenance.rows(natural).filter(row => !ctx.serverNpcRewardSupplyItem(row.id)),
      premiumAuthored: converted.recycled.filter(row => !ctx.serverNpcRewardSupplyItem(row.id)
        && !natural.some(input => input.id === row.id)), equipment: JSON.parse(JSON.stringify(equipment)),
      factionSupply: 'initial-empty-native-catalog; live faction economy not simulated' };
  };
  const resourceStart = source.indexOf('const SERVER_RESOURCE_DEFS = {');
  vm.runInContext('const TILE_TYPES={ORE:1,WOOD:2,OIL:3};\n'
    + source.slice(resourceStart, source.indexOf('\n};', resourceStart) + 3)
    + '\nglobalThis.resourceDefs=SERVER_RESOURCE_DEFS;', ctx);
  const respawnStart = source.indexOf('const RESOURCE_RESPAWN_MS =');
  vm.runInContext(source.slice(respawnStart, source.indexOf('\n));', respawnStart) + 4)
    + '\nglobalThis.resourceRespawnMs=RESOURCE_RESPAWN_MS;', ctx);
  const tutorialEndowment = createTutorialEndowment(catalogs, ctx.weapons);
  return {
    sourceHash: crypto.createHash('sha256').update(source).digest('hex'), creatures, resourceDefs: ctx.resourceDefs,
    human, humanSources: [...humanSources].map(([id, definition]) => ({ id, species: definition.creatureTypeId || 'raider', definition })),
    corpse: (rows, random, options = {}) => JSON.parse(JSON.stringify(ctx.serverApplyNpcCorpseEconomy(rows,
      { mode: options.mode || 'pve' }, random, null, { remnantShareMultiplier: options.remnantShareMultiplier || 1 }))),
    // spawnServerEnemy.rewardBaseXp freezes the pre-tier variant's XP. The
    // economic settlement prefers it over the separately scaled combat XP.
    rewardBaseXp: species => Number(species === 'raider' ? vm.runInContext('SERVER_ENEMY_TYPES[0].xp', ctx)
      : ctx.serverEnemyTypeFromKromkaCreature(species).xp),
    resourceRespawnMs: ctx.resourceRespawnMs, tutorialEndowment,
    harvestXp: units => ctx.serverHarvestXp(units),
    weapon: id => ctx.weapons[id],
    enemy: species => JSON.parse(JSON.stringify(species === 'raider' ? vm.runInContext('SERVER_ENEMY_TYPES[0]', ctx)
      : ctx.serverEnemyTypeFromKromkaCreature(species))),
    outputQty: (recipe, actor) => ctx.serverCraftOutputQty(recipe.id, actor),
    outputCondition: (id, actor) => ctx.outputCondition(id, actor),
    repairPrice: (id, condition, actor) => ctx.serverRepairmanPrice(id, condition, actor),
    shotWear: actor => ctx.weaponShotWear(actor), fieldRepairRestore: (actor, id) => ctx.fieldRepairRestore(actor, id),
    natural: (species, tier, random) => JSON.parse(JSON.stringify(ctx.rollServerNaturalCreatureLoot(
      { tier, rng: random }, ctx.serverEnemyTypeFromKromkaCreature(species), { creatureTypeId: species, tier }))),
    route: (species, tier, mode, weaponId = 'pistol') => {
      const key = JSON.stringify([species, tier, mode, weaponId]);
      if (!routeCache.has(key)) routeCache.set(key, analysis.huntingRoute(economy.blackMarket, catalogs.config, items,
        species === 'raider' ? vm.runInContext('SERVER_ENEMY_TYPES[0]', ctx) : ctx.serverEnemyTypeFromKromkaCreature(species), ctx.weapons[weaponId], { ...raw.rewardMarket.balanceProfile,
          tier, weaponTier: items.get(weaponId)?.tier || 1, mode, premium: false, kills: 1 }));
      return routeCache.get(key);
    },
    gather: (agent, item, tool, random, options = {}) => {
      const condition = tool?.tier >= (item.tier || 1) ? tool.condition : 100;
      const chance = harvestBonusChance({ int: 5, luck: 5, ...agent.profile,
        engineer: agent.profile?.talentRanks?.engineer || 0, recycler: agent.profile?.talentRanks?.recycler || 0 });
      const skill = catalogs.config.professions.skills.find(row => row.kind === 'gather' && row.family === item.family);
      const professionBonus = options.nativeYield && skill ? tiers.professionGatherBonus(catalogs.config,
        agent.professionXp?.[skill.id] || 0) : 0;
      let qty = 1 + (condition > 40 && random() < Math.min(.9, chance + professionBonus) ? 1 : 0);
      qty = Math.max(1, rollQuantity(qty * zoneGatherYield(economy, options.mode || agent.mode)
        * (agent.premium ? economy.accountSin.premium.gatherMultiplier : 1), random));
      const bonus = [];
      if (options.nativeYield && item.family === 'fiber' && random() < catalogs.culinaryConfig.herbs.gatherChance)
        bonus.push({ id: 'culinaryHerbs', qty: rollQuantity(agent.premium ? economy.accountSin.premium.gatherMultiplier : 1, random) });
      return { qty, bonus, cycleMs: gathering.gatherCycleMs(catalogs.config, item.tier || 1, tool?.tier || 0) };
    }
  };
}
function flowsNatural(item = {}) {
  return item.id === 'trophy' || item.category === 'materials' && item.materialKind !== 'refined' && item.materialKind !== 'cooked'
    || item.materialKind === 'trophy';
}
module.exports = { createRuntime };
