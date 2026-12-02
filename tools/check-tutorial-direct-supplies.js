#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const loadout = require('../src/server/starting-loadout');
const onboarding = require('../src/server/kromka-onboarding');
const monetaryLedger = require('../src/server/monetary-ledger');
const catalog = require('../data/kromka/onboarding.json');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const clone = value => JSON.parse(JSON.stringify(value));
const qty = (rows, id) => (rows || []).filter(row => row.id === id).reduce((sum, row) => sum + row.qty, 0);

function fixture() {
  const state = onboarding.initialKromkaOnboarding(catalog);
  state.completedTutorialSteps = ['contract', 'inspection']; state.stepId = 'equipment';
  const player = { id: 'socket', userId: 'account', characterId: 'character', roomId: 'yard', locationId: 'tutorialCaravanYard',
    hp: 100, x: -12, z: 2, inventory: [], equipment: { weapon: 'fists' }, kromkaOnboarding: state };
  const actor = { id: 'gleb', hp: 100, x: -12, z: 2, kromkaOnboardingNpcId: 'yard_quartermaster',
    dialoguePlayerId: player.id, dialogueFocusUntil: Date.now() + 60000 };
  const room = { enemies: new Map([[actor.id, actor]]), lootBags: new Map() };
  const stores = { base: {}, clan: {} };
  const savesDb = { monetaryLedger: monetaryLedger.initialize({ total: 0, circulating: 0, frozen: 0 }) };
  let failSave = false, writes = 0;
  const context = vm.createContext({ ...loadout, Math, Number, String, Object, Array, Date, JSON, Map, savesDb, monetaryLedger,
    KROMKA_ONBOARDING_CATALOG: catalog, SERVER_ITEM_IDS: new Set(loadout.buildTutorialSupplies().map(row => row.id)),
    SERVER_WEAPONS: { pistol: { id: 'pistol', ammoType: 'ammo9' } }, KROMKA_ARTIFACT_INDEXES: { byItem: {} },
    VALID_EQUIPMENT: { weapon: true, armor: true, boots: true }, rooms: new Map([['yard', room]]),
    serverBaseItemId: id => String(id || ''), serverInventoryQty: qty,
    serverReplacePlayerInventory: (p, rows) => { p.inventory = rows; return rows; },
    serverPlayerUseTelemetryId: () => 'fixture-use', serverRecordRewardTelemetry: () => false,
    sanitizeServerInventorySnapshot: rows => (rows || []).map(row => ({ ...row })), serverItemStackLimit: () => 1e9,
    serverInventoryWeightWithEquipment: () => 0, serverCarryCapacityAfterRuntimeRemovals: () => 35,
    serverPersonalBaseForAccount: () => ({ inventory: stores.base }), serverKromkaClanForPlayer: () => ({ storage: stores.clan }),
    serverEnsureCombatState: p => p.serverCombat ||= { weapons: {} },
    ensureKromkaOnboardingLocationActors() {}, roomLocation: () => ({ id: 'tutorialCaravanYard' }),
    serverInteractionHasLineOfSight: () => true,
    serverLimitItemsByCarry: (_p, _data, rows) => ({ items: rows.map(row => ({ ...row })) }),
    serverSetPlayerItemCondition: (p, id, value) => { p.itemConditions[id] = value; },
    serverWeaponState: p => { p.serverCombat ||= { weapons: {} }; return p.serverCombat.weapons.pistol ||= { ammoType: 'ammo9', loaded: 0 }; },
    serverRecordItemFlow() {}, serverActiveWeaponId: () => 'fists',
    persistActivePlayerState: () => { if (failSave) throw new Error('injected save failure'); writes++; return true; },
    emitKromkaOnboardingState() {}, emitAuthoritativePlayerState() {}, publicAuthoritativePlayerState: clone
  });
  for (const name of ['serverInventoryAdd', 'serverInventoryRemove', 'serverInventorySetRows', 'serverOwnedItemQty', 'serverConsumeOwnedItem', 'serverKromkaOnboardingActor',
    'serverTutorialSupplyOwnedQty', 'serverRefreshTutorialSupplies', 'serverRecordMonetaryFlow', 'serverTakeTutorialSupplies', 'serverValidateWeaponRuntimeRemoval']) {
    const start = source.indexOf(`function ${name}(`);
    assert(start >= 0, `Real handler ${name} missing`);
    vm.runInContext(source.slice(start, source.indexOf('\n}', start) + 2), context);
  }
  const tradeStart = source.indexOf('function serverTradeInventoryAfter(');
  vm.runInContext(source.slice(tradeStart, source.indexOf('\n}', tradeStart) + 2), context);
  return { context, player, actor, room, stores, savesDb, failSave: value => { failSave = value; }, writes: () => writes };
}

