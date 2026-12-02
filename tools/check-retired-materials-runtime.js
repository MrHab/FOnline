'use strict';

// Execute the production loot and private physical-instance boundaries. No
// server, transport, account files or player-facing equipment payload is used.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const retiredMaterialsMigration = require('../src/server/retired-materials-migration');
const catalogs = require('../src/server/kromka-tiers').readTieredCatalogs(path.join(__dirname, '../data'));
const catalog = require('../data/generated/kromka/weapon-modifications.json');
const api = createWeaponModifications(catalog, catalogs.itemCatalog.items);
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const clone = value => JSON.parse(JSON.stringify(value));
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name); return source.slice(start, end + 2);
}
const base = { id: 'assaultRifle', ammoType: 'ammo556', dmg: [13, 19], range: 18,
  magSize: 30, fireRate: .42, reloadApCost: 4 };
let sequence = 0;
const qty = (rows, id) => rows.find(row => row.id === id)?.qty || 0;
const set = (rows, id, n) => [...rows.filter(row => row.id !== id), ...(n ? [{ id, qty: n }] : [])];
const context = vm.createContext({ Object, Number, Math, String, Array, Map, Set, Date,
  SERVER_WEAPONS: { assaultRifle: base, fists: { id: 'fists' }, flamethrower: { id: 'flamethrower', ammoType: 'fuel', magSize: 30 } },
  SERVER_PHYSICAL_WEAPON_MODS: api, SERVER_WEAPON_MODIFICATION_CATALOG: Object.fromEntries(api.modifications),
  materialRecycling: require('../src/server/material-recycling'), KROMKA_ITEM_CATALOG: catalogs.itemCatalog,
  KROMKA_FIELD_RECIPE_INDEXES: { byId: Object.fromEntries(catalogs.recipeCatalog.recipes.map(row => [row.id, row])) },
  SERVER_CRAFT_RECIPE_OUTPUTS: Object.fromEntries(catalogs.recipeCatalog.recipes.map(row => [row.id, row.output])),
  WORLD_ECONOMY: require('../src/server/world-economy').loadWorldEconomy(path.join(__dirname, '../data/kromka/economy.json')),
  KROMKA_CLAN_BASE_CATALOG: require('../data/kromka/clan-bases.json'),
  KROMKA_CHARACTER_PROGRESSION_CATALOG: require('../data/kromka/character-progression.json'),
  SERVER_WEAPON_MODIFICATION_SLOTS: new Set(catalog.slots.map(row => row.id)),
  KROMKA_ITEM_INDEXES: { byId: Object.fromEntries(catalogs.itemCatalog.items.map(row => [row.id, row])) },
  KROMKA_ARTIFACT_INDEXES: { byItem: {} }, retiredMaterialsMigration,
  SERVER_ITEM_IDS: new Set(catalogs.itemCatalog.items.map(row => row.id)),
  serverBaseItemId: id => String(id || '').startsWith('ui_') ? String(id).split('_')[1] : String(id || ''),
  serverRuntimeItemKey: (id, baseId) => id === baseId || id.startsWith(`ui_${baseId}_`) ? id : '',
  serverNewWeaponRuntimeId: id => `ui_${id}_generated${++sequence}`,
  clamp: (n, a, b) => Math.max(a, Math.min(b, n)),
  sanitizeServerWeaponModifications: (mods, weapon) => api.sanitize(mods, weapon.id),
  serverWeaponModificationCompatible: (mod, weapon) => api.compatible(mod.id, weapon.id),
  serverEnsureCombatState: p => p.serverCombat ||= { weapons: {} },
  serverSavedEquipmentRuntime: () => ({}), serverEquippedWeaponEntryForSlot: () => null, serverWeaponState: () => ({}),
  serverOwnedItemQty: (p, id) => qty(p.inventory, id),
  serverEquippedWeaponRuntimeEntries: () => [], serverResolveWeaponRuntimeRequest: (_p, id) => id,
  serverCanonicalWeaponInventoryPresentation: p => ({ ...Object.fromEntries(Object.keys(p.serverCombat.weapons).map(id => [id, 1])) }),
  sanitizeServerInventorySnapshot: rows => clone(rows), serverInventoryQty: qty,
  serverInventorySetRows: set, serverInventoryMergeRows: (rows, added) => added.reduce((out, row) => set(out, row.id, qty(out, row.id) + row.qty), rows),
  serverReplacePlayerInventory: (p, rows) => { p.inventory = rows; },
  serverInventoryWeightWithEquipment: () => 0, serverCarryCapacity: () => 100, serverItemStackLimit: () => 10000,
  serverRecordItemFlow: () => {}, serverRecordMonetaryFlow: () => {}, sanitizeCarrySnapshot: () => {},
  serverPlayerItemCondition: () => 100, serverActiveWeaponSlot: () => 'weapon', serverActiveWeaponId: () => 'assaultRifle',
  serverSkillNorm: (actor, id) => actor[`${id}Norm`] || 0, serverTalentLevel: (actor, id) => actor.talentRanks?.[id] || 0,
  serverValidateWeaponRuntimeRemoval: () => ({ ok: true }), serverFinalizeWeaponRuntimeRemoval: () => {},
  serverPlayerOwnsBaseItem: (p, id) => qty(p.inventory, id) > 0,
  serverWeaponDef: () => base, serverCombatAck: () => ({}), syncServerInventorySnapshot: p => clone(p.inventory),
  publicAuthoritativePlayerState: () => ({}),
  rollIntRange: (rng, lo, hi) => lo + Math.floor(rng() * (hi - lo + 1)),
  addLootStack: (rows, id, n) => { const row = rows.find(row => row.id === id); if (row) row.qty += n; else rows.push({ id, qty: n }); }
});
vm.runInContext('let serverMaterialRecyclingPolicy = null;\n' + source.match(/^const SERVER_SALVAGE_RULES = \{[\s\S]*?^\};/m)[0], context);
for (const name of ['serverWeaponModRefundMap', 'serverApplyWeaponModificationEffects', 'sanitizeServerWeaponRuntimeRecord',
  'serverCaptureWeaponRuntimeRecords', 'serverRestoreWeaponRuntimeRecords', 'serverCombatStateFromSaved', 'serverCombatRuntimeForSave', 'performServerModifyWeapon',
  'validateServerLootTableRows', 'rollServerLootTable', 'serverCraftOutputQty', 'serverMaterialRecyclingQuote',
  'serverSalvageChance', 'performServerSalvageItem']) vm.runInContext(production(name), context);

