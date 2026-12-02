'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const crypto = require('node:crypto');
const market = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const bags = require('../src/server/loot-bags');
const premium = require('../src/server/premium-rewards');
const { loadWorldEconomy } = require('../src/server/world-economy');
const economy = loadWorldEconomy('data/kromka/economy.json');
const items = require('../src/server/kromka-tiers').readTieredCatalogs('data').itemCatalog.items;
const index = Object.fromEntries(items.map(item => [item.id, item]));
const config = economy.blackMarket;
const plain = value => JSON.parse(JSON.stringify(value));
const state = market.attachCatalog(market.normalizeState({}, config), items);
const record = { id: 'ui_rifle_questreward_1', baseId: 'rifle', condition: 100, loaded: 0,
  weaponMods: { scope: 'scope_reflex' } };
market.bootstrap(state, config, [{ id: 'rifle', qty: 1, records: [record] }, { id: 'medkit', qty: 5 }], 'fixture');
const saves = { blackMarket: state };
const book = auction.normalizeMarketStore();
const room = { id: 'room', locationId: 'settlement', tier: 2, mode: 'pvp' };
const notices = [];
const source = fs.readFileSync('server.js', 'utf8');
function functionSource(name) {
  const start = source.indexOf('function ' + name + '(');
  assert.ok(start >= 0, name);
  return source.slice(start, source.indexOf('\n}', start) + 2);
}
const context = vm.createContext({ console, Object, Number, String, Array, Map, Set, Math, Date, JSON, crypto, structuredClone,
  rewardMarket: market, WORLD_ECONOMY: economy, savesDb: saves, lootBags: bags,
  SERVER_ITEM_IDS: new Set(items.map(item => item.id)), SERVER_WEAPONS: { rifle: { ammoType: 'ammo556' } },
  SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(), rooms: new Map([['room', room]]),
  players: new Map(), serverRewardBudgetPolicyReady: false, serverEconomicMutationFrame: null,
  SERVER_PENDING_PLAYER_PERSISTENCE: new Set(), SERVER_ITEM_BASIS_FRAMES: new WeakMap(),
  serverBaseItemId: id => id, serverBlackMarketStore: () => saves.blackMarket,
  serverRoomTier: value => value.tier, locationPvpMode: value => value.mode, roomLocation: value => value,
  serverPremiumMultiplier: () => 1.5,
  ZONE_RUNTIME: { cityOf: id => id === 'settlement' ? { title: 'Ключи' } : null },
  serverAuctionStore: () => book, marketCreditShelfItems: auction.creditShelfItems,
  serverInventoryQty: (inventory, id) => inventory[id] || 0, serverItemStackLimit: () => 1000000000,
  serverInventoryAdd: (p, id, qty) => { p.inventory[id] = (p.inventory[id] || 0) + qty; },
  serverGrantXp: (p, xp, options) => { assert.equal(options.premiumApplied, true); p.xp += xp; return { gained: xp }; },
  serverOwnedItemQty: (p, id) => p.inventory[id] || 0,
  serverSetPlayerItemCondition: () => {},
  serverRestoreWeaponRuntimeRecords: (p, records) => { p.weaponRecords.push(...plain(records)); return records; },
  serverLimitItemsByCarry: (p, _data, rows) => ({ items: p.blocked ? [] : plain(rows), blocked: !!p.blocked }),
  sanitizeCarrySnapshot: () => {}, serverMarkBlackMarketDirty: () => {},
  io: { to: () => ({ emit: (event, payload) => notices.push({ event, payload: plain(payload) }) }) },
  QUEST_DEFINITIONS: { delivery: { requirements: { items: { ore: 2 } },
    reward: { silver: 100, xp: 100, items: [{ id: 'rifle', qty: 1 }, { id: 'medkit', qty: 2 }] }, unlocks: [] } },
  SERVER_QUEST_NEGOTIATION: {}, sanitizeServerNpcQuestState: value => plain(value),
  serverInventoryHasRequirements: (inventory, required) => Object.entries(required).every(([id, qty]) => (inventory[id] || 0) >= qty),
  sanitizeServerInventorySnapshot: value => plain(value), serverInventorySetRows: (inventory, id, qty) => ({ ...inventory, [id]: qty }),
  serverNpcQuestRewardMultiplier: () => 1, publicAuthoritativePlayerState: p => p, publicEnemy: actor => actor,
  canonicalKromkaFactionId: id => id, sanitizeServerWorldFactionReputation: value => ({ ...value }),
  clamp: (value, min, max) => Math.min(max, Math.max(min, value)),
  persistActivePlayerState: () => {}, emitAuthoritativePlayerState: () => {},
  marketCreditShelfSilver: auction.creditShelfSilver
});
for (const name of ['serverReplacePlayerInventory', 'serverWithItemBasis', 'serverItemBasisActive', 'serverAfterEconomicCommit',
  'serverPayMarketProceeds', 'serverRecordItemFlow', 'serverQueueEconomicParticipants', 'serverQueueMonetaryRecipient',
  'serverDeliverEconomicRewardItems', 'serverGrantActivityReward',
  'performServerNpcQuestAction', 'serverApplyKromkaQuestResult'])
  vm.runInContext(functionSource(name), context);
