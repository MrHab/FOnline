'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('node:vm');
const { artifactEffectBenefitSign, calculateArtifactEffects } = require('../src/server/artifact-effects');
const { createPersonalBase } = require('../src/server/personal-bases');
const { applyResidentAction, calculateResidentBonuses, canAssign, sanitizeResidentState } = require('../src/server/base-residents');
const root = path.resolve(__dirname, '..');
const catalog = JSON.parse(fs.readFileSync(path.join(root, 'data/base-residents.json'), 'utf8'));
const baseCatalog = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/base-building.json'), 'utf8'));

assert.equal(catalog.residents.length, 12, 'All twelve specialist roles must be authored.');
assert.equal(new Set(catalog.residents.map(row => row.role)).size, 12, 'Specialist roles must be unique.');
for (const resident of catalog.residents) {
  assert(resident.displayName && resident.personalQuestId && resident.personalQuestName && resident.bonus && resident.bark);
  assert(resident.questObjective && resident.questRequirement?.itemId && resident.questRequirement?.qty > 0,
    `${resident.id} must have an authoritative personal-quest requirement.`);
}
const base = createPersonalBase('resident-test', 1);
base.rights.granted = true;
base.objects.push({ id: 'generator', typeId: 'generator_small' }, { id: 'storage', typeId: 'storage_crate' });
assert(applyResidentAction(base, 'recruit', 'avenir_key', catalog, baseCatalog, 2).ok);
assert(applyResidentAction(base, 'recruit', 'senya_haul', catalog, baseCatalog, 3).ok, 'Conflicting resident may be recruited as an unassigned candidate.');
assert(!canAssign(base, 'senya_haul', catalog, baseCatalog).ok, 'Conflicting specialists cannot be active together.');
assert.equal(calculateResidentBonuses(base, catalog).repairCostPct, -0.20);
assert(applyResidentAction(base, 'startQuest', 'avenir_key', catalog, baseCatalog, 4).ok);
assert(!applyResidentAction(base, 'startQuest', 'avenir_key', catalog, baseCatalog, 5).ok, 'Personal quest start must be idempotent.');
assert(!applyResidentAction(base, 'completeQuest', 'avenir_key', catalog, baseCatalog, 6).ok,
  'Client action cannot complete a personal quest without authoritative inventory context.');
const inventory = { electronics: 4 };
const completed = applyResidentAction(base, 'completeQuest', 'avenir_key', catalog, baseCatalog, 7, {
  inventoryQty: itemId => Number(inventory[itemId] || 0),
  consumeItem: (itemId, qty) => {
    if (Number(inventory[itemId] || 0) < qty) return false;
    inventory[itemId] -= qty;
    return true;
  }
});
assert(completed.ok && inventory.electronics === 0 && completed.state.loyalty === 75,
  'Authoritative completion must consume the requirement and reward loyalty once.');
assert(!applyResidentAction(base, 'completeQuest', 'avenir_key', catalog, baseCatalog, 8, {
  inventoryQty: () => 99, consumeItem: () => true
}).ok, 'Completed personal quests must remain idempotent.');
sanitizeResidentState(base, catalog);
assert(base.residents.every(id => typeof id === 'string'), 'Residents are assignments, never follower actor payloads.');
// Каждый бонус жителя обязан что-то делать. Раньше половина ключей не читалась
// нигде: игрок платил за личное дело и слот и не получал ничего. Список ниже —
// ключи, у которых есть потребитель в сервере; новый ключ без потребителя
// роняет проверку.
const APPLIED_BONUS_KEYS = {
  repairCostPct: 'residentBonuses.repairCostPct',
  weaponWearPct: 'serverCachedResidentBonuses(p).weaponWearPct',
  medicineOutputPct: 'bonuses.medicineOutputPct',
  filterOutputPct: 'bonuses.filterOutputPct',
  foodOutputPct: 'bonuses.foodOutputPct',
  injuryRecoveryPct: '.injuryRecoveryPct',
  maxHpFlat: 'serverCachedResidentBonuses(p).maxHpFlat',
  artifactPenaltyPct: null, // Exercised against the real effect consumer below.
  shiftWarningLeadSeconds: 'residentBonuses.shiftWarningLeadSeconds',
  commonTradePricePct: '.commonTradePricePct',
  extraOrders: 'bonuses.extraOrders',
  storageCapacityPct: 'residentBonuses.storageCapacityPct',
  productionSpeedPct: 'bonuses.productionSpeedPct',
  guestPermissionSlots: '.guestPermissionSlots',
  herbInputSavingPct: 'bonuses.herbInputSavingPct',
  orePerHour: 'bonuses.orePerHour'
};
const server = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
for (const [key, consumer] of Object.entries(APPLIED_BONUS_KEYS))
  if (consumer) assert(server.includes(consumer), `Resident bonus ${key} has no consumer in server.js (${consumer}).`);
for (const resident of catalog.residents) {
  const keys = Object.keys(resident.bonus || {});
  assert(keys.length > 0, `${resident.id} must give something.`);
  for (const key of keys)
    assert(Object.hasOwn(APPLIED_BONUS_KEYS, key), `${resident.id}: bonus ${key} is not applied anywhere — remove it or give it a consumer.`);
}
const baseCanvas = fs.readFileSync(path.join(root, 'unity-client/Assets/Scripts/Game/RoaPersonalBaseCanvas.cs'), 'utf8');
for (const key of Object.keys(APPLIED_BONUS_KEYS))
  assert(baseCanvas.includes(`case "${key}":`), `The base window does not name the resident bonus ${key}.`);

