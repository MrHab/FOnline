#!/usr/bin/env node
'use strict';

// Execute the accepted production player actions, real telemetry FIFO/COW and
// real joint save journal. Equipment/progression presentation is fixture data.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const telemetry = require('../src/server/reward-budget-telemetry');
const { createRuntime } = require('./check-world-economic-mutation');
const { conditionIsBroken, zoneDeathWear } = require('../src/server/world-economy');
const { normalizeHandEquipment } = require('../src/server/equipment-hands');
const culinary = require('../src/server/culinary');
const tiers = require('../src/server/kromka-tiers');
const { beginCriticalAction, commitCriticalAction } = require('../src/server/kromka-critical-actions');
const { spendSin } = require('../src/server/account-sin');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const copy = value => JSON.parse(JSON.stringify(value));
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name); return source.slice(start, end + 2);
}
function runtime() {
  const r = createRuntime(), c = r.context, p = r.player;
  const items = tiers.readTieredCatalogs(path.join(__dirname, '../data')).itemCatalog.items;
  const weapons = { pistol: { id: 'pistol', ammoType: 'ammo9', magSize: 8, apCost: 1 }, fists: { id: 'fists' } };
  const base = id => String(id || '').startsWith('ui_pistol_') ? 'pistol' : String(id || '');
  const entries = player => (player.dual ? ['weapon', 'offhand'] : ['weapon']).map(slot => ({
    slot, itemKey: player.equipmentRuntime[slot], baseId: 'pistol', weapon: weapons.pistol, modeInfo: { id: 'single' }
  }));
  Object.assign(p, { roomId: r.room.id, locationId: 'fixture', hp: 60, maxHp: 100, ap: 99, maxAp: 99,
    weapon: 'pistol', equipment: { weapon: 'pistol', offhand: '' }, equipmentRuntime: { weapon: 'ui_pistol_one' },
    itemConditions: {}, serverCombat: { weapons: { ui_pistol_one: { weaponId: 'pistol', loaded: 0, condition: 100 } },
      spentTokens: {}, lastApAt: Date.now(), nextAttackAt: 0 } });
  Object.assign(c, { crypto, rewardBudgetTelemetry: telemetry, SERVER_REWARD_TELEMETRY_CONFIGS: new WeakMap(),
    serverRewardBudgetPolicyReady: false, SERVER_ITEM_BASIS_FRAMES: new WeakMap(),
    SERVER_REWARD_TELEMETRY_ACTORS: new Map(), SERVER_HAND_EQUIPMENT_SLOTS: ['weapon', 'offhand'],
    SERVER_WEAPONS: weapons, SERVER_ITEM_IDS: new Set(items.map(row => row.id)),
    SERVER_REPAIRABLE_ITEM_IDS: new Set(['pistol', 'metalArmor', 'helmet', 'pickaxe']),
    VALID_EQUIPMENT: { weapon: new Set(['pistol', 'fists']), offhand: new Set(['pistol', 'water', '']),
      armor: new Set(['metalArmor', '']), helmet: new Set(['helmet', '']) },
    KROMKA_ITEM_INDEXES: { byId: Object.fromEntries(items.map(row => [row.id, row])),
      basePrices: { ...Object.fromEntries(items.map(row => [row.id, row.basePrice])), pistol: 200 } },
    kromkaTiers: tiers, KROMKA_TIER_CONFIG: tiers.normalizeTierConfig(require('../data/kromka/tiers.json')),
    zoneDeathWear, normalizeServerHandEquipment: normalizeHandEquipment,
    SERVER_REPAIRMAN_MIN_PRICE: 5, SERVER_REPAIRMAN_PRICE_PCT: .45,
    SERVER_COMBAT_COOLDOWN_EPSILON_MS: 0, SERVER_COMBAT_AP_EPSILON: .0001,
    serverBaseItemId: base, serverRuntimeItemKey: id => String(id), serverActiveWeaponSlot: () => 'weapon',
    serverActiveWeaponId: player => player.weapon || 'pistol', serverWeaponDef: id => weapons[base(id)] || weapons.fists,
    serverCombatWeaponStateKey: (player, _weapon, slot = 'weapon') => player.equipmentRuntime[slot],
    serverWeaponState: (player, _weapon, _client, _now, slot = 'weapon') => player.serverCombat.weapons[player.equipmentRuntime[slot]],
    serverEquippedWeaponEntryForSlot: (player, slot) => entries(player).find(entry => entry.slot === slot),
    serverDualWieldPistolPair: player => player.dual ? { entries: entries(player) } : null,
    serverEquippedWeaponRuntimeEntries: entries,
    serverCanonicalWeaponInventoryPresentation: player => Object.fromEntries(entries(player).map(entry => [entry.itemKey, {}])),
    serverWeaponInventoryRuntimeSnapshot: () => [],
    serverCombatAck: (player, _weapon, _now, slot = 'weapon') => copy(player.serverCombat.weapons[player.equipmentRuntime[slot]]),
    serverCombatAcksForEntries: (player, selected) => selected.map(entry => copy(player.serverCombat.weapons[entry.itemKey])),
    serverAttackApCost: () => 1, serverReloadApCost: () => 1,
    serverCombatApRegenRate: () => 0, serverWeaponCooldownMs: () => 100,
    isArtifactStunned: () => false, caravanCinematicHeld: () => false,
    serverTalentLevel: () => 0, serverSkillNorm: () => 0, serverCachedResidentBonuses: () => ({}),
    serverResidentBonusesForPlayer: () => ({}), recordTutorialPracticeConsumption: () => {}, serverRecordTutorialFact: () => {},
    serverMarkBlackMarketDirty: () => {}, sanitizeCarrySnapshot: () => ({}),
    syncServerInventorySnapshot: player => copy(player.inventory), publicAuthoritativePlayerState: player => copy(player),
    serverInventoryMergeRows: (before, rows) => { const next = copy(before); for (const row of rows) {
      const existing = next.find(value => value.id === row.id); if (existing) existing.qty += row.qty; else next.push(copy(row));
    } return next; },
    serverInventoryWeightWithEquipment: () => 0, serverCarryCapacity: () => 100,
    serverPlayerMaxHp: player => player.maxHp, serverArtifactEffects: () => ({}),
    serverPrepareFixedActionAp: player => { if (player.ap < 1) return { ok: false }; player.ap--; return { ok: true, apCost: 1 }; },
    culinary, KROMKA_CULINARY_CATALOG: culinary.readCulinaryConfig(path.join(__dirname, '../data')),
    conditionIsBroken, spendSin, beginCriticalAction, commitCriticalAction
  });
  for (const name of ['serverRewardTelemetryConfig', 'serverPublishRewardTelemetry', 'serverRecordRewardTelemetry', 'serverRecordItemFlow',
    'serverItemBasisActive', 'serverWithItemBasis', 'serverReplacePlayerInventory',
    'serverEnsureCombatState', 'serverRegenPlayerAp', 'serverCombatToken', 'serverPruneSpentTokens',
    'serverPlayerUseTelemetryId', 'serverRewardWearTelemetry', 'serverOwnedItemQty', 'serverConsumeOwnedItem',
    'serverItemTier', 'sanitizeServerItemConditions', 'serverPlayerItemCondition', 'serverSetPlayerItemCondition',
    'serverWearPlayerItem', 'serverApplyDeathWear', 'sanitizeEquipment', 'serverRewardBudgetLoadedSnapshot',
    'serverPlayerOwnsBaseItem', 'performServerRepairItem', 'performServerEatMeal', 'performServerUnloadWeapon',
    'serverRepairmanPrice', 'serverRepairmanTargets', 'serverRepairmanRepair', 'serverConsumeCost', 'sanitizeInjuries',
    'serverValidateAndSpendAttack', 'serverApplyReload']) vm.runInContext(production(name), c);
  const pending = () => Object.values(r.savesDb.blackMarket.budgetTelemetry?.ownerShards || {})
    .flatMap(shard => Object.entries(shard)).find(([key]) => key === p.characterId)?.[1];
  function shot(token, at = Date.now()) {
    const plan = { ok: true, requestedMode: 'single', resolvedMode: 'single', modeInfo: { id: 'single' },
      apCost: 1, entries: entries(p) };
    return c.serverValidateAndSpendAttack(p, { attackToken: token }, weapons.pistol, { id: 'single' }, at, plan);
  }
  return { ...r, c, p, pending, shot, entries };
}
const qty = (p, id) => p.inventory.filter(row => row.id === id).reduce((sum, row) => sum + row.qty, 0);
function addInventory(p, id, amount) { const row = p.inventory.find(row => row.id === id);
  if (row) row.qty += amount; else p.inventory.push({ id, qty: amount }); }