{
  const f = fixture(), p = f.player;
  p.x = 30;
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).ok, false, 'Remote dialogue issued kit');
  p.x = -12; f.actor.dialogueFocusUntil = 0;
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).ok, false, 'Expired conversation issued kit');
  f.actor.dialogueFocusUntil = Date.now() + 60000;
  assert.equal(f.context.serverRefreshTutorialSupplies(p, { ...f.actor }).ok, false, 'Spoofed NPC object issued kit');
  p.kromkaOnboarding.stepId = 'contract';
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0, 'Wrong lesson issued kit');
  p.kromkaOnboarding.stepId = 'equipment';
  const given = f.context.serverRefreshTutorialSupplies(p, f.actor);
  assert.equal(given.ok, true); assert.equal(given.issued.length, 11);
  assert.equal(qty(p.inventory, 'pistol'), 1); assert.equal(qty(p.inventory, 'ammo9'), 24);
  assert.equal(qty(p.inventory, 'silver'), 6); assert.equal(p.equipment.weapon, 'fists', 'Gleb equipped without a player request');
  assert.equal(f.savesDb.monetaryLedger.totals.issued, 6);
  assert.equal(p.itemConditions.pistol, 55); assert.equal(p.kromkaOnboarding.evidence.suppliesTaken, 1);
  const before = clone(p.inventory), writes = f.writes();
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0);
  assert.deepEqual(clone(p.inventory), before); assert.equal(f.writes(), writes, 'Replay rewrote or duplicated kit');
  assert.equal(f.savesDb.monetaryLedger.totals.issued, 6, 'Replay reissued starter cash');
  assert.equal(f.context.serverValidateWeaponRuntimeRemoval(p, { id: 'ammo9', qty: 1 }).ok, false);
  assert.equal(f.context.serverValidateWeaponRuntimeRemoval(p, { id: 'medkit', qty: 1 }).ok, false);
  assert.equal(f.context.serverTradeInventoryAfter(p, [{ id: 'ammo9', qty: 1 }], []).ok, false, 'Previously staged player offer exported practice ammunition');
  assert.equal(f.context.serverConsumeOwnedItem(p, 'medkit', 1), true, 'Transfer guard blocked real treatment');
  assert.equal(p.kromkaOnboarding.practiceSpent.medkit, 1);
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0, 'Remaining medkit caused refill');
  f.context.serverConsumeOwnedItem(p, 'medkit', 1);
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.find(row => row.id === 'medkit').qty, 2);
  p.kromkaOnboarding.evidence.npcHealed = 1;
  f.context.serverConsumeOwnedItem(p, 'medkit', 2);
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0, 'Finished treatment refilled medicine');

  p.inventory = p.inventory.filter(row => row.id !== 'ammo9');
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0, 'Unproven missing ammunition caused refill');
  loadout.recordTutorialPracticeConsumption(p, 'ammo9', 24);
  f.stores.base.ammo9 = 1;
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0, 'Legacy stored ammunition caused refill');
  delete f.stores.base.ammo9;
  p.serverCombat.weapons.pistol.loaded = 1;
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0, 'Loaded magazine caused refill');
  p.serverCombat.weapons.pistol.loaded = 0;
  for (let i = 0; i < 2; i++) {
    assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.find(row => row.id === 'ammo9').qty, 24);
    p.inventory = p.inventory.filter(row => row.id !== 'ammo9');
    loadout.recordTutorialPracticeConsumption(p, 'ammo9', 24);
  }
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0, 'Recovery exceeded finite author budget');
  p.kromkaOnboarding.phase = 'firstMission';
  assert.equal(f.context.serverValidateWeaponRuntimeRemoval(p, { id: 'medkit', qty: 1 }).ok, true, 'Practice restriction survived departure');
  p.inventory.push({ id: 'medkit', qty: 1 });
  assert.equal(f.context.serverTradeInventoryAfter(p, [{ id: 'medkit', qty: 1 }], []).ok, true, 'Normal post-tutorial exchange remained blocked');
}
{
  const f = fixture(), before = clone(f.player);
  f.failSave(true);
  assert.equal(f.context.serverRefreshTutorialSupplies(f.player, f.actor).ok, false);
  assert.deepEqual(clone(f.player), before, 'Failed save retained issued goods/evidence');
  assert.equal(f.savesDb.monetaryLedger.totals.issued, 0, 'Failed issue retained ledger entry');
  f.failSave(false);
  assert.equal(f.context.serverRefreshTutorialSupplies(f.player, f.actor).issued.length, 11);
  assert.equal(f.savesDb.monetaryLedger.totals.issued, 6);
}
{
  const f = fixture(), p = f.player;
  p.kromkaOnboarding.issuedSupplies = Object.fromEntries(loadout.buildTutorialSupplies(p).map(row => [row.id, row.qty]));
  p.kromkaOnboarding.evidence.suppliesTaken = 1;
  const legacy = f.context.serverRefreshTutorialSupplies(p, f.actor);
  assert.deepEqual(clone(legacy.issued), [{ id: 'ammo9', qty: 24 }, { id: 'medkit', qty: 2 }]);
  assert.equal(p.kromkaOnboarding.practiceLegacyAllowance.ammo9, 24);
  assert.equal(p.kromkaOnboarding.practiceSpent.ammo9, undefined, 'Historical allowance masqueraded as real consumption');
  p.inventory = [];
  assert.equal(f.context.serverRefreshTutorialSupplies(p, f.actor).issued.length, 0, 'Legacy exception repeated without new practice');
  const restored = onboarding.sanitizeKromkaOnboarding(clone(p.kromkaOnboarding), catalog);
  assert.equal(restored.supplyGrantVersion, 1);
  assert.equal(restored.practiceLegacyAllowance.ammo9, 24);
  assert.equal(restored.issuedSupplies.ammo9, 48);
}
console.log('Direct tutorial supplies OK: real actor distance/focus/identity/phase, manual equipment, exact once-only kit, durable quantities, treatment allowed, export blocked, loaded/stored stock, proven finite recovery, explicit one-time legacy allowance and write-failure rollback.');