// Суммы, на которые опираются сервер и окно базы.
function soloBonuses(residentId, objectTypeIds) {
  const solo = createPersonalBase(`solo-${residentId}`, 1);
  solo.rights.granted = true;
  solo.tier = 4;
  solo.objects.push(...objectTypeIds.map((typeId, index) => ({ id: `${typeId}-${index}`, typeId })));
  assert(applyResidentAction(solo, 'recruit', residentId, catalog, baseCatalog, 10).ok, `${residentId} can be recruited`);
  assert(applyResidentAction(solo, 'assign', residentId, catalog, baseCatalog, 11).ok, `${residentId} can be assigned`);
  return calculateResidentBonuses(solo, catalog);
}
assert.equal(soloBonuses('platon_bolt', ['tool_bench']).weaponWearPct, -0.2, 'The gunsmith reduces weapon wear.');
const trader = soloBonuses('veniamin_credit', ['storage_crate']);
assert.equal(trader.commonTradePricePct, 0.08, 'The trader improves ordinary trade.');
assert.equal(trader.extraOrders, 2, 'The trader adds two production orders, not a boolean one.');
assert.equal(soloBonuses('zoya_splint', ['bed_fold', 'water_collector']).maxHpFlat, 10, 'The doctor adds maximum health.');
assert.equal(soloBonuses('taisa_pass', ['door_scrap']).guestPermissionSlots, 2, 'The security chief adds guest records.');
assert.equal(soloBonuses('lida_notch', ['radio_table']).shiftWarningLeadSeconds, 120, 'The scout forecasts the shift earlier.');
{
  const artifacts = JSON.parse(fs.readFileSync(path.join(root, 'data/artifacts.json'), 'utf8'));
  const daria = soloBonuses('daria_fir', ['artifact_stabilizer']);
  assert.equal(daria.artifactPenaltyPct, -0.2);
  const context = vm.createContext({
    KROMKA_ARTIFACT_CATALOG: artifacts, KROMKA_CULINARY_CATALOG: {},
    calculateArtifactEffects, artifactEffectBenefitSign,
    culinary: { foodEffects: () => ({}) },
    clamp: (value, min, max) => Math.max(min, Math.min(max, value)),
    serverCachedResidentBonuses: player => player.residentBonuses || {},
    SERVER_READONLY_EMPTY_EFFECTS: new WeakMap()
  });
  for (const name of ['rememberServerEmptyEffects', 'serverArtifactEffects']) {
    const start = server.indexOf(`function ${name}(`);
    assert(start >= 0, `Missing artifact effect consumer ${name}`);
    vm.runInContext(server.slice(start, server.indexOf('\n}', start) + 2), context);
  }
  let penalties = 0, benefits = 0;
  for (const type of artifacts.types) {
    const record = { id: `resident_probe_${type.id}`, typeId: type.id, itemId: type.itemId,
      tier: 1, seed: '', hot: false, stabilized: true, revealed: true };
    const player = { inventory: [{ id: type.itemId, qty: 1 }],
      equipment: { artifactBelt: artifacts.belts[0].id }, artifactRecords: [record], artifactSlots: [record.id] };
    const before = context.serverArtifactEffects(player);
    const after = context.serverArtifactEffects({ ...player, residentBonuses: daria });
    for (const [key, value] of Object.entries(before)) {
      if (typeof value !== 'number') continue;
      const penalty = value * artifactEffectBenefitSign(key) < 0;
      assert.equal(after[key], penalty ? Number((value * 0.8).toFixed(6)) : value,
        `${type.id}/${key}: researcher must soften only drawbacks by 20%`);
      if (penalty) penalties++; else if (value !== 0) benefits++;
    }
    for (const [key, value] of Object.entries(before.resistances)) {
      assert.equal(after.resistances[key], value < 0 ? Number((value * 0.8).toFixed(6)) : value,
        `${type.id}/${key}: researcher must preserve positive resistance`);
      if (value < 0) penalties++; else if (value > 0) benefits++;
    }
  }
  assert(penalties > 0 && benefits > 0, 'The researcher check needs real drawbacks and benefits');
}
{
  const idle = createPersonalBase('solo-idle', 1);
  idle.rights.granted = true;
  idle.objects.push({ id: 'bench', typeId: 'tool_bench' });
  assert(applyResidentAction(idle, 'recruit', 'platon_bolt', catalog, baseCatalog, 10).ok);
  assert(applyResidentAction(idle, 'assign', 'platon_bolt', catalog, baseCatalog, 11).ok);
  idle.objects = [];
  const bonuses = calculateResidentBonuses(idle, catalog);
  assert.deepEqual(bonuses.activeResidentIds, [], 'Without the required object an assigned resident idles.');
  assert.equal(bonuses.weaponWearPct, undefined, 'An idle resident gives nothing.');
}

console.log('Kromka base residents check passed: capacity, conflicts, loyalty bonuses, every bonus applied and named, and no party followers.');
