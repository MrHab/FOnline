#!/usr/bin/env node
'use strict';

// Production onboarding transitions and reward adapters run against the real
// pure modules. Only storage, room geometry and transport are isolated fixtures.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const onboarding = require('../src/server/kromka-onboarding');
const quests = require('../src/server/kromka-quests');
const loadout = require('../src/server/starting-loadout');
const market = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const lootBags = require('../src/server/loot-bags');
const monetaryLedger = require('../src/server/monetary-ledger');
const { loadWorldEconomy } = require('../src/server/world-economy');
const ROOT = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
const read = file => JSON.parse(fs.readFileSync(path.join(ROOT, file), 'utf8'));
const plain = value => JSON.parse(JSON.stringify(value));
const authored = read('data/kromka/onboarding.json');
const questCatalog = read('data/kromka/quests.json');
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const items = require('../src/server/kromka-tiers').readTieredCatalogs(path.join(ROOT, 'data')).itemCatalog.items;
const keys = ['onboarding:completion', 'kromkaQuest:campaign_prologue_twelfth'];
const qty = (inventory, id) => (inventory || []).filter(row => row.id === id)
  .reduce((sum, row) => sum + row.qty, 0);
const functionSource = name => {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, `Production function ${name} is missing`);
  return source.slice(start, source.indexOf('\n}', start) + 2);
};
function fixture(options = {}) {
  const now = 1791980000000;
  const catalog = plain(authored);
  if (options.manufactured !== false) catalog.completionReward.items.push(
    { id: 'rifle', qty: 2 }, { id: 'medkit', qty: 3 });
  const notices = [], steps = [], authoritative = [], transitions = [], writes = [];
  let failWrite = false, transferFailure = '';
  const marketState = market.attachCatalog(market.normalizeState({}, economy.blackMarket), items);
  const record = { id: 'ui_rifle_onboardingfixture_1', baseId: 'rifle', condition: 100,
    loaded: 3, weaponMods: { scope: 'scope_reflex' }, createdAt: now };
  if (options.stock !== false) market.bootstrap(marketState, economy.blackMarket,
    [{ id: 'rifle', qty: 1, records: [record] }, { id: 'medkit', qty: 1 }], 'fixture', now);
  const book = auction.normalizeMarketStore();
  const room = { id: 'intro', locationId: authored.firstMissionLocationId,
    tier: options.tier || 3, mode: options.mode || 'pvpBlack', enemies: new Map() };
  const state = onboarding.initialKromkaOnboarding(catalog, { now, accountCompleted: true });
  Object.assign(state, { phase: 'firstMission', tutorialCompleted: true,
    completedTutorialSteps: catalog.tutorial.steps.map(row => row.id),
    completedMissionSteps: catalog.firstMission.steps.slice(0, -1).map(row => row.id), stepId: 'keys' });
  const player = { id: 'socket', userId: 'user', accountLogin: 'fixture', characterId: 'character',
    locationId: room.locationId, roomId: room.id, x: 0, z: 28, hp: 100, maxHp: 100,
    inventory: options.inventory || [], equipment: { weapon: 'fists' }, xp: 0,
    itemRuntime: {}, itemConditions: {}, weaponRecords: [],
    premium: options.premium !== false, blocked: options.blocked === true,
    kromkaOnboarding: state, kromkaQuestState: quests.initialQuestState(),
    lastVisitedSettlementId: 'settlement' };
  const actor = { id: 'guide', kromkaOnboardingNpcId: 'ambush_guide', hp: 100,
    x: 0, z: 28, dialoguePlayerId: player.id, dialogueFocusUntil: now + 60000 };
  room.enemies.set(actor.id, actor);
  const rooms = new Map([[room.id, room]]), handlers = new Map();
  const saves = { blackMarket: marketState, rewardSettlements: {}, markets: { books: { settlement: book } }, characters: {} };
  saves.monetaryLedger = monetaryLedger.initialize({ total: 0, circulating: 0, frozen: 0 });
  const users = { users: { fixture: { id: 'user', kromkaTutorialCompletedAt: now - 1000 } } };
  const clock = class extends Date { static now() { return now; } };
  const context = vm.createContext({ ...onboarding, ...loadout, Math, Number, String, Object,
    Array, Date: clock, JSON, Map, Set, WeakSet, structuredClone, crypto, console,
    KROMKA_ONBOARDING_CATALOG: catalog, KROMKA_QUEST_CATALOG: plain(questCatalog),
    sanitizeKromkaQuestState: quests.sanitizeQuestState,
    rewardMarket: market, WORLD_ECONOMY: economy, lootBags, monetaryLedger,
    SERVER_ITEM_IDS: new Set(items.map(row => row.id)), SERVER_WEAPONS: {
      rifle: { id: 'rifle', ammoType: 'ammo556' }, pistol: { id: 'pistol', ammoType: 'ammo9' } },
    SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(), rooms, usersDb: users, savesDb: saves,
    serverRewardBudgetPolicyReady: false, serverEconomicMutationFrame: null, SERVER_PENDING_PLAYER_PERSISTENCE: new Set(),
    SERVER_ITEM_BASIS_FRAMES: new WeakMap(),
    players: new Map([[player.id, player]]), socket: { id: player.id, on: (event, callback) => handlers.set(event, callback) },
    serverBaseItemId: id => id,
    sanitizeServerInventorySnapshot: rows => plain(rows || []),
    serverItemStackLimit: id => id === 'silver' ? options.silverLimit || 1000000000 : 1000000000,
    serverBlackMarketStore: () => market.attachCatalog(saves.blackMarket, items),
    serverRoomTier: current => current.tier, roomLocation: current => current,
    locationPvpMode: current => current.mode,
    serverPremiumMultiplier: current => current.premium ? 1.5 : 1,
    ZONE_RUNTIME: { cityOf: id => id === 'settlement' ? { title: 'Ключи' } : null },
    serverAuctionStore: () => book,
    marketCreditShelfItems: auction.creditShelfItems, marketCreditShelfSilver: auction.creditShelfSilver,
    serverLimitItemsByCarry: (current, data, rows) => ({ items: current.blocked ? [] : plain(rows), blocked: current.blocked }),
    serverRestoreWeaponRuntimeRecords: (current, records) => { current.weaponRecords.push(...plain(records)); },
    serverSetPlayerItemCondition: (current, id, value) => { current.itemConditions ||= {}; current.itemConditions[id] = value; },
    serverGrantXp: (current, value, input) => {
      assert.equal(input.premiumApplied, true, 'Reward XP passed through current premium a second time');
      current.xp += value; return { gained: value };
    },
    serverMarkBlackMarketDirty: () => {}, sanitizeCarrySnapshot: () => {},
    publicAuthoritativePlayerState: current => plain(current),
    ensureKromkaOnboardingLocationActors: () => 0, refreshRoomWorldState: () => {}, emitEnemySnapshot: () => {},
    serverInteractionHasLineOfSight: () => true,
    ANOMALY_SYSTEM: { snapshot: () => ({ fields: [{ id: 'twelve-seam-01', active: true }] }) },
    serverPersonalBaseForAccount: () => null, serverKromkaClanForPlayer: () => null,
    serverEnsureCombatState: current => current.serverCombat ||= { weapons: {} },
    serverWeaponState: current => {
      current.serverCombat ||= { weapons: {} };
      return current.serverCombat.weapons.pistol ||= { ammoType: 'ammo9', loaded: 0, condition: 100 };
    },
    persistActivePlayerState: current => {
      assert.equal(notices.length, 0, 'A shelf notice was sent before committing the onboarding transaction');
      assert.equal(steps.length, 0, 'A progress notice was sent before committing the onboarding transaction');
      if (failWrite) throw Error('fixture save failure');
      writes.push(plain({ player: current, saves, users }));
      saves.characters[current.characterId] = plain(current);
      return true;
    },
    persistUsers: () => { assert(writes.length > 0, 'Account completion was saved before the authoritative character transaction'); },
    prepareKromkaOnboardingRoom: (current, transition) => ({ id: transition.locationId, locationId: transition.locationId }),
    transferPlayerToServerRoom: (current, target, transition) => {
      current.roomId = target.id; current.locationId = target.locationId;
      if (transferFailure === 'before') throw Error('fixture pre-commit transfer failure');
      context.persistActivePlayerState(current);
      transition.onPersisted?.(current);
      transitions.push(plain(transition));
      if (transferFailure === 'after') throw Error('fixture post-commit transport failure');
      return true;
    },
    emitKromkaOnboardingState: (current, extra) => steps.push(plain({ state: current.kromkaOnboarding, extra })),
    emitAuthoritativePlayerState: current => authoritative.push(plain(current)),
    io: { to: () => ({ emit: (event, payload) => { notices.push({ event, payload: plain(payload) }); } }) },
    finishCaravanCinematic: () => false
  });
  for (const name of ['serverReplacePlayerInventory', 'serverWithItemBasis', 'serverItemBasisActive',
    'serverInventoryQty', 'serverInventoryAdd', 'serverInventorySetRows', 'serverOwnedItemQty',
    'serverPayMarketProceeds', 'serverQueueEconomicParticipants', 'serverQueueMonetaryRecipient',
    'serverDeliverEconomicRewardItems', 'serverGrantActivityReward', 'serverKromkaQuestById', 'serverKromkaOnboardingActor',
    'accountCompletedKromkaTutorial', 'serverTutorialEquipmentReady', 'serverTutorialSupplyOwnedQty',
    'serverRefreshTutorialSupplies', 'serverRecordMonetaryFlow', 'serverRecordItemFlow',
    'serverTakeTutorialSupplies', 'serverAdvanceKromkaOnboarding'])
    vm.runInContext(functionSource(name), context);
  const start = source.indexOf("  socket.on('kromkaOnboardingAction',");
  const end = source.indexOf('\n  });', start);
  vm.runInContext(source.slice(start, end + '\n  });'.length), context);
  const invoke = data => {
    let result; handlers.get('kromkaOnboardingAction')(data, value => { result = value; });
    assert(result); return result;
  };
  return { context, player, actor, room, catalog, book, saves, users, record,
    notices, steps, authoritative, transitions, writes, invoke, fail: value => { failWrite = value; },
    transferFail: value => { transferFailure = value; } };
}