const player = { id: 'socket', characterId: 'hunter', roomId: 'room', lastVisitedSettlementId: 'settlement',
  inventory: { ore: 2 }, xp: 0, weaponRecords: [], npcQuests: { delivery: 'active' }, blocked: true };
context.players.set(player.id, player);
const actor = { id: 'quest_npc', caps: 0 };
const completed = context.performServerNpcQuestAction(player, actor, { action: 'complete', questId: 'delivery' });
assert.ok(completed.ok, completed.error);
assert.equal(actor.caps, 0, 'quest payment used the NPC trading wallet');
assert.ok(player.inventory.silver > 0 && player.xp > 0);
assert.equal(player.npcQuests.delivery, 'done');
assert.equal(player.inventory.ore, 0);
assert.equal(market.stockCount(saves.blackMarket, 'rifle'), 0);
assert.equal(market.stockCount(saves.blackMarket, 'medkit'), 2, 'Premium quest used exactly 3 real kits');
assert.deepEqual(plain(book.shelves.hunter.items.find(row => row.itemId === 'rifle').records), [record]);
assert.ok(notices.some(row => row.event === 'systemNotice' && row.payload.text.includes('Ключи')));
assert.equal(completed.reward.shelved.filter(row => row.id === 'medkit').reduce((sum, row) => sum + row.qty, 0), 3);
const before = plain({ saves, player, book });
assert.equal(context.serverGrantActivityReward(player, { key: 'npcQuest:delivery', baseMarks: 100, baseXp: 100 }).replay, true);
assert.deepEqual(plain({ saves, player, book }), before, 'grant replay paid or transferred the reward again');
delete saves.blackMarket.receipts[Object.keys(saves.blackMarket.receipts)[0]];
assert.equal(context.serverGrantActivityReward(player, { key: 'npcQuest:delivery', baseMarks: 100 }).replay, true,
  'persistent quest marker depended on the rolling market receipt cache');
const story = { id: 'story_socket', characterId: 'story', roomId: 'room', inventory: {}, xp: 0, weaponRecords: [] };
context.players.set(story.id, story);
const result = { ok: true, state: { completed: { story: {} }, repeatCounts: {} },
  reward: { silver: 100, xp: 100, items: { medkit: 1, ore: 3 }, reputation: 2, unlock: 'magnetic_bolt' } };
context.serverApplyKromkaQuestResult(story, result, { id: 'story', factionId: 'uprava' });
const storyEvent = crypto.createHash('sha256').update('story:kromkaQuest:story:1').digest('hex');
const expectedStory = (id, amount) => amount + premium.bonusQuantity(amount, { lootMultiplier: 1.5,
  eventId: `${storyEvent}:authored`, ownerId: story.characterId, namespace: 'authored-loot', itemId: id });