function itemConsumed(r, id) { return r.savesDb.blackMarket.itemFlows.byItem[id]?.consumed || 0; }

function acceptedAmmoAndFifo() {
  const r = runtime(), { c, p } = r;
  try {
    const now = Date.now(); addInventory(p, 'ammo9', 4); p.serverCombat.weapons.ui_pistol_one.loaded = 2;
    // Historical fixture: two opening bag rounds, two subsequently purchased
    // using 20 proven sale proceeds; the existing magazine is unknown opening.
    c.serverRecordRewardTelemetry(p, 'recordGoods', { id: 'trophy_rat', beforeQty: 0, afterQty: 1, pveGrantedQty: 1 }, now);
    c.serverRecordRewardTelemetry(p, 'recordSale', { operationId: 'fixture-previous-sale', rows: [
      { id: 'trophy_rat', beforeQty: 1, qty: 1, paid: 30, issued: 30, transferred: 0 }] }, now);
    c.serverRecordRewardTelemetry(p, 'recordGoods', { id: 'ammo9', beforeQty: 0, afterQty: 2 }, now);
    c.serverRecordRewardTelemetry(p, 'recordCashSpend', { operationId: 'fixture-previous-buy', purpose: 'supplyPurchase', amount: 20,
      resourceRows: [{ id: 'ammo9', qty: 2, beforeQty: 2, totalCost: 20 }] }, now);
    c.serverRecordRewardTelemetry(p, 'recordGoods', { id: 'ammo9', beforeQty: 2, afterQty: 4 }, now);
    const consumed = itemConsumed(r, 'ammo9');
    assert(c.serverApplyReload(p, {}, now).ok);
    assert.equal(qty(p, 'ammo9'), 0); assert.equal(p.serverCombat.weapons.ui_pistol_one.loaded, 6);
    assert.equal(r.pending().pending.resources.ammo9, undefined, 'Reload was counted as consumption');
    assert.equal(itemConsumed(r, 'ammo9'), consumed);
    const first = r.shot('one', now + 100); assert(first.ok && !first.reused);
    const afterFirst = copy(r.savesDb.blackMarket.budgetTelemetry);
    assert(r.shot('one', now + 101).reused);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), afterFirst);
    assert.equal(itemConsumed(r, 'ammo9'), consumed + 1);
    assert.equal(r.pending().pending.incomeUsed, 0);
    for (let i = 2; i <= 4; i++) assert(r.shot(`shot_${i}`, now + i * 100).ok);
    assert.equal(r.pending().pending.incomeUsed, 0, 'Old magazine/bag FIFO barrier was skipped');
    assert(r.shot('paid_round', now + 500).ok); assert.equal(r.pending().pending.incomeUsed, 10);
    assert.equal(r.pending().pending.resources.ammo9, 5); assert.equal(r.pending().pending.uses, 5);
    const beforeFailure = copy(r.savesDb.blackMarket.budgetTelemetry);
    p.serverCombat.weapons.ui_pistol_one.condition = 1;
    assert.equal(r.shot('broken', now + 600).ok, false);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), beforeFailure);
    p.serverCombat.weapons.ui_pistol_one.condition = 100;
    assert(c.performServerUnloadWeapon(p, { itemId: 'pistol', requestId: 'actual_unload_1' }).ok);
    assert.equal(qty(p, 'ammo9'), 1); assert.equal(r.pending().pending.resources.ammo9, 5);
    assert.equal(r.pending().funding[JSON.stringify(['bag', 'ammo9'])][0].income, 10);
    assert(c.serverApplyReload(p, {}, now + 700).ok);
    assert(r.shot('last_paid', now + 800).ok); assert.equal(r.pending().pending.incomeUsed, 20);
    assert.equal(itemConsumed(r, 'ammo9'), consumed + 6);
    const empty = copy(r.savesDb.blackMarket.budgetTelemetry);
    assert.equal(r.shot('empty', now + 900).ok, false);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), empty);
  } finally { r.cleanup(); }
}