{
  const f = fixture({ blocked: true, silverLimit: 100, inventory: [{ id: 'silver', qty: 95 }] });
  f.actor.dialogueFocusUntil = 0;
  assert.equal(f.invoke({ action: 'reach_keys', enemyId: f.actor.id }).ok, false);
  f.actor.dialogueFocusUntil = Date.now() + 1e12;
  assert.equal(f.invoke({ action: 'reach_keys', enemyId: 'spoofed-guide', premium: true,
    tier: 5, mode: 'pvpBlack', reward: { silver: 9999999 } }).ok, false);
  assert.equal(f.writes.length, 0);
  const result = f.invoke({ action: 'reach_keys', enemyId: f.actor.id });
  assert.equal(result.ok, true, JSON.stringify(result));
  assert.equal(f.writes.length, 1, 'Completion used more than one character/market commit');
  assert.equal(f.player.kromkaOnboarding.phase, 'complete');
  assert.equal(f.player.locationId, 'settlement');
  assert(f.player.kromkaQuestState.completed.campaign_prologue_twelfth);
  assert(f.player.kromkaQuestState.rewardClaims.includes('quest:campaign_prologue_twelfth'));
  assert(f.player.kromkaQuestState.knownSecrets.includes('caravan_module_targeted'));
  const delivery = result.rewardDelivery;
  assert(delivery?.completion && delivery.prologue, 'Completion did not expose both actual settlements');
  const receipts = keys.map(key => f.saves.blackMarket.receipts[f.saves.rewardSettlements[f.player.characterId][key].eventId]);
  const prologue = f.context.serverKromkaQuestById('campaign_prologue_twelfth').reward;
  const authoredBudgets = [f.catalog.completionReward.marks, prologue.silver];
  const authoredXp = [f.catalog.completionReward.xp, prologue.xp];
  let remainder = 0;
  for (let i = 0; i < receipts.length; i += 1) {
    const budget = Math.floor(authoredBudgets[i] * economy.blackMarket.tierMoney[f.room.tier - 1]
      * economy.blackMarket.dangerMoney[f.room.mode]);
    const funding = Math.floor(budget * economy.blackMarket.treasuryShare + remainder + 1e-9);
    remainder = budget * economy.blackMarket.treasuryShare + remainder - funding;
    const award = receipts[i].awards[0];
    assert.equal(receipts[i].budget, budget);
    assert.equal(award.marks, Math.floor((budget - funding) * 1.5));
    assert.equal(award.xp, Math.floor(authoredXp[i] * economy.blackMarket.tierXp[f.room.tier - 1]
      * economy.blackMarket.dangerXp[f.room.mode] * 1.5));
  }
  const awards = receipts.map(receipt => receipt.awards[0]);
  assert.equal(f.player.xp, awards.reduce((sum, award) => sum + award.xp, 0));
  assert.equal(qty(f.player.inventory, 'silver'), 100);
  assert.equal(f.book.shelves[f.player.characterId].silver,
    awards.reduce((sum, award) => sum + award.marks, 0) - 5);
  const shelf = f.book.shelves[f.player.characterId];
  assert.equal(shelf.items.filter(row => row.itemId === 'rifle').reduce((sum, row) => sum + row.qty, 0), 1);
  assert.deepEqual(plain(shelf.items.find(row => row.itemId === 'rifle').records), [f.record]);
  assert.equal(shelf.items.filter(row => row.itemId === 'medkit').reduce((sum, row) => sum + row.qty, 0), 1);
  assert.equal(market.stockCount(f.saves.blackMarket, 'rifle'), 0);
  assert.equal(market.stockCount(f.saves.blackMarket, 'medkit'), 0);
  assert(f.notices.some(row => row.event === 'systemNotice' && row.payload.text.includes('полке аукциона')));
  assert.equal(f.saves.blackMarket.metrics.activities, 2);
  const before = plain({ player: f.player, saves: f.saves, shelf });
  for (const key of Object.keys(f.saves.blackMarket.receipts)) delete f.saves.blackMarket.receipts[key];
  f.player.premium = false; f.room.tier = 1; f.room.mode = 'peaceful';
  for (const key of keys) assert.equal(f.context.serverGrantActivityReward(f.player,
    { key, baseMarks: 9999, baseXp: 9999, items: [{ id: 'rifle', qty: 2 }] }, f.room).replay, true);
  assert.equal(f.player.xp, before.player.xp);
  assert.deepEqual(plain(f.book.shelves[f.player.characterId]), before.shelf);
  assert.equal(f.saves.blackMarket.metrics.activities, 2, 'Evicted receipt or changed premium paid completion again');
  assert.equal(f.invoke({ action: 'reach_keys', enemyId: f.actor.id }).ok, false);
}
console.log('PASS authoritative final transition, tier/danger/premium once, manufactured stock, exact shelf instances, cap overflow and durable replay guards');

