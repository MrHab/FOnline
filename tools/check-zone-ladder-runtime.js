#!/usr/bin/env node
'use strict';

// Поведенческая проверка лестницы зон экономики v3 (библия 16.5): настоящая
// воронка смерти из server.js выполняется в песочнице. Видно, что жёлтая и
// синяя зоны только изнашивают надетое, красная роняет рюкзак и изнашивает
// сильнее, а чёрная снимает всё, роняет вместе с установленными артефактами и
// уничтожает часть выпавшего без создания нового сырья.

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const {
  deathLootPolicy,
  resolveDeathLootTransaction,
  selectBagDropRows,
  splitTrashRows,
  trashScrapQty
} = require('../src/server/kromka-death-loot');
const { loadWorldEconomy, normalizeWorldEconomy, zoneDeathWear } = require('../src/server/world-economy');
const lootBags = require('../src/server/loot-bags');
const rewardMarket = require('../src/server/reward-market');

const root = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const economy = loadWorldEconomy(path.join(root, 'data', 'kromka', 'economy.json'));

function functionSource(name) {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, `server.js has no function ${name}`);
  return source.slice(start, source.indexOf('\n}', start) + 2);
}

const SLOTS = ['weapon', 'offhand', 'armor', 'helmet', 'boots', 'backpack', 'detector', 'artifactBelt', 'vehicle'];
const PRICES = { pistol: 40, leather: 30, medkit: 22, ore: 3, artifactSpring: 120, artifactBelt2: 60 };