function repairFoodAndRestart() {
  const r = runtime(), { c, p } = r;
  try {
    const now = Date.now(); p.serverCombat.weapons.ui_pistol_one.loaded = 2;
    assert(r.shot('wear', now).ok);
    const liability = c.serverRepairmanPrice('pistol', p.serverCombat.weapons.ui_pistol_one.condition) * 1000000;
    assert.equal(r.pending().pending.wearLiabilityMicros, liability);
    addInventory(p, 'repairKit', 1);
    assert(c.performServerRepairItem(p, { itemRuntimeId: 'ui_pistol_one', requestId: 'repair_kit_one' }).ok);
    assert.equal(r.pending().pending.resources.repairKit, 1); assert.equal(r.pending().pending.wearLiabilityMicros, 0);
    assert.equal(qty(p, 'repairKit'), 0); assert.equal(itemConsumed(r, 'repairKit'), 1);
    const noKit = copy(r.savesDb.blackMarket.budgetTelemetry);
    assert.equal(c.performServerRepairItem(p, { itemRuntimeId: 'ui_pistol_one', requestId: 'repair_kit_one' }).ok, false);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), noKit);
    assert(r.shot('wear_again', now + 1000).ok);
    const beforeMarks = qty(p, 'silver'), serviceCost = c.serverRepairmanPrice('pistol', p.serverCombat.weapons.ui_pistol_one.condition);
    const repaired = c.serverRepairmanRepair(p, { action: 'repairAll', requestId: 'service_one' });
    assert(repaired.ok); assert.equal(beforeMarks - qty(p, 'silver'), serviceCost);
    assert.equal(r.pending().pending.cashServiceCost, serviceCost);
    assert.equal(r.pending().pending.wearLiabilityMicros, 0, 'Paid repair counted both liability and service expense');
    addInventory(p, 'medkit', 1); assert(c.serverConsumeOwnedItem(p, 'medkit', 1));
    assert.equal(r.pending().pending.resources.medkit, 1);
    p.equipment.offhand = 'water'; assert(c.serverConsumeOwnedItem(p, 'water', 1));
    assert.equal(p.equipment.offhand, ''); assert.equal(r.pending().pending.resources.water, 1);
    addInventory(p, 'meal_rat', 2); assert(c.performServerEatMeal(p, { itemId: 'meal_rat', requestId: 'meal_one' }).ok);
    assert.equal(r.pending().pending.resources.meal_rat, 1); assert(p.foodBuff);
    const cooled = copy(r.savesDb.blackMarket.budgetTelemetry);
    assert.equal(c.performServerEatMeal(p, { itemId: 'meal_rat', requestId: 'meal_two' }).ok, false);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), cooled);
    const budget = copy(r.savesDb.blackMarket.budgetTelemetry);
    r.fault('before-journal', true);
    assert.throws(() => c.persistActivePlayerStates([p]), /before-journal failure/);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), budget);
    r.clearFault(); assert(c.persistActivePlayerStates([p]));
    assert.deepEqual(r.read('saves').blackMarket.budgetTelemetry, budget);
    assert.deepEqual(copy(telemetry.normalizeState(r.read('saves').blackMarket.budgetTelemetry, c.serverRewardTelemetryConfig())), budget);
    assert.equal(r.read('saves').accounts[p.userId].marks, beforeMarks - serviceCost);
    assert.equal(r.read('saves').characters[p.userId][p.characterId].state.inventory.find(row => row.id === 'repairKit'), undefined);
  } finally { r.cleanup(); }
}