{
  const f = fixture({ stock: false, tier: 1, mode: 'peaceful', premium: false });
  const result = f.invoke({ action: 'reach_keys', enemyId: f.actor.id });
  assert.equal(result.ok, true, JSON.stringify(result));
  assert.equal(qty(f.player.inventory, 'rifle'), 0, 'Empty warehouse minted a manufactured weapon');
  assert.equal(qty(f.player.inventory, 'medkit'), 0, 'Empty warehouse minted supplies');
  assert.equal(qty(f.player.inventory, 'water'), 1, 'Natural authored reward disappeared with manufactured stock');
  assert.equal(f.book.shelves[f.player.characterId]?.items.length || 0, 0);
  assert.equal(f.player.xp, 270);
  assert.equal(qty(f.player.inventory, 'silver'), 100, 'Missing stock became extra compensation cash');
  assert.equal(f.saves.blackMarket.orders.rifle.requested, 2);
  assert.equal(f.saves.blackMarket.orders.medkit.requested, 3);
}

for (const proof of ['completed', 'claim']) {
  const f = fixture({ manufactured: false });
  if (proof === 'completed') f.player.kromkaQuestState.completed.campaign_prologue_twelfth = { completedAt: 1, outcomeId: '' };
  else f.player.kromkaQuestState.rewardClaims.push('quest:campaign_prologue_twelfth');
  const result = f.invoke({ action: 'reach_keys', enemyId: f.actor.id });
  assert.equal(result.ok, true, JSON.stringify(result));
  assert.equal(f.player.kromkaOnboarding.phase, 'complete');
  assert.equal(qty(f.player.inventory, 'silver'), 0, 'Old prologue proof retroactively paid either completion reward');
  assert.equal(qty(f.player.inventory, 'water'), 0);
  assert.equal(f.player.xp, 0);
  assert.equal(f.saves.blackMarket.metrics.activities, 0);
  for (const key of keys) assert.equal(f.saves.rewardSettlements[f.player.characterId][key].sequence, 1);
}
{
  const f = fixture();
  f.player.kromkaOnboarding.phase = 'complete'; f.player.kromkaOnboarding.missionCompleted = true;
  const before = plain(f.player);
  assert.equal(f.invoke({ action: 'reach_keys', enemyId: f.actor.id }).ok, false);
  assert.deepEqual(plain(f.player), before);
  assert.equal(f.writes.length, 0, 'Loading a completed legacy onboarding attempted retroactive payment');
}
console.log('PASS empty warehouse is demand only, natural rewards, and both legacy proofs prevent retroactive completion/prologue payments');

