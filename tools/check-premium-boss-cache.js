'use strict';
// Actual authored vault roll -> boss unlock -> NPC reward -> personal delivery.
// Boss lifecycle persistence/transport are snapshots here, not a joint-fault or
// connected-server substitute. Importing the shared fixtures runs no checks.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const market = require('../src/server/reward-market');
const premium = require('../src/server/premium-rewards');
const boss = require('../src/server/world-boss');
const { createNpcFixture } = require('./check-npc-corpse-economy');
const { loadFunctions, plain, items } = require('./check-premium-reward-delivery');
const location = require('../data/locations/coreLabCenterReactor.json');
const definitions = location.containers.filter(row => row.bossLoot);
const qty = (rows, id) => (rows || []).filter(row => row.id === id).reduce((n, row) => n + row.qty, 0);
const f = createNpcFixture(), c = f.context, now = Date.now();
let persisted;
const room = { ...f.room, id: 'boss_fixture', locationId: location.id,
  worldBossState: { bossId: 'zeroCustodian', phase: 'defeated', defeatedAt: now,
    reward: { unlockedAt: 0, claimed: [] } },
  containers: new Map(definitions.map((def, index) => [`vault_${index}`, {
    id: `vault_${index}`, defId: def.id, x: 0, z: 0, locked: true, terminalLocked: true, loot: [] }])) };
Object.assign(c, { ECONOMY_RULES: { randomLootTables: false }, roomLocation: () => location,
  bossRewardPending: boss.bossRewardPending, noteBossRewardUnlocked: boss.noteBossRewardUnlocked,
  serverPersistWorldBoss: state => { persisted = plain(state); },
  refreshRoomWorldState: () => {}, emitWorldContainersSnapshot: () => {},
  persistActivePlayerStates: payees => assert(payees.every(row => f.payees.includes(row))) });
loadFunctions(c, ['rollWorldContainerLootServer', 'serverUnlockBossContainers']);
const source = { maxHp: 100, x: 0, z: 0, rewardContributions: {
  a: { damage: 50, at: now }, b: { damage: 50, at: now } } };
assert.equal(c.serverUnlockBossContainers(room, 'zeroCustodian', { rewardSource: source }), 2);
let extraTotal = 0;
for (const [index, def] of definitions.entries()) {
  const key = crypto.createHash('sha256').update(`zeroCustodian:${now}:${def.id}`).digest('hex');
  const receipt = f.state.receipts[`npc_${key}`];
  assert(receipt, 'Boss unlock did not settle its authored cache identity');
  const award = receipt.awards.find(row => row.id === 'b');
  const expected = premium.bonusLootRows(def.loot, { eventId: `npc_${key}`, ownerId: 'b',
    namespace: 'activity-authored', lootMultiplier: 1.5, share: .5, participation: 1 },
  id => items.find(row => row.id === id));
  assert.deepEqual(plain(award.bonusLoot.loot), expected);
  extraTotal += expected.reduce((n, row) => n + row.qty, 0);
  assert.equal(receipt.awards.find(row => row.id === 'a').bonusLoot.loot.length, 0);
  const content = room.worldBossState.reward.contents[def.id];
  assert.deepEqual(plain(content.loot), def.loot, 'Shared base chest was amplified by premium participant or reduced by it');
  assert.deepEqual(plain(room.containers.get(`vault_${index}`).loot), def.loot);
  assert.equal(room.containers.get(`vault_${index}`).locked, false);
}
// Compare actual deliveries and world accounting against both immutable cache
// receipts. The shared original quantities remain a separate physical owner.
for (const id of new Set(definitions.flatMap(def => def.loot.map(row => row.id)))) {
  const base = definitions.reduce((n, def) => n + qty(def.loot, id), 0);
  const extra = Object.values(f.state.receipts).reduce((n, receipt) => n + qty(receipt.awards.find(row => row.id === 'b').bonusLoot.loot, id), 0);
  assert.equal(qty(f.payees[1].inventory, id), extra);
  assert.equal(qty(f.payees[0].inventory, id), 0);
  assert.equal(f.state.itemFlows.byItem[id].world, base + extra, `${id}: base or bonus world output duplicated`);
}
assert(extraTotal > 0, 'Fixture did not exercise a deterministic whole-unit premium bonus');
const before = JSON.stringify({ state: f.state, players: f.payees, persisted });
f.payees[1].premium = false;
c.serverUnlockBossContainers(room, 'zeroCustodian', { rewardSource: source });
assert.equal(JSON.stringify({ state: f.state, players: f.payees.map(row => ({ ...row, ...(row.characterId === 'b' ? { premium: true } : {}) })), persisted }), before);
const saved = plain(f.state), restored = market.attachCatalog(market.normalizeState(saved, c.WORLD_ECONOMY.blackMarket), items);
c.serverBlackMarketStore = () => restored;
room.worldBossState = plain(persisted);
for (const container of room.containers.values()) { container.loot = []; container.locked = true; }
const stock = JSON.stringify(restored.stock), metrics = JSON.stringify(restored.metrics), payees = JSON.stringify(f.payees);
c.serverUnlockBossContainers(room, 'zeroCustodian', { onlyPending: true });
assert.equal(JSON.stringify(restored.stock), stock); assert.equal(JSON.stringify(restored.metrics), metrics);
assert.equal(JSON.stringify(f.payees), payees);
for (const [index, def] of definitions.entries()) assert.deepEqual(plain(room.containers.get(`vault_${index}`).loot), def.loot);
console.log(`Premium boss cache OK: actual two authored vault hooks, original shared rows unchanged, deterministic personal extra ${extraTotal} units, contribution once, world flow once, replay/subscription expiry and restored cached contents without redraw. Persistence boundary is an isolated snapshot; no new network or injected-journal coverage claimed.`);