function dualAndBoundedReceipts() {
  const r = runtime(), { c, p } = r;
  try {
    p.dual = true; p.equipment.offhand = 'pistol'; p.equipmentRuntime.offhand = 'ui_pistol_two';
    p.serverCombat.weapons.ui_pistol_two = { weaponId: 'pistol', loaded: 0, condition: 100 };
    addInventory(p, 'ammo9', 4); const now = Date.now();
    assert(c.serverApplyReload(p, {}, now).ok);
    assert.equal(p.serverCombat.weapons.ui_pistol_one.loaded, 2); assert.equal(p.serverCombat.weapons.ui_pistol_two.loaded, 2);
    assert(r.shot('two_hands', now + 100).ok);
    assert.equal(r.pending().pending.resources.ammo9, 2); assert.equal(r.pending().pending.uses, 2);
    assert.equal(itemConsumed(r, 'ammo9'), 2);
    addInventory(p, 'food', 100);
    for (let i = 0; i < 100; i++) assert(c.serverConsumeOwnedItem(p, 'food', 1));
    assert.equal(r.pending().pending.resources.food, 100); assert(r.pending().recentOps.length <= 32);
    assert.equal(Object.keys(r.pending().pending.wearByKey).length, 2);
    const a = c.serverPlayerUseTelemetryId(p, 'test');
    p.serverCombat = { weapons: p.serverCombat.weapons, spentTokens: {} };
    const b = c.serverPlayerUseTelemetryId(p, 'test');
    assert.notEqual(a, b, 'New authoritative combat session reused the old sequence namespace');
  } finally { r.cleanup(); }
}

