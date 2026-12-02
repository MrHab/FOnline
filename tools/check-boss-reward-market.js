'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const crypto = require('node:crypto');
const market = require('../src/server/reward-market');
const ledger = require('../src/server/monetary-ledger');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const { normalizeMarketStore, creditShelfSilver } = require('../src/server/faction-market');
const boss = require('../src/server/world-boss');
const bags = require('../src/server/loot-bags');
const { loadWorldEconomy } = require('../src/server/world-economy');
const economy = loadWorldEconomy('data/kromka/economy.json');
const items = require('../src/server/kromka-tiers').readTieredCatalogs('data').itemCatalog.items;
const index = Object.fromEntries(items.map(item => [item.id, item]));
const book = market.attachCatalog(market.normalizeState({}, economy.blackMarket), items);
const record = { id: 'ui_rifle_bossreward_1', baseId: 'rifle', condition: 100,
  loaded: 0, weaponMods: { scope: 'scope_reflex' } };
market.bootstrap(book, economy.blackMarket, [{ id: 'rifle', qty: 1, records: [record] },
  { id: 'medkit', qty: 2 }], 'test');
const player = { id: 'socket', characterId: 'hunter', x: 0, z: 0, inventory: {}, xp: 0 };
const template = { id: 'reward', bossLoot: 'zero', loot: [{ id: 'rifle', qty: 2 },
  { id: 'medkit', qty: 2 }, { id: 'ore', qty: 3 }, { id: 'silver', qty: 100 }] };
const definition = { containers: [template] };
const createRoom = state => ({ tier: 2, mode: 'pvp', definition, rng: () => .99,
  worldBossState: state, containers: new Map([['reward', { id: 'reward', defId: 'reward', x: 0, z: 0 }]]) });
const state = boss.createBossState({ id: 'zero' }, [], boss.DEFAULT_RULES, 1000);
boss.noteBossDefeated(state, boss.DEFAULT_RULES, 1100);
let saved, committed;
const source = fs.readFileSync('server.js', 'utf8');
function functionSource(name) {
  const start = source.indexOf('function ' + name + '(');
  assert.ok(start >= 0, name);
  return source.slice(start, source.indexOf('\n}', start) + 2);
}
const plain = value => JSON.parse(JSON.stringify(value));
const context = vm.createContext({ console, Object, Number, String, Array, Map, Set, Math, Date, JSON, crypto,
  npcItemProvenance,
  serverEconomicMutationFrame: null,
  SERVER_PENDING_PLAYER_PERSISTENCE: new Set(),
  monetaryLedger: ledger, savesDb: { monetaryLedger: ledger.initialize({ total: 0, circulating: 0, frozen: 0 }, {}, 0) },
  WASTELAND_SIM: { state: () => ({ sites: {}, parties: {}, worldZones: [] }) },
  ZONE_RUNTIME: { cityOf: id => id === 'settlement' }, serverAuctionStore: () => normalizeMarketStore(null),
  marketCreditShelfSilver: creditShelfSilver, serverItemStackLimit: id => index[id]?.stackLimit || 9999,
  serverInventoryQty: (rows, id) => rows[id] || 0,
  rewardMarket: market, WORLD_ECONOMY: economy, KROMKA_ITEM_INDEXES: { byId: index },
  players: new Map([[player.id, player]]), livePlayersInRoom: () => [player],
  serverBlackMarketStore: () => book, serverBlackMarketItemPrice: id => index[id]?.basePrice || 0,
  roomLocation: room => room.definition, serverRoomTier: room => room.tier,
  locationPvpMode: () => 'pvp', serverNpcIsNaturalCreature: () => false,
  serverPremiumMultiplier: () => 1.5,
  serverInventoryMergeRows: (a, b) => a.concat(b),
  serverInventoryAdd: (p, id, qty) => { p.inventory[id] = (p.inventory[id] || 0) + qty; },
  serverGrantXp: (p, xp) => { p.xp += xp; },
  publicAuthoritativePlayerState: p => p, io: { to: () => ({ emit: () => {} }) },
  serverMarkBlackMarketDirty: () => {}, refreshRoomWorldState: () => {}, emitWorldContainersSnapshot: () => {},
  rollWorldContainerLootServer: (_room, def) => plain(def.loot),
  bossRewardPending: boss.bossRewardPending, noteBossRewardUnlocked: boss.noteBossRewardUnlocked,
  noteBossRewardClaimed: boss.noteBossRewardClaimed,
  serverPersistWorldBoss: value => { saved = boss.persistedBossState(value); },
  persistActivePlayerStates: recipients => { committed = plain({ recipients, saved, book }); }
});
for (const name of ['serverQueueEconomicParticipants', 'serverQueueMonetaryRecipient', 'serverAfterEconomicCommit', 'serverRecordMonetaryFlow', 'serverPayMarketProceeds', 'serverNpcWalletMarks',
  'serverNpcRewardSupplyItem',
  'serverNpcWalletCustody', 'serverBurnNpcRewardWallet', 'serverSettleNpcReward', 'serverUnlockBossContainers', 'serverNoteBossRewardTaken'])
  vm.runInContext(functionSource(name), context);
