'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const { addChallenge } = require('../src/server/siege-qualification');
const { applyObjective, applyResolutionOnce, consumeRespawnWave, createSiegeEvent, tickSiege } = require('../src/server/siege-resolution');
const root = path.resolve(__dirname, '..');
const config = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/sieges.json'), 'utf8'));
const start = 1_800_000_000_000;
const event = createSiegeEvent({ id: 'siege-test', baseId: 'hydro2', defenderClanId: 'def', startAt: start, roomId: 'clanSiege#hydro2#siege-test' }, config, start - config.announceLeadMs);
assert(addChallenge(event, 'atk', start - config.announceLeadMs, config.pledge).ok);
tickSiege(event, start, config); assert.equal(event.phase, 'relay');
assert(applyObjective(event, { action: 'captureRelay', objectiveId: 'relay_a', clanId: 'atk', characterId: 'a1' }, start + 1000, config).ok);
assert(applyObjective(event, { action: 'captureRelay', objectiveId: 'relay_b', clanId: 'atk', characterId: 'a2' }, start + 2000, config).ok);
assert.equal(event.phase, 'breach');
for (let i = 0; i < 40; i++) assert(applyObjective(event, { action: 'damageGate', clanId: 'atk', characterId: `a${i}` }, start + 3000, config).ok);
assert.equal(event.phase, 'core'); assert.equal(event.gateHp, 0);
assert(applyObjective(event, { action: 'captureCore', clanId: 'atk', characterId: 'a-core' }, start + 4000, config).ok);
tickSiege(event, start + 4000 + config.coreHoldMs, config);
assert.equal(event.status, 'resolved'); assert.equal(event.winnerClanId, 'atk');
const clans = {
  clans: { def: { id: 'def', baseId: 'hydro2', storage: { private_token: 7 } }, atk: { id: 'atk', baseId: '', storage: {} } },
  bases: { hydro2: { id: 'hydro2', ownerClanId: 'def', lastWeeklyBenefitAt: start - 1, benefitCredits: { 'cost:oil': 0.8 }, benefitOrderCooldowns: { order: start + 99999 }, history: [] } }
};
assert(applyResolutionOnce(event, clans, config, event.resolvedAt).captured);
const rewarded = clans.clans.atk.storage.silver;
assert(applyResolutionOnce(event, clans, config, event.resolvedAt + 1).duplicate, 'Resolution must be idempotent.');
assert.equal(clans.clans.atk.storage.silver, rewarded, 'Repeated resolution must not duplicate rewards.');
assert.equal(clans.clans.def.storage.private_token, 7, 'The former owner keeps all personal/clan storage rows.');
assert.equal(clans.bases.hydro2.ownerClanId, 'atk');
assert.equal(clans.bases.hydro2.lastWeeklyBenefitAt, 0, 'New owner must receive a fresh weekly economy cycle.');
assert.deepEqual(clans.bases.hydro2.benefitCredits, {}, 'New owner must not inherit fractional production credits.');
assert.deepEqual(clans.bases.hydro2.benefitOrderCooldowns, {}, 'New owner must not inherit old order cooldowns.');
// На эти правила опирается панель счёта: возрождения общие на сторону, защита
// сбивает перезапись ядра, а повторный запуск её не сдвигает.
{
  const hold = createSiegeEvent({ id: 'siege-hold', baseId: 'hydro2', defenderClanId: 'def', startAt: start, roomId: 'clanSiege#hydro2#siege-hold' }, config, start - config.announceLeadMs);
  assert(addChallenge(hold, 'atk', start - config.announceLeadMs, config.pledge).ok);
  tickSiege(hold, start, config);
  const perSide = Number(config.respawnWavesPerSide || 3);
  for (let left = perSide - 1; left >= 0; left--) {
    const wave = consumeRespawnWave(hold, 'atk', config);
    assert(wave.ok && wave.remaining === left, `A death spends one shared respawn: ${left} left`);
  }
  assert.deepEqual(consumeRespawnWave(hold, 'atk', config), { ok: false, remaining: 0 }, 'An empty side cannot respawn');
  assert(applyObjective(hold, { action: 'captureRelay', objectiveId: 'relay_a', clanId: 'atk', characterId: 'h1' }, start + 1000, config).ok);
  assert(applyObjective(hold, { action: 'captureRelay', objectiveId: 'relay_c', clanId: 'atk', characterId: 'h2' }, start + 2000, config).ok);
  for (let i = 0; i < 40; i++) assert(applyObjective(hold, { action: 'damageGate', clanId: 'atk', characterId: `h-gate-${i}` }, start + 3000, config).ok);
  assert.equal(hold.phase, 'core');
  assert(applyObjective(hold, { action: 'captureCore', clanId: 'atk', characterId: 'h-core-1' }, start + 4000, config).ok);
  assert(applyObjective(hold, { action: 'captureCore', clanId: 'atk', characterId: 'h-core-2' }, start + 9000, config).ok);
  assert.equal(hold.coreHoldStartedAt, start + 4000, 'A repeated capture does not restart the hold');
  assert(applyObjective(hold, { action: 'contestCore', clanId: 'def', characterId: 'd-core' }, start + 10000, config).ok);
  assert.equal(hold.coreOwnerClanId, '', 'The defence clears the rewrite');
  assert.equal(hold.coreHoldStartedAt, 0, 'The hold starts again after a contest');
}