function sandbox(trashChance, trashRolls = []) {
  const worldEconomy = normalizeWorldEconomy({
    zones: { ...economy.zones, blackDrop: { ...economy.zones.blackDrop, trashChance } }
  });
  const finalized = [];
  const savesDb = { blackMarket: rewardMarket.attachCatalog(
    rewardMarket.normalizeState({}, worldEconomy.blackMarket),
    Object.entries(PRICES).map(([id, basePrice]) => ({ id, basePrice, tier: 1, category: 'misc' }))) };
  const fixedMath = Object.create(Math);
  fixedMath.random = () => 0.5;
  let trashIndex = 0;
  const context = vm.createContext({
    Map, Set, WeakMap, WeakSet, Number, String, JSON, Object, Array, console, Math: fixedMath, crypto,
    players: new Map(), serverRewardBudgetPolicyReady: false,
    SERVER_ITEM_BASIS_FRAMES: new WeakMap(),
    savesDb, rewardMarket, SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(),
    serverBlackMarketStore: () => savesDb.blackMarket, serverMarkBlackMarketDirty: () => {},
    WORLD_ECONOMY: worldEconomy,
    zoneDeathWear,
    deathLootPolicy,
    resolveDeathLootTransaction,
    selectBagDropRows,
    splitTrashRows: (rows, chance) => splitTrashRows(rows, chance, () => trashRolls[trashIndex++] ?? .5),
    trashScrapQty,
    clamp: (value, min, max) => Math.min(max, Math.max(min, value)),
    locationPvpMode: loc => loc.pvpMode,
    serverBaseItemId: id => String(id || ''),
    sanitizeServerInventorySnapshot: rows => {
      const merged = new Map();
      for (const row of rows || []) {
        const qty = Math.floor(Number(row?.qty || 0));
        if (row?.id && qty > 0) merged.set(row.id, (merged.get(row.id) || 0) + qty);
      }
      return [...merged.entries()].map(([id, qty]) => ({ id, qty }));
    },
    serverInstalledArtifactCounts: target => new Map(
      target.equipment?.artifactBelt ? (target.artifactSlots || []).map(() => ['artifactSpring', 1]) : []
    ),
    serverItemProtectedFromPvpDrop: id => id === 'silver',
    SERVER_WEAPONS: { pistol: { id: 'pistol', ammoType: 'ammo9' }, fists: { id: 'fists' } },
    KROMKA_ARTIFACT_INDEXES: { byItem: { artifactSpring: {} } },
    KROMKA_ARTIFACT_CATALOG: {},
    SERVER_ITEM_IDS: new Set(Object.keys(PRICES)),
    SERVER_ITEM_BASE_PRICES: PRICES,
    KROMKA_ITEM_INDEXES: { basePrices: PRICES }, SERVER_REPAIRMAN_MIN_PRICE: 5, SERVER_REPAIRMAN_PRICE_PCT: .45,
    VALID_EQUIPMENT: Object.fromEntries(SLOTS.map(slot => [slot, new Set()])),
    sanitizeEquipment: (input = {}) => Object.fromEntries(SLOTS.map(slot => [
      slot, input[slot] || (slot === 'weapon' ? 'fists' : '')
    ])),
    serverEquipmentRuntimeFromRequest: () => Object.fromEntries(SLOTS.map(slot => [slot, ''])),
    serverActiveWeaponId: target => target.equipment?.weapon || 'fists',
    sanitizeArtifactLoadout: target => {
      if (!target.equipment?.artifactBelt) target.artifactSlots = [];
    },
    serverEnsureCombatState: target => target.serverCombat,
    serverEquippedWeaponRuntimeEntries: target => (
      target.equipment?.weapon && target.equipment.weapon !== 'fists'
        ? [{ slot: 'weapon', baseId: target.equipment.weapon, itemKey: target.equipmentRuntime?.weapon || '' }]
        : []
    ),
    serverPlayerItemCondition: (target, id) => (id === 'fists' ? null : Number(target.itemConditions?.[id] ?? 100)),
    serverWearPlayerItem: (target, id, amount) => {
      target.itemConditions[id] = Math.max(1, Number(target.itemConditions[id] ?? 100) - amount);
      return target.itemConditions[id];
    },
    serverValidateWeaponRuntimeRemoval: (target, entry) => {
      if (entry.id === 'artifactSpring') return { ok: true, baseId: entry.id, runtimeIds: ['rec-spring'] };
      if (entry.id !== 'pistol') return { ok: true, baseId: entry.id, runtimeIds: [] };
      const equipped = target.equipmentRuntime?.weapon || '';
      const keys = Object.keys(target.serverCombat.weapons).filter(key => key !== equipped);
      return { ok: true, baseId: 'pistol', runtimeIds: keys.slice(0, entry.qty) };
    },
    serverCaptureWeaponRuntimeRecords: (target, entry, validation) => validation.runtimeIds.map(key => ({
      id: key,
      baseId: entry.id,
      condition: target.serverCombat.weapons[key]?.condition ?? 100
    })),
    serverFinalizeWeaponRuntimeRemoval: (target, row, validation) => {
      finalized.push(...validation.runtimeIds);
      for (const key of validation.runtimeIds) delete target.serverCombat.weapons[key];
    },
    roomWorldExtent: () => 100,
    isRoomWalkableWorld: () => true,
    makeServerEntityId: prefix => `${prefix}-${Math.floor(Math.random() * 1e9)}-${finalized.length}`,
    publicGroundItem: item => ({ ...item }),
    // Выпавшее — один рюкзак: сама раскладка контейнера по комнате здесь не нужна.
    lootBags,
    worldToTile: () => ({ tx: 0, tz: 0 }),
    roomTileDims: () => ({ w: 80, h: 80 }),
    serverPlaceLootBag: (room, bag) => { room.lootBags.set(bag.id, bag); return bag; },
    refreshRoomWorldState: () => {},
    io: { to: () => ({ emit: () => {} }) },
    serverSyncRoomGroundDrops: () => {},
    persistActivePlayerState: () => {}
  });
  for (const name of [
    'serverInventoryQty', 'serverReplacePlayerInventory', 'serverWithItemBasis', 'serverItemBasisActive', 'serverRecordItemFlow',
    'serverRecordRewardTelemetry', 'serverPlayerUseTelemetryId', 'serverRewardWearTelemetry', 'serverRepairmanPrice',
    'serverDropPvpInventory', 'serverStripEquipmentForDeath', 'serverApplyDeathWear', 'serverDropPvpLootForMode'
  ]) vm.runInContext(functionSource(name), context);
  return { context, finalized, savesDb };
}