function armorToolAndDeathWear() {
  const r = runtime(), { c, p } = r;
  try {
    p.equipment.armor = 'metalArmor'; p.equipment.helmet = 'helmet';
    const multiplier = tiers.tierWearMultiplier(c.KROMKA_TIER_CONFIG, c.serverItemTier('metalArmor'));
    const after = c.serverWearPlayerItem(p, 'metalArmor', 4);
    assert.equal(after, Number((100 - 4 * multiplier).toFixed(2)));
    assert.equal(r.pending().pending.wearByKey.metalArmor,
      c.serverRepairmanPrice('metalArmor', after) * 1000000);
    const uses = r.pending().pending.uses;
    c.serverWearPlayerItem(p, 'metalArmor', 0); c.serverWearPlayerItem(p, 'unknown', 10);
    assert.equal(r.pending().pending.uses, uses, 'Unchanged/unrepairable gear created a telemetry use');
    p.itemConditions.pickaxe = 1;
    c.serverWearPlayerItem(p, 'pickaxe', 4);
    assert.equal(r.pending().pending.uses, uses, 'Already exhausted tool created an extra repair liability');
    p.itemConditions.pickaxe = 100;
    const toolAfter = c.serverWearPlayerItem(p, 'pickaxe', 3);
    assert.equal(r.pending().pending.wearByKey.pickaxe, c.serverRepairmanPrice('pickaxe', toolAfter) * 1000000);
    const beforeNoWear = copy(r.savesDb.blackMarket.budgetTelemetry);
    assert.equal(c.serverApplyDeathWear(p, 'peaceful'), false);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), beforeNoWear);
    const pistolBefore = p.serverCombat.weapons.ui_pistol_one.condition;
    const armorBefore = p.itemConditions.metalArmor;
    const toolLiability = r.pending().pending.wearByKey.pickaxe;
    assert(c.serverApplyDeathWear(p, 'pve'));
    assert.equal(p.serverCombat.weapons.ui_pistol_one.condition,
      Number(Math.max(1, pistolBefore - zoneDeathWear(c.WORLD_ECONOMY, 'pve')).toFixed(2)));
    assert(p.itemConditions.metalArmor < armorBefore);
    assert.equal(r.pending().pending.wearByKey.ui_pistol_one,
      c.serverRepairmanPrice('pistol', p.serverCombat.weapons.ui_pistol_one.condition) * 1000000);
    assert.equal(r.pending().pending.wearByKey.metalArmor,
      c.serverRepairmanPrice('metalArmor', p.itemConditions.metalArmor) * 1000000);
    assert.equal(r.pending().pending.wearByKey.helmet, c.serverRepairmanPrice('helmet', p.itemConditions.helmet) * 1000000);
    assert.equal(r.pending().pending.wearByKey.pickaxe, toolLiability, 'Death wore an unequipped bag tool');
    assert.equal(r.pending().pending.resources.ammo9, undefined, 'Death wear consumed ammo');
    assert.equal(r.pending().pending.cashServiceCost, 0, 'Wear was treated as a currency debit');
  } finally { r.cleanup(); }
}

function readonlyLoadedSnapshot() {
  const r = runtime(), { c, p } = r;
  try {
    for (const name of ['serverEquippedWeaponRuntimeEntries', 'serverCanonicalWeaponInventoryPresentation'])
      vm.runInContext(production(name), c);
    addInventory(p, 'pistol', 1);
    p.serverCombat.weapons.ui_pistol_one.loaded = 2;
    p.serverCombat.weapons.ui_pistol_bag = { weaponId: 'pistol', loaded: 20, condition: 70 };
    p.itemRuntime = { ui_pistol_storage: { baseId: 'pistol', loaded: 8 } };
    const before = copy(p);
    assert.deepEqual(copy(c.serverRewardBudgetLoadedSnapshot(p)), [
      { runtimeId: 'ui_pistol_bag', id: 'ammo9', qty: 8 },
      { runtimeId: 'ui_pistol_one', id: 'ammo9', qty: 2 }
    ]);
    assert.deepEqual(copy(p), before, 'Budget quote snapshot mutated the player');
    p.serverCombat.weapons.ui_pistol_stale = { weaponId: 'pistol', loaded: 8, condition: 100 };
    assert.deepEqual(copy(c.serverRewardBudgetLoadedSnapshot(p)), [
      { runtimeId: 'ui_pistol_one', id: 'ammo9', qty: 2 }
    ], 'Ambiguous bag/stale runtime ownership was guessed');
    const empty = Object.freeze({ inventory: Object.freeze([]) });
    assert.deepEqual(copy(c.serverRewardBudgetLoadedSnapshot(empty)), []);
    assert.deepEqual(Object.keys(empty), ['inventory'], 'Snapshot initialized missing live combat state');
  } finally { r.cleanup(); }
}