// An accepted defender module changes gate durability, not damage per action.
// Assert gameplay thresholds independently of clanModuleEffects/effectsFor.
function defendedBase(rows) {
  const base = { id: 'hydro2', ownerClanId: 'def', modules: {}, moduleTiers: {} };
  for (const [socket, moduleId, tier] of rows) {
    base.modules[socket] = moduleId;
    base.moduleTiers[socket] = { id: `hydro2:${socket}`, moduleId,
      buildingTierVersion: 1, buildingTier: tier, upgradeMaterials: { metalBar: tier }, upgradeFees: tier * 10 };
  }
  return base;
}

function defendedBreach(base, id, siegeConfig = config) {
  const siege = createSiegeEvent({ id, baseId: base.id, defenderClanId: 'def', defenderBase: base,
    startAt: start, roomId: `clanSiege#hydro2#${id}` }, siegeConfig, start - siegeConfig.announceLeadMs);
  assert(addChallenge(siege, 'atk', start - siegeConfig.announceLeadMs, siegeConfig.pledge).ok);
  tickSiege(siege, start, siegeConfig);
  for (const [index, objectiveId] of ['relay_a', 'relay_b'].entries())
    assert(applyObjective(siege, { action: 'captureRelay', objectiveId, clanId: 'atk', characterId: `relay-${index}` }, start + 1000 + index * 1000, siegeConfig).ok);
  assert.equal(siege.phase, 'breach');
  return siege;
}

function breakDefendedGate(base, expectedHp, id, siegeConfig = config) {
  const siege = defendedBreach(base, id, siegeConfig);
  assert.equal(siege.gateMaxHp, expectedHp, `${id}: authored module tier gate maximum`);
  assert.equal(siege.gateHp, expectedHp, `${id}: initial gate HP`);
  const damage = siegeConfig.gateDamagePerAction;
  const hits = Math.ceil(expectedHp / damage);
  for (let hit = 1; hit <= hits; hit++) {
    const before = siege.gateHp;
    const at = start + 3000 + hit * siegeConfig.objectiveActionCooldownMs;
    assert(applyObjective(siege, { action: 'damageGate', clanId: 'atk', characterId: 'gate-attacker' }, at, siegeConfig).ok);
    assert.equal(before - siege.gateHp, Math.min(damage, before), `${id}: a tier must not alter damage per action`);
    assert.equal(siege.gateHp, Math.max(0, expectedHp - hit * damage), `${id}: exact remaining HP after hit ${hit}`);
    assert.equal(siege.phase, hit === hits ? 'core' : 'breach', `${id}: enter core only on the gate-breaking hit`);
    assert.equal(siege.gateMaxHp, expectedHp, `${id}: damage cannot change the accepted maximum`);
  }
  return siege;
}

const gateTierResults = [];
for (const [moduleId, socket] of [['reinforced_gate', 'gate_left'], ['watch_platform', 'tower_a']]) {
  for (let tier = 1; tier <= 5; tier++) {
    const expectedHp = [1000, 1100, 1200, 1300, 1400][tier - 1];
    const siege = breakDefendedGate(defendedBase([[socket, moduleId, tier]]), expectedHp, `${moduleId}-t${tier}`);
    assert.equal(siege.moduleDefenseMultiplier, [1, 1.1, 1.2, 1.3, 1.4][tier - 1]);
    gateTierResults.push({ moduleId, tier, gateMaxHp: siege.gateMaxHp, hits: expectedHp / config.gateDamagePerAction });
  }
}
const cappedBase = defendedBase([['gate_left', 'reinforced_gate', 5], ['tower_a', 'watch_platform', 5]]);
const capped = breakDefendedGate(cappedBase, 1500, 'two-t5-defense-cap');
assert.equal(capped.moduleDefenseMultiplier, 1.5, 'Stacked defense modules cannot exceed +50% gate HP');
breakDefendedGate(defendedBase([['gate_left', 'reinforced_gate', 2]]), 1102, 'fractional-ceil-gate', { ...config, gateHp: 1001 });