assert.equal(story.inventory.medkit, expectedStory('medkit', 1)); assert.equal(story.inventory.ore, expectedStory('ore', 3));
assert.equal(story.magneticBoltUnlocked, true); assert.equal(story.worldFactionReputation.uprava, 2);
const storyBefore = plain(story);
context.serverApplyKromkaQuestResult(story, result, { id: 'story', factionId: 'uprava' });
assert.deepEqual(plain(story), storyBefore, 'story replay repeated money/XP/items/reputation');
// The unique detector unlock must originate its two promised units in a fresh
// world. Normal manufactured rewards retain warehouse custody requirements.
const quiet = require('../data/kromka/quests.json').mechanicQuests.find(quest => quest.id === 'side_quiet_squeak');
assert.equal(market.stockCount(saves.blackMarket, 'artifactDetectorMk1'), 0);
assert.equal(market.stockCount(saves.blackMarket, 'artifactContainer'), 0);
const unlockPlayer = { id: 'unlock_socket', characterId: 'unlock', roomId: 'room', inventory: {}, xp: 0, weaponRecords: [] };
context.players.set(unlockPlayer.id, unlockPlayer);
const unlockResult = { ok: true, state: { completed: { [quiet.id]: {} }, repeatCounts: {} }, reward: plain(quiet.reward) };
context.serverApplyKromkaQuestResult(unlockPlayer, unlockResult, quiet);
assert.equal(unlockPlayer.inventory.artifactDetectorMk1, 1, 'Empty warehouse lost the guaranteed Mk1');
assert.equal(unlockPlayer.inventory.artifactContainer, 1, 'Premium multiplied or lost the guaranteed container');
assert.equal(market.stockCount(saves.blackMarket, 'artifactDetectorMk1'), 0);
assert.equal(market.stockCount(saves.blackMarket, 'artifactContainer'), 0);
const unlockBefore = plain({ player: unlockPlayer, saves });
context.serverApplyKromkaQuestResult(unlockPlayer, unlockResult, quiet);
assert.deepEqual(plain({ player: unlockPlayer, saves }), unlockBefore, 'Guaranteed unlock replay issued another package');
const empty = market.attachCatalog(market.normalizeState({}, config), items);
const manufactured = market.drawAuthoredLoot(empty, config,
  [{ id: 'rifle', qty: 1, unique: true }, { id: 'medkit', qty: 1, kind: 'quest' },
    { id: 'rifle', qty: 1, noPremium: true }, { id: 'medkit', qty: 1, storyItem: true }]);
assert.deepEqual(manufactured.loot, [], 'Premium exclusions accidentally bypassed physical warehouse custody');
market.bootstrap(empty, config, [{ id: 'rifle', qty: 1, records: [record] }, { id: 'medkit', qty: 1 }], 'ordinary');
const ordinary = market.drawAuthoredLoot(empty, config, [{ id: 'rifle', qty: 1 }, { id: 'medkit', qty: 1 }]);
assert.equal(ordinary.loot.find(row => row.id === 'rifle').qty, 1);
assert.deepEqual(ordinary.itemRuntimeRecords.rifle, [record]);
assert.equal(ordinary.loot.find(row => row.id === 'medkit').qty, 1);
assert.equal(market.stockCount(empty, 'rifle'), 0); assert.equal(market.stockCount(empty, 'medkit'), 0);
const prepared = market.stageTransaction(saves.blackMarket, ['medkit'], { deferReceipts: true });
market.awardActivity(prepared, config, { eventId: 'abandoned', baseMarks: 10,
  allowGear: false, participants: [{ id: 'test', contribution: 1 }] });
assert.equal(saves.blackMarket.receipts.abandoned, undefined, 'preparing a grant committed its receipt');
const origin = saves.blackMarket;
market.commitTransaction(prepared, origin);
assert.ok(prepared.receipts.abandoned);
market.awardActivity(prepared, config, { eventId: 'next_live', baseMarks: 10,
  allowGear: false, participants: [{ id: 'test', contribution: 1 }] });
assert.ok(prepared.receipts.next_live, 'committing left all future NPC receipts deferred');
console.log('Quest reward market OK: actual NPC/story grant paths, zero trader wallet, tier/danger/premium, warehouse items, durable overflow with instance/mods, one-time marker beyond receipt eviction, natural story items/unlocks/reputation, staged receipt commit.');