function equippedRepairSettlement() {
  const r = runtime(), { c, p } = r;
  try {
    p.equipment.armor = 'metalArmor'; p.equipment.helmet = 'helmet';
    c.serverWearPlayerItem(p, 'metalArmor', 8); c.serverWearPlayerItem(p, 'helmet', 6);
    addInventory(p, 'metalArmor', 1);
    addInventory(p, 'pistol', 1);
    p.serverCombat.weapons.ui_pistol_one.condition = 90;
    p.serverCombat.weapons.ui_pistol_bag = { weaponId: 'pistol', loaded: 0, condition: 80 };
    c.serverWeaponInventoryRuntimeSnapshot = player => [{ id: 'ui_pistol_bag', baseId: 'pistol',
      condition: player.serverCombat.weapons.ui_pistol_bag.condition }];
    const targets = copy(c.serverRepairmanTargets(p));
    assert.equal(targets.filter(row => row.itemId === 'metalArmor').length, 1, 'Bag copy duplicated shared equipped armor');
    assert(targets.find(row => row.itemId === 'metalArmor').equipped);
    assert(targets.find(row => row.itemId === 'helmet').equipped, 'Equipped-only helmet omitted');
    assert.deepEqual(targets.filter(row => row.itemId === 'pistol').map(row => row.runtimeId).sort(),
      ['ui_pistol_bag', 'ui_pistol_one'], 'Distinct physical weapons were merged');
    const before = qty(p, 'silver'), expected = targets.reduce((sum, row) => sum + row.cost, 0);
    const done = c.serverRepairmanRepair(p, { action: 'repairAll', requestId: 'equipped_repair_all' });
    assert(done.ok); assert.equal(done.repaired.length, targets.length); assert.equal(done.cost, expected);
    assert.equal(before - qty(p, 'silver'), expected); assert.equal(c.serverRepairmanTargets(p).length, 0);
    assert.equal(r.pending().pending.cashServiceCost, expected); assert.equal(r.pending().pending.wearLiabilityMicros, 0);
    assert.equal(r.pending().pending.wearByKey.metalArmor, undefined);
    assert.equal(r.pending().pending.wearByKey.helmet, undefined);
    assert.equal(p.serverCombat.weapons.ui_pistol_bag.condition, 100);
    const settled = copy(r.savesDb.blackMarket.budgetTelemetry);
    assert.equal(c.serverRepairmanRepair(p, { action: 'repairAll', requestId: 'equipped_repair_all' }).ok, false);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), settled);
  } finally { r.cleanup(); }
}