const oldCost = { scrap: 3, weaponParts: 2, ammoParts: 4 }, id = 'ui_assaultRifle_paid';
const record = context.sanitizeServerWeaponRuntimeRecord({ id, baseId: 'assaultRifle', loaded: 7, condition: 73,
  weaponMods: { barrel: 'barrel_suppressor' }, weaponModPaidCosts: { barrel_suppressor: oldCost }, weaponModCostVersion: 1 });
assert.deepEqual(clone(record.weaponModPaidCosts.barrel_suppressor), oldCost);
const owner = { inventory: [{ id: 'assaultRifle', qty: 1 }], serverCombat: { weapons: {} } };
context.serverRestoreWeaponRuntimeRecords(owner, [clone(record)]);
const captured = context.serverCaptureWeaponRuntimeRecords(owner, { id: 'assaultRifle' }, { baseId: 'assaultRifle', runtimeIds: [id] });
assert.equal(captured[0].id, id); assert.equal(captured[0].loaded, 7); assert.equal(captured[0].condition, 73);
assert.deepEqual(clone(captured[0].weaponModPaidCosts), clone(record.weaponModPaidCosts));
const buyer = { inventory: [{ id: 'assaultRifle', qty: 1 }], serverCombat: { weapons: {} } };
context.serverRestoreWeaponRuntimeRecords(buyer, clone(captured));
assert.deepEqual(clone(buyer.serverCombat.weapons[id].weaponModPaidCosts), clone(record.weaponModPaidCosts));
const state = { inventory: { [id]: 1 }, itemRuntime: { [id]: clone(record) } };
const restarted = context.serverCombatStateFromSaved(state, {}, buyer.inventory, {});
assert.deepEqual(clone(restarted.weapons[id].weaponModPaidCosts), clone(record.weaponModPaidCosts));
const forged = { [id]: { ...clone(record), weaponModPaidCosts: { barrel_suppressor: { ore: 9999 } } },
  ui_assaultRifle_forged: { baseId: 'assaultRifle', weaponMods: {}, weaponModPaidCosts: { barrel_suppressor: { ore: 9999 } } } };