{
  const f = fixture();
  const before = plain({ player: f.player, saves: f.saves, book: f.book });
  f.transferFail('before');
  assert.equal(f.invoke({ action: 'reach_keys', enemyId: f.actor.id }).ok, false);
  assert.deepEqual(plain({ player: f.player, saves: f.saves, book: f.book }), before,
    'Transfer failure before persistence retained paid rewards or changed the live location');
  assert.equal(f.notices.length + f.steps.length + f.authoritative.length + f.transitions.length, 0);
  f.transferFail('after');
  const committed = f.invoke({ action: 'reach_keys', enemyId: f.actor.id });
  assert.equal(committed.ok, true, JSON.stringify(committed));
  assert.equal(committed.transferPending, true);
  assert.equal(f.writes.length, 1);
  assert.equal(f.writes[0].player.locationId, 'settlement', 'Reward commit retained the old onboarding location');
  assert.equal(f.player.kromkaOnboarding.phase, 'complete');
  assert.equal(f.saves.blackMarket.metrics.activities, 2);
  assert(f.saves.rewardSettlements[f.player.characterId][keys[0]]);
  assert.equal(f.invoke({ action: 'reach_keys', enemyId: f.actor.id }).ok, false);
}

{
  const f = fixture({ blocked: true });
  const original = { player: plain(f.player), saves: plain(f.saves), book: plain(f.book) };
  const references = { onboarding: f.player.kromkaOnboarding, inventory: f.player.inventory,
    quest: f.player.kromkaQuestState, market: f.saves.blackMarket,
    claims: f.saves.rewardSettlements, shelves: f.book.shelves };
  f.fail(true);
  const failed = f.invoke({ action: 'reach_keys', enemyId: f.actor.id });
  assert.equal(failed.ok, false);
  assert.deepEqual(plain(f.player), original.player, 'Failed commit changed the live player');
  assert.deepEqual(plain(f.saves), original.saves, 'Failed commit retained money, stock or settlement markers');
  assert.deepEqual(plain(f.book), original.book, 'Failed commit retained shelf rewards');
  assert.equal(f.player.kromkaOnboarding, references.onboarding);
  assert.equal(f.player.inventory, references.inventory);
  assert.equal(f.player.kromkaQuestState, references.quest);
  assert.equal(f.saves.blackMarket, references.market);
  assert.equal(f.saves.rewardSettlements, references.claims);
  assert.equal(f.book.shelves, references.shelves);
  assert.equal(f.notices.length + f.steps.length + f.authoritative.length + f.transitions.length, 0,
    'A failed completion published success or moved the player');
  f.fail(false);
  assert.equal(f.invoke({ action: 'reach_keys', enemyId: f.actor.id }).ok, true);
  assert.equal(f.writes.length, 1);
  assert.equal(f.saves.blackMarket.metrics.activities, 2);
}