// A saved announced event owns a numeric snapshot. Live upgrades/removal and a
// JSON save/load round trip cannot refill a damaged gate or alter its maximum.
const changingBase = defendedBase([['gate_left', 'reinforced_gate', 2]]);
const announced = defendedBreach(changingBase, 'announced-t2');
assert(applyObjective(announced, { action: 'damageGate', clanId: 'atk', characterId: 'snapshot-attacker' }, start + 4000, config).ok);
assert.equal(announced.gateHp, 1075);
changingBase.moduleTiers.gate_left.buildingTier = 5;
assert.equal(defendedBreach(changingBase, 'newly-announced-t5').gateMaxHp, 1400, 'The live upgrade must affect a new event');
const restarted = JSON.parse(JSON.stringify(announced));
changingBase.modules = {}; changingBase.moduleTiers = {};
assert.equal(restarted.gateMaxHp, 1100); assert.equal(restarted.gateHp, 1075);
assert.equal(restarted.moduleDefenseMultiplier, 1.1);
assert(applyObjective(restarted, { action: 'damageGate', clanId: 'atk', characterId: 'snapshot-attacker' }, start + 5000, config).ok);
assert.equal(restarted.gateHp, 1050); assert.equal(restarted.gateMaxHp, 1100);
for (const wrongBase of [{ ...cappedBase, id: 'another-base' }, { ...cappedBase, ownerClanId: 'another-clan' }]) {
  const ignored = createSiegeEvent({ baseId: 'hydro2', defenderClanId: 'def', defenderBase: wrongBase, startAt: start }, config, start - config.announceLeadMs);
  assert.equal(ignored.gateMaxHp, 1000, 'A different base/owner cannot donate defensive module effects');
}

// Capturing upgraded defenses must revoke the old owner's installed modules
// and their paid tier records, without looting either clan's private storage.
assert(applyObjective(capped, { action: 'captureCore', clanId: 'atk', characterId: 'upgraded-core' }, start + 100000, config).ok);
tickSiege(capped, start + 100000 + config.coreHoldMs, config);
assert.equal(capped.winnerClanId, 'atk');
const upgradedClans = { clans: {
  def: { id: 'def', baseId: 'hydro2', storage: { silver: 53, private_token: 9 } },
  atk: { id: 'atk', baseId: '', storage: { silver: 17, private_token: 4 } }
}, bases: { hydro2: { ...cappedBase, lastWeeklyBenefitAt: start - 1,
  benefitCredits: { 'cost:oil': 0.8 }, benefitOrderCooldowns: { order: start + 99999 }, history: [] } } };
assert(applyResolutionOnce(capped, upgradedClans, config, capped.resolvedAt).captured);
const capturedBase = upgradedClans.bases.hydro2;
assert.equal(capturedBase.ownerClanId, 'atk');
assert.deepEqual(capturedBase.modules, {}); assert.deepEqual(capturedBase.moduleTiers, {});
assert.equal(capturedBase.lastWeeklyBenefitAt, 0);
assert.deepEqual(capturedBase.benefitCredits, {}); assert.deepEqual(capturedBase.benefitOrderCooldowns, {});
assert.deepEqual(upgradedClans.clans.def.storage, { silver: 53, private_token: 9 });
assert.deepEqual(upgradedClans.clans.atk.storage, { silver: 17 + config.reward.winnerSilver, private_token: 4 });
capturedBase.modules.yard = 'field_workshop';
capturedBase.moduleTiers.yard = { id: 'hydro2:yard', moduleId: 'field_workshop', buildingTierVersion: 1, buildingTier: 3,
  upgradeMaterials: { metalBar: 7 }, upgradeFees: 13 };
const adoptedState = JSON.parse(JSON.stringify(upgradedClans));
const paidClaims = JSON.parse(JSON.stringify(capped.rewardClaims));
assert(applyResolutionOnce(capped, upgradedClans, config, capped.resolvedAt + 1).duplicate);
assert.deepEqual(upgradedClans, adoptedState, 'Duplicate resolution cannot wipe new-owner upgrades, append history, loot storage or pay again');
assert.deepEqual(capped.rewardClaims, paidClaims, 'A duplicate cannot create another reward claim');

console.log('Siege module defense cases: ' + JSON.stringify({ tiers: gateTierResults, cappedHp: capped.gateMaxHp,
  fractionalHp: 1102, announcedSnapshotStable: true, upgradedOwnershipResetAndDuplicateStable: true }));
console.log('Siege resolution check passed: default phases/rewards/storage/respawns plus T1-T5 gate defense, exact breach thresholds, snapshot stability and upgraded ownership reset.');