const saved = context.serverCombatRuntimeForSave(forged, buyer);
assert.deepEqual(clone(saved[id].weaponModPaidCosts), clone(record.weaponModPaidCosts));
assert.deepEqual(clone(saved.ui_assaultRifle_forged.weaponModPaidCosts), {}, 'Client supplied paid cost became trusted saved material');
// A new purchase replaces the legacy receipt with the actual newly paid recipe;
// removal drops that receipt, and an unaffordable install leaves it untouched.
const remove = { itemId: 'assaultRifle', itemRuntimeId: id, modSlot: 'barrel', modificationId: '' };
assert.equal(context.performServerModifyWeapon(buyer, remove).ok, true);
assert.deepEqual(clone(buyer.serverCombat.weapons[id].weaponModPaidCosts), {});
const install = { ...remove, modificationId: 'barrel_suppressor' }, before = clone(buyer);
assert.equal(context.performServerModifyWeapon(buyer, install).ok, false); assert.deepEqual(clone(buyer), before);
const cost = api.modifications.get('barrel_suppressor').cost;
buyer.inventory.push(...Object.entries(cost).map(([id, qty]) => ({ id, qty })));
assert.equal(context.performServerModifyWeapon(buyer, install).ok, true);
assert.deepEqual(clone(buyer.serverCombat.weapons[id].weaponModPaidCosts.barrel_suppressor), cost);
for (const material of Object.keys(cost)) assert.equal(qty(buyer.inventory, material), 0);
assert.equal(buyer.serverCombat.weapons[id].weaponModCostVersion, 1);
const invalid = context.sanitizeServerWeaponRuntimeRecord({ id: 'ui_flamethrower_invalid', baseId: 'flamethrower',
  weaponMods: { barrel: 'barrel_nozzle' }, weaponModPaidCosts: { barrel_nozzle: { water: 2, scrap: 3, ammoParts: 4 } } });
assert.deepEqual(clone(invalid.modificationRefunds), { culinaryHerbs: 4, ore: 3, wood: 4 });
assert.deepEqual(clone(context.sanitizeServerWeaponRuntimeRecord(clone(invalid)).modificationRefunds), clone(invalid.modificationRefunds));

const row = { oneOf: ['stim', 'culinaryHerbs'], quantityMultipliers: { culinaryHerbs: 2 }, min: 1, max: 3 };
context.validateServerLootTableRows('fixture', { basic: [row] });
const rng = values => () => { assert(values.length); return values.shift(); };
assert.deepEqual(clone(context.rollServerLootTable(rng([0, .99]), [row])), [{ id: 'stim', qty: 3 }]);
assert.deepEqual(clone(context.rollServerLootTable(rng([.99, .99]), [row])), [{ id: 'culinaryHerbs', qty: 6 }]);
assert.throws(() => context.validateServerLootTableRows('fixture', { basic: [{ ...row, quantityMultipliers: { ore: 2 } }] }), /multiplier/);
assert.throws(() => context.validateServerLootTableRows('fixture', { basic: [{ ...row, quantityMultipliers: { culinaryHerbs: 1.5 } }] }), /multiplier/);
const salvageOwner = () => ({ inventory: [{ id: 'assaultRifle', qty: 1 }, { id: 'silver', qty: 11 }],
  talentRanks: { recycler: 1 } });