function victim() {
  return {
    id: 'victim',
    characterId: 'char-victim',
    diedAt: 1700000000000,
    x: 0,
    z: 0,
    equipment: { weapon: 'pistol', armor: 'leather', artifactBelt: 'artifactBelt2' },
    equipmentRuntime: { weapon: 'ui_pistol_a_1' },
    equipmentRevision: 4,
    serverCombat: { weapons: { ui_pistol_a_1: { weaponId: 'pistol', condition: 90, loaded: 5 } } },
    itemConditions: { leather: 100 },
    inventory: [{ id: 'medkit', qty: 2 }, { id: 'silver', qty: 50 }, { id: 'artifactSpring', qty: 1 }],
    artifactSlots: ['rec-spring']
  };
}

function die(mode, trashChance = economy.zones.blackDrop.trashChance, trashRolls = []) {
  const { context, finalized, savesDb } = sandbox(trashChance, trashRolls);
  const target = victim();
  const room = { id: 'room', locationId: 'loc', groundItems: new Map(), lootBags: new Map() };
  const priorBook = savesDb.blackMarket, priorFlow = JSON.stringify(priorBook.itemFlows);
  const drops = context.serverDropPvpLootForMode(room, target, null, { pvpMode: mode }, target.diedAt);
  const acceptedFlow = JSON.stringify(savesDb.blackMarket.itemFlows);
  const replay = context.serverDropPvpLootForMode(room, target, null, { pvpMode: mode }, target.diedAt);
  assert.equal(JSON.stringify(savesDb.blackMarket.itemFlows), acceptedFlow, 'Replayed death repeated physical destruction');
  assert.equal(JSON.stringify(priorBook.itemFlows), priorFlow, 'Death flow mutated the previously accepted COW book');
  const bags = [...room.lootBags.values()];
  // Строки рюкзака в виде «предмет — количество — его экземпляры».
  const ground = bags.flatMap(bag => bag.loot.map(row => ({
    itemId: row.id, qty: row.qty, itemRuntimeRecords: bag.itemRuntimeRecords[row.id] || []
  })));
  return { target, drops, replay, finalized, bags, ground, loose: [...room.groundItems.values()], itemFlows: savesDb.blackMarket.itemFlows };
}

const byItem = rows => Object.fromEntries(rows.map(row => [row.itemId, row.qty]));
// Значения из песочницы живут в другом realm: сравниваем их как обычные данные.
const plain = value => JSON.parse(JSON.stringify(value));

// --- мирная зона: ничего не выпадает и ничего не изнашивается ------------------------
{
  const world = die('peaceful');
  assert.deepEqual(plain(world.drops), []);
  assert.equal(world.target.itemConditions.leather, 100);
  assert.equal(world.target.serverCombat.weapons.ui_pistol_a_1.condition, 90);
}

// --- синяя и жёлтая: вещи целы, надетое изнашивается на 5% ---------------------------
for (const mode of ['pve', 'pvp']) {
  const world = die(mode);
  assert.deepEqual(plain(world.drops), [], `${mode}: nothing drops`);
  assert.equal(world.target.equipment.weapon, 'pistol', `${mode}: the weapon stays in the hand`);
  assert.equal(world.target.itemConditions.leather, 95, `${mode}: worn armour loses 5%`);
  assert.equal(world.target.serverCombat.weapons.ui_pistol_a_1.condition, 85, `${mode}: the weapon instance loses 5%`);
}

// --- красная: выпадает рюкзак, экипировка цела и теряет 20% -------------------------
{
  const world = die('pvpFullDrop');
  assert.equal(world.bags.length, 1, 'the red zone drops one backpack');
  assert.equal(world.bags[0].kind, 'backpack');
  assert.equal(world.loose.length, 0, 'nothing is scattered on the ground');
  assert.deepEqual(byItem(world.ground), { medkit: 2 }, 'the red zone drops the bag, the installed artifact stays');
  assert.deepEqual(plain(world.drops).map(row => [row.bagId, row.itemId, row.qty]), [[world.bags[0].id, 'medkit', 2]],
    'the respawn screen counts the positions left in the backpack');
  assert.deepEqual(plain(world.target.inventory), [{ id: 'silver', qty: 50 }, { id: 'artifactSpring', qty: 1 }]);
  assert.equal(world.target.equipment.armor, 'leather', 'worn armour stays in the red zone');
  assert.equal(world.target.itemConditions.leather, 80, 'the red zone wears the equipment by 20%');
  assert.equal(world.target.serverCombat.weapons.ui_pistol_a_1.condition, 70);
  assert.deepEqual(plain(world.replay), plain(world.drops), 'a replayed death reuses the transaction');
  assert.equal(world.target.itemConditions.leather, 80, 'a replayed death does not wear twice');
  assert.deepEqual(Object.keys(world.itemFlows.byItem), [], 'Red-zone inventory transfer recorded item destruction');
}