{
  const f = fixture({ manufactured: false });
  f.player.locationId = authored.tutorialLocationId; f.player.roomId = f.room.id;
  f.player.kromkaOnboarding = onboarding.initialKromkaOnboarding(f.catalog, { now: Date.now(), accountCompleted: true });
  f.player.inventory = [];
  const before = plain(f.player), state = f.player.kromkaOnboarding, inventory = f.player.inventory;
  f.fail(true);
  const failed = f.invoke({ action: 'skip_tutorial' });
  assert.equal(failed.ok, false);
  assert.deepEqual(plain(f.player), before, 'Failed skip leaked an initial kit or marked the tutorial complete');
  assert.equal(f.player.kromkaOnboarding, state);
  assert.equal(f.player.inventory, inventory);
  assert.equal(f.notices.length + f.steps.length + f.authoritative.length + f.transitions.length, 0);
  f.fail(false);
  const skipped = f.invoke({ action: 'skip_tutorial' });
  assert.equal(skipped.ok, true, JSON.stringify(skipped));
  assert.equal(f.writes.length, 1, 'Skip and kit used separate persistence commits');
  assert.equal(f.player.kromkaOnboarding.phase, 'firstMission');
  assert.equal(qty(f.player.inventory, 'pistol'), 1);
  assert.equal(qty(f.player.inventory, 'ammo9'), 24);
  assert.equal(qty(f.player.inventory, 'silver'), 6);
  assert.equal(f.player.itemConditions.pistol, 55);
  assert.equal(f.player.kromkaOnboarding.evidence.suppliesTaken, 1);
  assert.equal(f.saves.blackMarket.metrics.activities, 0, 'Skipping preparation paid a prologue completion');
}
{
  const f = fixture({ blocked: true, premium: false, tier: 1, mode: 'peaceful' });
  f.context.io = { to: () => ({ emit: () => { throw Error('fixture post-commit notice failure'); } }) };
  const completed = f.invoke({ action: 'reach_keys', enemyId: f.actor.id });
  assert.equal(completed.ok, true, 'A failed shelf notice invalidated an already committed completion');
  assert.equal(f.writes.length, 1);
  assert.equal(f.player.kromkaOnboarding.phase, 'complete');
  assert.equal(f.saves.characters[f.player.characterId].locationId, 'settlement');
  assert(f.book.shelves[f.player.characterId].items.some(row => row.itemId === 'rifle'));
  assert.equal(f.saves.blackMarket.metrics.activities, 2);
  assert.equal(f.invoke({ action: 'reach_keys', enemyId: f.actor.id }).ok, false);
  assert.equal(f.writes.length, 1, 'Retry of the finished step issued rewards again');
}
console.log('Onboarding reward market checks passed: real onboarding/socket adapters, shared-market rewards, one atomic commit, legacy evidence, failure rollback/retry, deferred initial kit and post-commit notice failure.');