function cashBank(r) {
  return Object.values(r.savesDb.blackMarket.budgetTelemetry.cashShards)
    .flatMap(shard => Object.entries(shard)).find(([key]) => key === r.p.userId)?.[1];
}
function seedEarnedMarks(r, amount) {
  const now = Date.now();
  r.c.serverRecordRewardTelemetry(r.p, 'recordGoods', { id: 'trophy_rat', beforeQty: 0, afterQty: 2, pveGrantedQty: 2 }, now);
  r.c.serverRecordRewardTelemetry(r.p, 'recordSale', { operationId: 'previous_pve_sale', rows: [
    { id: 'trophy_rat', beforeQty: 2, qty: 1, paid: amount, issued: amount, transferred: 0 }] }, now);
}
function medicAcceptedCosts() {
  const r = runtime(), { c, p } = r;
  try {
    let handler;
    Object.assign(c, {
      socket: { id: p.id, on(event, callback) { assert.equal(event, 'baseServiceAction'); handler = callback; } },
      roomLocation: () => ({ safe: true }), serverNearbyServiceActor: () => true,
      serverApplyDerivedVitals: () => {}, KROMKA_TERRITORY_MEDIC_PRICE_PER_HP: 1,
      KROMKA_TERRITORY_MEDIC_INJURY_PRICE: 40
    });
    const start = source.indexOf("  socket.on('baseServiceAction',"), end = source.indexOf("\n  socket.on('worldTaskLeaveParty',", start);
    assert(start >= 0 && end > start); vm.runInContext(source.slice(start, end), c);
    const act = data => { let result; handler(data, value => { result = value; }); assert(result); return copy(result); };
    seedEarnedMarks(r, 100);
    const initial = copy(r.savesDb.blackMarket.budgetTelemetry);
    assert(act({ service: 'medic', action: 'state' }).ok);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), initial);
    const marks = qty(p, 'silver'), burned = r.savesDb.monetaryLedger.totals.burned;
    assert(act({ service: 'medic', action: 'heal', requestId: 'medic_heal' }).ok);
    assert.equal(p.hp, p.maxHp); assert.equal(qty(p, 'silver'), marks - 40);
    assert.equal(r.pending().pending.cashServiceCost, 40); assert.equal(r.pending().pending.incomeUsed, 40);
    assert.equal(cashBank(r).credits.reduce((sum, row) => sum + row.amount, 0), 60);
    const healed = copy(r.savesDb.blackMarket.budgetTelemetry);
    p.hp = 50;
    assert(act({ service: 'medic', action: 'heal', requestId: 'medic_heal' }).reused);
    assert.equal(p.hp, 50); assert.equal(qty(p, 'silver'), marks - 40);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), healed, 'Replay added a medic cost');
    assert.equal(act({ service: 'medic', action: 'cure', requestId: 'medic_heal' }).ok, false);
    assert.equal(act({ service: 'medic', action: 'cure', requestId: 'no_injury' }).ok, false);
    p.hp = p.maxHp;
    assert.equal(act({ service: 'medic', action: 'heal', requestId: 'full_health' }).ok, false);
    p.injuries = { brokenArm: true, brokenLeg: true };
    assert.equal(act({ service: 'medic', action: 'cure', requestId: 'too_expensive' }).ok, false);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), healed, 'Rejected medic action changed telemetry');
    p.injuries = { brokenArm: true };
    assert(act({ service: 'medic', action: 'cure', transactionId: 'medic_cure' }).ok);
    assert.deepEqual(copy(p.injuries), {}); assert.equal(qty(p, 'silver'), marks - 80);
    assert.equal(r.pending().pending.cashServiceCost, 80); assert.equal(r.pending().pending.incomeUsed, 80);
    const cured = copy(r.savesDb.blackMarket.budgetTelemetry);
    assert(act({ service: 'medic', action: 'cure', transactionId: 'medic_cure' }).reused);
    assert.deepEqual(copy(r.savesDb.blackMarket.budgetTelemetry), cured);
    assert.equal(r.savesDb.monetaryLedger.totals.burned - burned, 80, 'Medic cash burn was counted twice');
    p.hp = 95;
    assert(act({ service: 'medic', action: 'heal' }).ok);
    p.hp = 95;
    assert(act({ service: 'medic', action: 'heal' }).ok);
    assert.equal(r.pending().pending.cashServiceCost, 90, 'Untracked accepted services reused a receipt');
    assert.equal(r.pending().pending.incomeUsed, 90);
    assert.equal(r.pending().pending.uses, 0); assert.deepEqual(copy(r.pending().pending.resources), {});
    assert.deepEqual(r.read('saves').blackMarket.budgetTelemetry, copy(r.savesDb.blackMarket.budgetTelemetry));
  } finally { r.cleanup(); }
}