// --- чёрная без уничтожения: выпадает всё, экипировка снята, износ в записи ----------
{
  const world = die('pvpBlack', 0);
  assert.equal(world.bags.length, 1, 'the black zone drops one backpack too');
  assert.deepEqual(byItem(world.ground), { medkit: 2, artifactSpring: 1, pistol: 1, leather: 1, artifactBelt2: 1 },
    'the black zone drops the bag, the equipment and the installed artifact');
  assert.deepEqual(plain(world.target.inventory), [{ id: 'silver', qty: 50 }], 'only the marks stay');
  assert.equal(world.target.equipment.weapon, 'fists');
  assert.equal(world.target.equipment.armor, '');
  assert.equal(world.target.equipment.artifactBelt, '');
  assert.deepEqual(plain(world.target.artifactSlots), [], 'without a belt nothing stays installed');
  assert.equal(world.target.equipmentRevision, 5, 'clients see the equipment change');
  assert.deepEqual(plain(world.finalized).sort(), ['rec-spring', 'ui_pistol_a_1'], 'dropped instances leave the victim');
  const pistol = world.ground.find(row => row.itemId === 'pistol');
  assert.equal(pistol.itemRuntimeRecords.length, 1, 'the dropped pistol keeps its instance');
  assert.equal(pistol.itemRuntimeRecords[0].condition, 60, 'a dropped weapon is battered by 20..40%');
  assert.equal(world.ground.some(row => row.itemId === 'ore'), false, 'without a trash roll there is no new material');
  assert.deepEqual(Object.keys(world.itemFlows.byItem), [], 'Surviving bag records were destroyed in accounting');
}

// --- чёрная с уничтожением: новые материалы и пустой loot-bag не создаются ----------
{
  const world = die('pvpBlack', 1);
  assert.equal(economy.zones.blackDrop.trashValueShare, 0);
  assert.deepEqual(byItem(world.ground), {}, 'destroyed PvP gear manufactured materials');
  assert.equal(world.bags.length, 0, 'fully destroyed cargo created an empty loot-bag');
  assert.deepEqual(plain(world.target.inventory), [{ id: 'silver', qty: 50 }]);
  assert(world.finalized.includes('ui_pistol_a_1'), 'a destroyed weapon instance is removed too');
  assert.equal(world.ground.some(row => row.itemId === 'ore'), false, 'destruction created unearned ore');
  assert.deepEqual(Object.fromEntries(Object.entries(world.itemFlows.byItem).map(([id, row]) => [id, row.destroyed])),
    { medkit: 2, artifactSpring: 1, pistol: 1, leather: 1, artifactBelt2: 1 },
    'Actual removed items were not recorded exactly once before the empty-bag return');
  for (const row of Object.values(world.itemFlows.byItem)) for (const leg of ['world', 'crafted', 'recycled', 'consumed', 'systemConsumed'])
    assert.equal(row[leg], 0, `PvP destruction recorded the wrong physical flow: ${leg}`);
}

{
  const world = die('pvpBlack', .5, [.1, .9, .9, .9, .9, .9]);
  assert.deepEqual(byItem(world.ground), { medkit: 1, artifactSpring: 1, pistol: 1, leather: 1, artifactBelt2: 1 });
  assert.deepEqual(Object.keys(world.itemFlows.byItem), ['medkit'], 'Surviving weapon/artifact bag records counted as destroyed');
  assert.equal(world.itemFlows.byItem.medkit.destroyed, 1, 'Mixed trash roll counted both medkits as destroyed');
  assert.equal(world.ground.find(row => row.itemId === 'pistol').itemRuntimeRecords.length, 1);
}

console.log('Zone ladder runtime OK: blue/yellow/red wear/drop rules; black none/mixed/all destruction, real COW item ledger, no materials, no surviving-record destruction, death replay once.');