const room = createRoom(state);
const enemy = { x: 0, z: 0, maxHp: 100,
  rewardContributions: { hunter: { damage: 100, at: Date.now() } } };
assert.equal(context.serverUnlockBossContainers(room, 'zero', { rewardSource: enemy }), 1);
const container = room.containers.get('reward');
assert.equal(container.loot.find(row => row.id === 'rifle').qty, 1, 'boss manufactured missing equipment');
assert.equal(container.loot.find(row => row.id === 'ore').qty, 3, 'natural materials were removed');
assert.equal(container.loot.find(row => row.id === 'medkit').qty, 2);
assert.ok(!container.loot.some(row => row.id === 'silver'), 'cash remained available to multiply on looting');
assert.deepEqual(plain(container.itemRuntimeRecords.rifle), [record]);
assert.equal(book.stock.rifle, undefined); assert.equal(book.stock.medkit, undefined);
assert.ok(committed.saved.reward.contents.reward.itemRuntimeRecords.rifle.length === 1,
  'player payment committed before persistent warehouse contents');
const before = plain({ inventory: player.inventory, xp: player.xp, book });
const restore = () => createRoom(boss.applyPersistedBossState(boss.createBossState({ id: 'zero' }), saved, 1200));
const restarted = restore();
assert.equal(context.serverUnlockBossContainers(restarted, 'zero', { onlyPending: true }), 1);
assert.deepEqual(plain({ inventory: player.inventory, xp: player.xp, book }), before,
  'restart consumed more supplies or paid the reward again');
assert.deepEqual(plain(restarted.containers.get('reward').itemRuntimeRecords.rifle), [record]);
const partial = restarted.containers.get('reward');
assert.deepEqual(bags.takeLootBagRecords(partial, 'rifle', 1), [record]);
partial.loot = partial.loot.filter(row => row.id !== 'rifle');
context.serverNoteBossRewardTaken(restarted, partial);
assert.equal(saved.reward.claimed.length, 0, 'partial loot discarded remaining boss rewards');
const partialRestart = restore();
context.serverUnlockBossContainers(partialRestart, 'zero', { onlyPending: true });
assert.ok(!partialRestart.containers.get('reward').loot.some(row => row.id === 'rifle'));
assert.equal(partialRestart.containers.get('reward').loot.find(row => row.id === 'medkit').qty, 2);
partialRestart.containers.get('reward').loot = [];
context.serverNoteBossRewardTaken(partialRestart, partialRestart.containers.get('reward'));
assert.deepEqual(saved.reward.claimed, ['reward']);
assert.equal(context.serverUnlockBossContainers(restore(), 'zero', { onlyPending: true }), 0);
console.log('Boss reward market OK: actual server unlock/take functions use warehouse instances and supplies, preserve natural loot, settle cash once, commit contents with payment, and restore partial loot without duplication.');