context.Math = Object.create(Math); context.Math.random = () => 0;
const salvager = salvageOwner(), acceptedSalvage = context.performServerSalvageItem(salvager, { itemId: 'assaultRifle' });
assert.equal(acceptedSalvage.ok, true); assert.equal(acceptedSalvage.success, true);
assert.equal(acceptedSalvage.chance, acceptedSalvage.recycling.chance);
assert.ok(acceptedSalvage.chance * acceptedSalvage.recycling.outputValue <= .25 * acceptedSalvage.recycling.primaryValue + 1e-12);
assert.equal(qty(salvager.inventory, 'assaultRifle'), 0); assert.equal(qty(salvager.inventory, 'silver'), 11);
assert(!acceptedSalvage.yields.some(row => row.id === 'silver'));
const full = salvageOwner(), fullBefore = clone(full); context.serverItemStackLimit = () => 0;
assert.equal(context.performServerSalvageItem(full, { itemId: 'assaultRifle' }).ok, false);
assert.deepEqual(clone(full), fullBefore);
context.serverItemStackLimit = () => 10000; context.Math.random = () => .999999;
const failedSalvager = salvageOwner(), failedSalvage = context.performServerSalvageItem(failedSalvager, { itemId: 'assaultRifle' });
assert.equal(failedSalvage.ok, true); assert.equal(failedSalvage.success, false);
assert.equal(qty(failedSalvager.inventory, 'assaultRifle'), 0); assert.equal(qty(failedSalvager.inventory, 'silver'), 11);
assert.deepEqual(clone(failedSalvage.yields), []);
assert.equal(context.serverMaterialRecyclingQuote('unknown-item', [{ id: 'ore', qty: 1 }], 1).chance, 0);
const nativeRules = vm.runInContext('SERVER_SALVAGE_RULES', context);
assert.equal(Object.keys(nativeRules).length, 28);
for (const [itemId, rule] of Object.entries(nativeRules)) {
  const quote = context.serverMaterialRecyclingQuote(itemId, Object.entries(rule.out).map(([id, qty]) => ({ id, qty })), .95);
  assert.equal(quote.complete, true, `${itemId}: ${quote.reason}`); assert.ok(quote.chance > 0, itemId);
  assert.ok(quote.chance * quote.outputValue <= .25 * quote.primaryValue + 1e-12, itemId);
}
assert.equal(context.WORLD_ECONOMY.zones.blackDrop.trashValueShare, 0);
const stockpile = require('../src/server/wasteland-stockpile');
assert.equal(Object.hasOwn(stockpile.emptyStockpile(), 'water'), false);
assert.equal(Object.hasOwn(stockpile.emptyStockpile(), 'scrap'), false);
assert.equal(Object.hasOwn(stockpile.emptyStockpile(), 'ammoParts'), false);
assert(stockpile.stockpileSummary({ culinaryHerbs: 2, ore: 1 }).includes('трав'));
// Construct the real legacy fallback world in memory to exercise native
// stock/output/cargo templates too. No persistence or user save is opened.
const missingFile = path.join(__dirname, '../.tmp', `retired-template-${require('node:crypto').randomUUID()}.json`);
assert.equal(fs.existsSync(missingFile), false);
const sim = require('../src/server/wasteland-sim').createWastelandSimulation({ stateFile: missingFile,
  worldSimulationConfig: {}, persistSnapshot: () => true,
  itemIds: new Set(catalogs.itemCatalog.items.map(row => row.id)),
  getGlobalMap: () => ({ worldRevision: 'legacy', nodes: [], cells: {}, grid: { cols: 1, rows: 1, cellPoints: 1, cellKm: 10 } }) });
const worldState = sim.state();
assert(Object.values(worldState.sites).some(site => site.output?.culinaryHerbs > 0));
for (const holder of [...Object.values(worldState.sites), ...Object.values(worldState.parties)]) {
  for (const key of ['stockpile', 'output', 'production', 'cargo', 'productionCost'])
    for (const retired of ['water', 'scrap', 'ammoParts']) assert.equal(Object.hasOwn(holder[key] || {}, retired), false, `${holder.id}.${key}.${retired}`);
  assert(!(holder.inventory || []).some(row => ['water', 'scrap', 'ammoParts'].includes(row.id)));
}
assert.equal(fs.existsSync(missingFile), false);
console.log('Retired material runtime OK: trusted paid mod costs/transfer/restart; current-cost install and mapped refund once; selected-SKU loot multiplier; native material-only salvage cap and atomic failure; no new death-price recovery or retired fallback world stock.');