function nonCombatCostsInvalidateProvenance() {
  const r = runtime(), { c, p } = r;
  try {
    seedEarnedMarks(r, 100); addInventory(p, 'trophy_rat', 1);
    const consumed = itemConsumed(r, 'trophy_rat'), burned = r.savesDb.monetaryLedger.totals.burned;
    assert(c.serverConsumeCost(p, { silver: 30, trophy_rat: 1 }));
    assert.equal(qty(p, 'silver'), 70); assert.equal(qty(p, 'trophy_rat'), 0);
    assert.equal(r.pending().goods.trophy_rat, undefined, 'Consumed material retained PvE income provenance');
    assert.equal(itemConsumed(r, 'trophy_rat'), consumed + 1, 'Material item flow was counted twice');
    assert.equal(r.savesDb.monetaryLedger.totals.burned - burned, 30, 'Cost currency burn was counted twice');
    assert.equal(cashBank(r).credits.reduce((sum, row) => sum + row.amount, 0), 70);
    assert.equal(r.pending().pending.cashServiceCost, 0); assert.equal(r.pending().pending.incomeUsed, 0);
    assert.equal(r.pending().pending.uses, 0); assert.deepEqual(copy(r.pending().pending.resources), {});
    c.serverInventoryAdd(p, 'trophy_rat', 1);
    c.serverRecordRewardTelemetry(p, 'recordGoods', { id: 'trophy_rat', beforeQty: 0, afterQty: 1 });
    c.serverRecordRewardTelemetry(p, 'recordSale', { operationId: 'unearned_replacement_sale', rows: [
      { id: 'trophy_rat', beforeQty: 1, qty: 1, paid: 50, issued: 50, transferred: 0 }] });
    assert.equal(cashBank(r).credits.reduce((sum, row) => sum + row.amount, 0), 70, 'Replacement material inherited destroyed PvE provenance');
    const transferred = r.savesDb.monetaryLedger.totals.transferred;
    assert(c.serverConsumeCost(p, { silver: 5 }, { currencyKind: 'transfer', source: 'fixture-pledge' }));
    assert.equal(r.savesDb.monetaryLedger.totals.transferred - transferred, 5);
    assert.equal(cashBank(r).credits.reduce((sum, row) => sum + row.amount, 0), 65);
    addInventory(p, 'scrap', 2);
    c.serverRecordRewardTelemetry(p, 'recordCashSpend', { operationId: 'previous_material_purchase', purpose: 'supplyPurchase',
      amount: 20, resourceRows: [{ id: 'scrap', qty: 2, beforeQty: 0, totalCost: 20 }] });
    c.serverRecordRewardTelemetry(p, 'recordGoods', { id: 'scrap', beforeQty: 0, afterQty: 2 });
    assert(c.serverConsumeCost(p, { scrap: 1 }));
    assert.deepEqual(copy(r.pending().funding[JSON.stringify(['bag', 'scrap'])]), [{ qty: 1, income: 10 }]);
    assert.equal(r.pending().pending.incomeUsed, 0, 'Crafting material was recorded as a combat use');
    const account = r.savesDb.accounts[p.userId]; account.sin = 5; account.ledger = [];
    for (const cost of [{ silver: 2, scrap: 1.5 }, { silver: -1 }, { silver: NaN }, { silver: Infinity },
      { silver: 2, blue: 0.5 }, { silver: 2, unknown: 1 }, { silver: 1000 }, { silver: 2, blue: 6 }]) {
      const before = copy({ p, account, telemetry: r.savesDb.blackMarket.budgetTelemetry, ledger: r.savesDb.monetaryLedger });
      assert.equal(c.serverConsumeCost(p, cost), false);
      assert.deepEqual(copy({ p, account, telemetry: r.savesDb.blackMarket.budgetTelemetry, ledger: r.savesDb.monetaryLedger }), before,
        'Invalid cost partially mutated an account, inventory or telemetry');
    }
    assert(c.serverConsumeCost(p, { blue: 3 })); assert.equal(account.sin, 2);
    assert.equal(r.pending().pending.cashServiceCost, 0); assert.equal(r.pending().pending.uses, 0);
    assert.deepEqual(copy(r.pending().pending.resources), {});
  } finally { r.cleanup(); }
}

if (require.main === module) {
  acceptedAmmoAndFifo(); repairFoodAndRestart(); dualAndBoundedReceipts(); armorToolAndDeathWear(); readonlyLoadedSnapshot();
  equippedRepairSettlement(); medicAcceptedCosts(); nonCombatCostsInvalidateProvenance();
  console.log('Player reward telemetry OK: accepted/replayed/rejected shots and medic handlers, exact ammo demand, FIFO magazine funding and unload/reload, keyed weapon/armor/tool/death wear and equipped/shared repair settlement, medical/equipped/food use, noncombat cash/material provenance invalidation, invalid cost atomicity, cooldown, dual hands, bounded receipts, readonly owned magazine snapshot, real journal failure/retry and durable state.');
}
module.exports = { runtime, production };
