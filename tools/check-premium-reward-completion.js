#!/usr/bin/env node
'use strict';
// Real reward adapters, stock/draw modules, inventory basis and temp joint
// journal. Geometry, carry capacity and XP presentation are fixture inputs.
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const rewardMarket = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const groups = require('../src/server/activity-reward-groups');
const exploration = require('../src/server/exploration-caches');
const lootBags = require('../src/server/loot-bags');
const integrity = require('../src/server/world-party-integrity');
const onboarding = require('../src/server/kromka-onboarding');
const quests = require('../src/server/kromka-quests');
const { accountFor: sinAccountFor } = require('../src/server/account-sin');
const { fixture: pveRuntime, production } = require('./check-pve-balance-completion');
const { runtime: activityRuntime, restart: restartActivity } = require('./check-activity-item-basis');
const copy = value => JSON.parse(JSON.stringify(value));
const qty = (c, p, id) => c.serverInventoryQty(p.inventory, id);

function premiumQuest() {
  const r = activityRuntime({ weaponReward: true }); let reboot;
  try {
    const { c, p } = r; r.seed(); c.serverPremiumMultiplier = () => 1.5;
    rewardMarket.bootstrap(r.savesDb.blackMarket, c.WORLD_ECONOMY.blackMarket, [
      { id: 'medkit', qty: 2 }, { id: 'pistol', qty: 2, records: [
        { id: 'ui_pistol_premium_2', baseId: 'pistol', loaded: 3, condition: 100 },
        { id: 'ui_pistol_premium_3', baseId: 'pistol', loaded: 4, condition: 100 } ] }
    ], 'premium-quest-extra');
    const oldBook = r.savesDb.blackMarket, prior = copy(oldBook);
    const input = { key: 'premium-whole-quest', tier: 1, baseMarks: 100,
      items: [{ id: 'medkit', qty: 2 }, { id: 'pistol', qty: 2 }, { id: 'water', qty: 4 },
        { id: 'scrap', qty: 1, unique: true }, { id: 'scrap', qty: 1 }] };
    let result;
    c.serverRunWorldEconomicMutation([p], () => {
      c.serverSyncMonetaryLedger([p], true); result = c.serverGrantActivityReward(p, input);
      c.persistActivePlayerState(p);
    });
    assert.equal(result.replay, false);
    assert.equal(qty(c, p, 'medkit'), 3); assert.equal(qty(c, p, 'pistol'), 3);
    assert.equal(qty(c, p, 'water'), 6); assert.equal(qty(c, p, 'scrap'), 2, 'A flagged story row was multiplied after SKU aggregation');
    for (const id of ['ui_pistol_reward_1', 'ui_pistol_premium_2', 'ui_pistol_premium_3']) assert(p.serverCombat.weapons[id]);
    assert.equal(r.goods('ammo9').qty, 3); assert.equal(r.own().pending.usedQty, 0);
    assert.equal(r.goods('medkit'), undefined); assert.equal(r.goods('pistol'), undefined);
    assert.deepEqual(copy(oldBook), prior, 'Premium grant mutated accepted book');
    const saved = r.read('saves'), after = copy(p), flow = copy(r.savesDb.blackMarket.itemFlows);
    c.serverPremiumMultiplier = () => 1;
    assert(c.serverGrantActivityReward(p, input).replay); assert.deepEqual(copy(p), after);
    assert.deepEqual(copy(r.savesDb.blackMarket.itemFlows), flow);
    reboot = restartActivity(saved); assert(reboot.c.serverGrantActivityReward(reboot.p, input).replay);
    assert.equal(reboot.qty('medkit'), 3); assert.equal(reboot.qty('pistol'), 3); assert.equal(reboot.goods('ammo9').qty, 3);
  } finally { reboot?.cleanup(); r.cleanup(); }
}

function offlineCompletion(stage = '') {
  const r = pveRuntime();
  try {
    const { c } = r;
    c.savesDb.accounts.user_one.premiumUntil = r.now + 60000;
    c.SERVER_WEAPONS.pistol = { ammoType: 'ammo9', magSize: 8 };
    const records = [
      { id: 'ui_pistol_offline_1', baseId: 'pistol', loaded: 3, condition: 37 },
      { id: 'ui_pistol_offline_2', baseId: 'pistol', loaded: 4, condition: 64 } ];
    rewardMarket.bootstrap(c.savesDb.blackMarket, c.WORLD_ECONOMY.blackMarket,
      [{ id: 'pistol', qty: 2, records }, { id: 'metalArmor', qty: 2 }], 'premium-completion');
    c.savesDb.blackMarket.stock.pistol.forEach((lot, index) => { lot.c = records[index].condition; });
    c.savesDb.blackMarket.stock.metalArmor = [{ qty: 1, c: 37, t: r.now }, { qty: 1, c: 64, t: r.now }];
    c.persistSaves({ audit: true });
    const beforeDisk = r.read('saves'), oldBook = c.savesDb.blackMarket, before = copy(oldBook);
    const input = { eventId: `premium-completion-${stage || 'ok'}`, now: r.now, baseMarks: 100,
      contributions: { char_alt: 1, char_offline: 1, char_two: 1 },
      premiumLoot: [{ id: 'water', qty: 18 }, { id: 'pistol', qty: 6 }, { id: 'metalArmor', qty: 6 }] };
    const complete = () => c.serverRunWorldEconomicMutation([], () => {
      const result = c.serverSettlePveBalance(r.room, input);
      r.world.sites.fixture.stockpile.water += 1; r.sim.save(true); return result;
    });
    if (stage) r.fault(stage, true);
    if (stage === 'before-journal') { assert.throws(complete, /before-journal/); assert.deepEqual(r.read('saves'), beforeDisk); }
    else { complete(); if (stage) assert(r.store.needsRecovery()); }
    const group = c.savesDb.activityRewardGroups[input.eventId];
    assert.deepEqual(copy(oldBook), before, 'Completion mutated old accepted book');
    for (const id of ['char_alt', 'char_offline']) {
      const award = group.awards[id]; assert(award.paidAt > 0); assert.equal(award.lootMultiplier, 1.5);
      assert.deepEqual(award.bonusLoot.loot, [{ id: 'water', qty: 3 }, { id: 'pistol', qty: 1 }, { id: 'metalArmor', qty: 1 }]);
      const shelf = auction.shelfFor(c.savesDb.market, id);
      assert.equal(shelf.items.find(row => row.itemId === 'water').qty, 1, 'Delivery keeps each physical arrival');
      assert.equal(shelf.items.filter(row => row.itemId === 'water').length, 3);
      const armor = shelf.items.find(row => row.itemId === 'metalArmor');
      assert.equal(armor.condition, award.bonusLoot.itemConditions.metalArmor[0]);
      assert([37, 64].includes(armor.condition));
      assert.deepEqual(copy(shelf.items.find(row => row.itemId === 'pistol').records), copy(award.bonusLoot.itemRuntimeRecords.pistol));
    }
    assert.equal(group.awards.char_two.bonusLoot.loot.length, 0);
    assert.equal(c.serverInventoryQty(r.player.inventory, 'pistol'), 0, 'Online alternate character received another character\'s items');
    assert.equal(c.serverInventoryQty(r.idle.inventory, 'water'), 0);
    r.clearFault(); c.persistSaves({ audit: true });
    const saved = r.read('saves');
    assert.deepEqual(saved.activityRewardGroups[input.eventId], copy(group));
    assert.equal(r.read('world').sites.fixture.stockpile.water, 11);
    const shelves = copy(saved.market.shelves), metrics = copy(saved.blackMarket.metrics), flows = copy(saved.blackMarket.itemFlows);
    r.restart(); c.savesDb.accounts.user_one.premiumUntil = c.savesDb.accounts.user_offline.premiumUntil = 0;
    c.savesDb.accounts.user_two.premiumUntil = r.now + 60000;
    c.savesDb.blackMarket.receipts = {};
    assert.deepEqual(copy(c.savesDb.blackMarket.itemFlows.byItem), flows.byItem);
    const restartedFlows = copy(c.savesDb.blackMarket.itemFlows);
    c.serverSettlePveBalance(r.room, input);
    assert.deepEqual(copy(c.savesDb.market.shelves), shelves); assert.deepEqual(copy(c.savesDb.blackMarket.metrics), metrics);
    assert.deepEqual(copy(c.savesDb.blackMarket.itemFlows), restartedFlows);
  } finally { r.cleanup(); }
}

function personalAndSharedCache() {
  const r = pveRuntime();
  try {
    const { c, player: p } = r; c.serverPremiumMultiplier = () => 1.5;
    for (const shared of [false, true]) {
      const template = { id: shared ? 'shared-premium' : 'personal-premium', defId: shared ? 'shared-premium' : 'personal-premium',
        explorationCache: !shared, rewardGate: shared ? 'locationClear' : '', discoveryRadius: 10,
        loot: [{ id: 'water', qty: 4 }], x: 0, z: 0 };
      r.room.containers.set(template.id, template);
      // Clearance is already proven by a separate permanent group. This test
      // isolates the actual opening adapter's per-player/shared multiplier.
      c.serverEnsurePveContainerActivity = () => ({ eventId: 'cleared' });
      c.serverSettleLabCompletionBalance = () => {};
      const descriptor = { ...template, loot: [], managedRewardContainer: true,
        cacheOwnerId: shared ? 'activity:cleared' : p.characterId, cacheJournalDefId: template.defId };
      let result;
      c.serverRunWorldEconomicMutation([p], () => { result = c.serverOpenExplorationCache(p, r.room, descriptor); });
      assert.equal(result.ok, true, JSON.stringify(result));
      const entry = exploration.getEntry(c.savesDb.explorationCaches, descriptor.cacheOwnerId, r.room.locationId, descriptor.cacheJournalDefId);
      assert.equal(entry.loot[0].qty, shared ? 4 : 6);
      const old = copy(c.savesDb.blackMarket); descriptor.cacheOpened = true;
      assert(c.serverOpenExplorationCache(p, r.room, descriptor).ok); assert.deepEqual(copy(c.savesDb.blackMarket), old);
    }
  } finally { r.cleanup(); }
}

function labAndEventCompletionSources() {
  const r = pveRuntime();
  try {
    const { c, player: p } = r;
    c.savesDb.accounts.user_one.premiumUntil = r.now + 60000; c.serverPremiumMultiplier = () => 1.5;
    const activity = c.serverEnsurePveContainerActivity(r.room, r.now);
    for (const id of activity.requiredIds) c.serverRecordPveContainerDefeat(r.room,
      { authoredLocationObjectId: id, rewardContributions: { [p.characterId]: { damage: 10 } } }, r.now);
    const labGroup = c.savesDb.activityRewardGroups[c.serverPveBalanceEventId('lab', activity.eventId)];
    assert.equal(labGroup.awards[p.characterId].bonusLoot.loot.find(row => row.id === 'water').qty, 1,
      'Lab completion failed to aggregate both original chest rows before personal premium');
    assert.equal(qty(c, p, 'water'), 1);
    const chest = r.room.containers.values().next().value;
    const descriptor = c.serverPlayerWorldContainer(p, r.room, chest.id);
    const opened = c.serverRunWorldEconomicMutation([p], () => c.serverOpenExplorationCache(p, r.room, descriptor));
    assert(opened.ok); assert.equal(opened.container.loot.find(row => row.id === 'water').qty, 1);
    const template = c.KROMKA_PUBLIC_EVENT_CATALOG.byId.raider_base;
    template.chest.loot = [{ id: 'silver', qty: 100 }, { id: 'water', qty: 12 }];
    const event = { id: 'premium-event', templateId: 'raider_base', cleared: true, clearedAt: r.now,
      chest: {}, rewardContributions: { [p.characterId]: 1, [r.second.characterId]: 2 } };
    const eventGroup = c.serverSettlePublicEventBalance(r.room, event, r.now);
    assert.equal(eventGroup.awards[p.characterId].bonusLoot.loot.find(row => row.id === 'water').qty, 2,
      'Public event ignored its original chest or personal contribution');
    assert.equal(eventGroup.awards[r.second.characterId].bonusLoot.loot.length, 0);
    assert.equal(qty(c, p, 'water'), 3); assert.equal(qty(c, r.second, 'water'), 0);
    const prior = copy(c.savesDb.blackMarket); c.savesDb.accounts.user_one.premiumUntil = 0;
    c.serverSettlePublicEventBalance(r.room, event, r.now);
    assert.deepEqual(copy(c.savesDb.blackMarket), prior); assert.equal(qty(c, p, 'water'), 3);
  } finally { r.cleanup(); }
}

function shelfConditionsAndClaim() {
  const book = auction.normalizeMarketStore();
  const rows = [{ itemId: 'metalArmor', qty: 1, condition: 37 }, { itemId: 'metalArmor', qty: 1, condition: 64 }];
  auction.creditShelfItems(book, 'owner', rows, 10000);
  const second = auction.shelfFor(book, 'owner').items[1];
  auction.commitShelfClaim(book, 'owner', { items: [second] });
  assert.equal(auction.shelfFor(book, 'owner').items[0].condition, 37, 'Same-second condition identity removed the wrong arrival');
  const prior = copy(book);
  for (const condition of [NaN, Infinity, -1, 101, '37']) assert.throws(() => auction.creditShelfItems(book, 'owner',
    [{ itemId: 'water', qty: 1 }, { itemId: 'metalArmor', qty: 1, condition }], 10000), /condition/);
  assert.deepEqual(copy(book), prior, 'Invalid condition partially credited shelf');
  auction.creditShelfItems(book, 'zero', [{ itemId: 'metalArmor', qty: 1, condition: 0 }], 10000);
  assert.equal(auction.shelfFor(auction.normalizeMarketStore(copy(book)), 'zero').items[0].condition, 0);
  const r = activityRuntime();
  try {
    const { c, p } = r; r.seed(); const store = c.serverAuctionStore();
    Object.assign(c, { marketShelfFor: auction.shelfFor, marketCommitShelfClaim: auction.commitShelfClaim,
      sanitizeArtifactLoadout: () => {}, KROMKA_ARTIFACT_CATALOG: {},
      sanitizeCarrySnapshot: () => ({ capacity: p.capacity, weight: 0 }), serverItemWeight: id => id === 'silver' ? 0 : 1 });
    for (const name of ['serverLimitItemsByCarry', 'serverClaimAuctionShelf']) vm.runInContext(production(name), c);
    auction.creditShelfItems(store, p.characterId, rows, 10000); p.capacity = 1;
    const first = c.serverClaimAuctionShelf(p, {}, 10001, store);
    assert(first.ok && first.partial); assert.equal(p.itemConditions.metalArmor, 37);
    assert.equal(auction.shelfFor(store, p.characterId).items[0].condition, 64);
    assert.equal(r.goods('ammo9').qty, 3);
    p.capacity = 10; const next = c.serverClaimAuctionShelf(p, {}, 10002, store);
    assert(next.ok && !next.partial); assert.equal(qty(c, p, 'metalArmor'), 2);
    assert.equal(p.itemConditions.metalArmor, 37, 'Claim repaired an already held base-SKU item');
    assert.equal(auction.shelfFor(store, p.characterId).items.length, 0);
    auction.creditShelfItems(store, p.characterId, [{ itemId: 'water', qty: 1 }, { itemId: 'water', qty: 1 }], 10003);
    const duplicates = c.serverClaimAuctionShelf(p, {}, 10004, store);
    assert(duplicates.ok && !duplicates.partial); assert.equal(qty(c, p, 'water'), 2);
    assert.equal(auction.shelfFor(store, p.characterId).items.length, 0);
    auction.creditShelfItems(store, p.characterId, [{ itemId: 'pistol', qty: 1, condition: 64,
      records: [{ id: 'ui_pistol_shelf_1', baseId: 'pistol', loaded: 4, condition: 64 }] }], 10005);
    assert(c.serverClaimAuctionShelf(p, {}, 10006, store).ok);
    assert.equal(p.serverCombat.weapons.ui_pistol_shelf_1.loaded, 4); assert.equal(p.serverCombat.weapons.ui_pistol_shelf_1.condition, 64);
    assert.equal(r.goods('ammo9').qty, 3); assert(c.serverConsumeOwnedItem(p, 'ammo9', 1));
    assert.equal(r.own().pending.unknownQty, 0); assert.equal(r.own().pending.knownQty, 2);
    const legacyRecords = [
      { id: 'ui_pistol_aggregated_1', baseId: 'pistol', loaded: 2, condition: 37 },
      { id: 'ui_pistol_aggregated_2', baseId: 'pistol', loaded: 5, condition: 64 } ];
    auction.creditShelfItems(store, p.characterId, [{ itemId: 'pistol', qty: 2, records: legacyRecords }], 10007);
    p.capacity = 1;
    assert(c.serverClaimAuctionShelf(p, {}, 10008, store).partial);
    assert.equal(p.serverCombat.weapons.ui_pistol_aggregated_1.loaded, 2);
    assert.equal(p.serverCombat.weapons.ui_pistol_aggregated_2, undefined);
    const remaining = auction.shelfFor(auction.normalizeMarketStore(copy(store)), p.characterId).items[0];
    assert.equal(remaining.qty, 1); assert.deepEqual(copy(remaining.records), [legacyRecords[1]]);
    p.capacity = 10;
    assert.equal(c.serverClaimAuctionShelf(p, {}, 10009, store).partial, false);
    assert.equal(p.serverCombat.weapons.ui_pistol_aggregated_2.loaded, 5);
    assert.equal(p.serverCombat.weapons.ui_pistol_aggregated_2.condition, 64);
    assert.equal(auction.shelfFor(store, p.characterId).items.length, 0);
    assert.equal(r.goods('ammo9').qty, 2);
  } finally { r.cleanup(); }
}

function worldTaskItems() {
  const r = pveRuntime();
  try {
    const { c, player: p } = r;
    c.savesDb.accounts.user_one.premiumUntil = r.now + 60000;
    Object.assign(c, { worldTaskClaimEligible: integrity.worldTaskClaimEligible, worldTransferId: id => String(id || ''),
      serverWorldTaskSite: (state, id) => state.sites[id], serverLocationTier: () => 1,
      sanitizeServerWorldTaskIds: ids => [...ids], sanitizeServerWorldTaskClaimIds: ids => [...ids],
      serverWorldTaskReputationFaction: () => '', serverWorldTaskRequiredFaction: () => '',
      sanitizeServerWorldFactionReputation: value => value, revokeServerFactionContract: () => {},
      SERVER_PLAYABLE_WORLD_ACTIVITY_TYPES: new Set(), setServerWorldActivityResult: () => {} });
    for (const name of ['serverFreezeWorldTaskReward', 'serverWorldTaskRewardGroup', 'performServerWorldTaskAction'])
      vm.runInContext(production(name), c);
    const task = { id: 'premium-world-task', type: 'recon_expedition', status: 'completed', completedAt: r.now,
      reward: { caps: 0, xp: 0, items: { water: 12 } }, details: { locationId: r.room.locationId,
        rewardCharacterIds: [p.characterId, r.second.characterId], rewardContributions: { [p.characterId]: 1, [r.second.characterId]: 0 } } };
    c.serverWorldTaskById = id => id === task.id ? { id, state: r.world, task } : null;
    r.world.worldTasks = [task]; p.worldTaskAccepted = [task.id]; p.worldTaskRewardClaims = []; p.worldFactionReputation = {};
    let group;
    c.serverRunWorldEconomicMutation([], () => {
      group = c.serverWorldTaskRewardGroup(task, r.world); r.sim.save(true); c.persistSaves();
    });
    assert.equal(group.awards[p.characterId].bonusLoot.loot[0].qty, 6);
    assert.equal(group.awards[r.second.characterId], undefined);
    assert.equal(group.awards[p.characterId].paidAt, 0); assert.equal(qty(c, p, 'water'), 0);
    const frozen = copy(group), inventory = copy(p.inventory);
    c.savesDb.accounts.user_one.premiumUntil = 0; c.savesDb.accounts.user_two.premiumUntil = r.now + 60000;
    task.reward.items.water = 1200;
    assert.deepEqual(copy(c.serverWorldTaskRewardGroup(task, r.world)), frozen, 'Pending authored reward rerolled after completion');
    c.serverRunWorldEconomicMutation([p], () => {
      const claim = c.performServerWorldTaskAction(p, { action: 'claim', taskId: task.id });
      assert(claim.ok, JSON.stringify(claim)); assert.equal(claim.reward.items[0].qty, 6);
      c.persistActivePlayerState(p); r.sim.save(true);
    });
    assert.equal(qty(c, p, 'water'), 6); assert.notDeepEqual(copy(p.inventory), inventory);
    const saved = r.read('saves'), after = copy(p.inventory), flow = copy(saved.blackMarket.itemFlows.byItem);
    assert(saved.activityRewardGroups[group.eventId].awards[p.characterId].paidAt > 0);
    r.restart(); p.inventory = [{ id: 'silver', qty: saved.accounts[p.userId].marks }, ...saved.characters[p.userId][p.characterId].state.inventory];
    p.worldTaskRewardClaims = [];
    assert.equal(c.performServerWorldTaskAction(p, { action: 'claim', taskId: task.id }).ok, false);
    assert.deepEqual(copy(p.inventory), after); assert.deepEqual(copy(c.savesDb.blackMarket.itemFlows.byItem), flow);
    const before = copy(c.savesDb.blackMarket);
    const legacy = { eventId: 'legacy-paid-group', awards: { [p.characterId]: { id: p.characterId, marks: 0, xp: 0, paidAt: r.now } } };
    assert(groups.stageGroup({ 'legacy-paid-group': legacy }, c.savesDb.blackMarket, c.WORLD_ECONOMY.blackMarket,
      { eventId: 'legacy-paid-group', premiumLoot: [{ id: 'water', qty: 1000 }], participants: [{ id: p.characterId, contribution: 1, lootMultiplier: 1.5 }] }).replay);
    assert.deepEqual(copy(c.savesDb.blackMarket), before, 'Old retained completion drew a retroactive bonus');
  } finally { r.cleanup(); }
}

function onboardingDraftBasis() {
  const r = activityRuntime(); let reboot;
  try {
    const { c, p } = r;
    const catalog = JSON.parse(fs.readFileSync(path.join(__dirname, '../data/kromka/onboarding.json'), 'utf8'));
    const questCatalog = JSON.parse(fs.readFileSync(path.join(__dirname, '../data/kromka/quests.json'), 'utf8'));
    catalog.completionReward.items = [{ id: 'pistol', qty: 2 }, { id: 'water', qty: 4 }];
    const prologue = questCatalog.campaign.find(row => row.id === 'campaign_prologue_twelfth');
    prologue.reward.items = {};
    Object.assign(c, onboarding, { KROMKA_ONBOARDING_CATALOG: catalog, KROMKA_QUEST_CATALOG: questCatalog,
      sanitizeKromkaQuestState: quests.sanitizeQuestState, accountCompletedKromkaTutorial: () => true,
      serverRoomTier: () => 1, locationPvpMode: () => 'pve', roomLocation: room => room,
      serverPremiumMultiplier: () => 1.5, emitKromkaOnboardingState: () => {},
      ensureKromkaOnboardingLocationActors: () => 0,
      prepareKromkaOnboardingRoom: (_player, transition) => ({ id: transition.locationId, locationId: transition.locationId }) });
    for (const name of ['serverKromkaQuestById', 'serverAdvanceKromkaOnboarding']) vm.runInContext(production(name), c);
    Object.assign(p, { locationId: catalog.firstMissionLocationId, x: 0, z: 28,
      kromkaQuestState: quests.initialQuestState(),
      kromkaOnboarding: { ...onboarding.initialKromkaOnboarding(catalog, { now: Date.now(), accountCompleted: true }),
        phase: 'firstMission', tutorialCompleted: true, stepId: 'keys',
        completedTutorialSteps: catalog.tutorial.steps.map(row => row.id),
        completedMissionSteps: catalog.firstMission.steps.slice(0, -1).map(row => row.id) } });
    r.room.locationId = p.locationId;
    rewardMarket.bootstrap(r.savesDb.blackMarket, c.WORLD_ECONOMY.blackMarket, [{ id: 'pistol', qty: 3,
      records: [1, 2, 3].map(index => ({ id: `ui_pistol_onboarding_${index}`, baseId: 'pistol',
        loaded: index + 1, condition: 100 })) }], 'premium-onboarding');
    r.seed();
    const beforePlayer = copy(p), oldBook = r.savesDb.blackMarket, beforeBook = copy(oldBook), oldPending = copy(r.own());
    const beforeDisk = r.read('saves');
    c.transferPlayerToServerRoom = () => { throw new Error('fixture transfer refused before persistence'); };
    const advance = () => c.serverAdvanceKromkaOnboarding(p, 'reach_keys', { npcId: 'ambush_guide', dialogueValidated: true });
    assert.equal(advance().ok, false);
    assert.deepEqual(copy(p), beforePlayer); assert.equal(r.savesDb.blackMarket, oldBook);
    assert.deepEqual(copy(oldBook), beforeBook); assert.deepEqual(copy(r.own()), oldPending);
    assert.deepEqual(r.read('saves'), beforeDisk, 'A refused draft transition wrote its grants');
    assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0, 'Trusted draft was queued as an authoritative player');
    c.transferPlayerToServerRoom = (player, target, options) => {
      assert.equal(player, p); player.locationId = target.locationId; player.roomId = target.id;
      assert(c.persistActivePlayerState(player)); options.onPersisted?.(); return true;
    };
    assert(advance().ok);
    assert.equal(qty(c, p, 'pistol'), 3); assert.equal(qty(c, p, 'water'), 6);
    assert.equal(c.serverAuctionStore().shelves[p.characterId]?.items.length || 0, 0,
      'Trusted onboarding draft with free capacity was treated as offline');
    assert.equal(r.goods('ammo9').qty, 3); assert.equal(r.own().pending.usedQty, 0); assert.equal(r.own().eventHead, 2);
    for (const index of [1, 2, 3]) assert.equal(p.serverCombat.weapons[`ui_pistol_onboarding_${index}`].loaded, index + 1);
    const saved = r.read('saves');
    assert.deepEqual(copy(c.serverItemBasisOwner(saved.blackMarket.budgetTelemetry, p.characterId).state), copy(r.own()));
    reboot = restartActivity(saved);
    assert(reboot.c.serverConsumeOwnedItem(reboot.p, 'ammo9', 1));
    assert.equal(reboot.own().pending.knownQty, 1); assert.equal(reboot.own().pending.unknownQty, 0);
    assert.equal(reboot.own().pending.complete, true, 'Draft adoption lost unrelated known ammunition after restart');
  } finally { reboot?.cleanup(); r.cleanup(); }
}

function liveCompletionBasis() {
  const r = activityRuntime();
  try {
    const { c, p } = r; r.seed();
    c.savesDb.accounts[p.userId].premiumUntil = Date.now() + 60000;
    Object.assign(c, { sinAccountFor, activityRewardGroups: groups, SERVER_MARKET_CHARACTER_ACCOUNTS: new Map(),
      serverAccountSinActive: () => true, serverRoomTier: () => 1,
      locationPvpMode: () => 'pve', roomLocation: room => room });
    for (const name of ['serverSinAccountFor', 'serverActivityRewardParticipants', 'serverPveBalanceCharacterOwner',
      'serverPveBalanceCash', 'serverSettlePveBalance']) vm.runInContext(production(name), c);
    const deliver = c.serverDeliverEconomicRewardItems;
    const oldBook = c.savesDb.blackMarket, oldAccounts = copy(c.savesDb.accounts), oldPlayer = copy(p), oldBasis = copy(r.own());
    const input = { eventId: 'live-premium-basis', now: Date.now(), baseMarks: 100,
      contributions: { [p.characterId]: 1 }, premiumLoot: [{ id: 'water', qty: 4 }] };
    c.serverDeliverEconomicRewardItems = (...args) => { deliver(...args); throw new Error('fixture refused after live delivery'); };
    assert.throws(() => c.serverSettlePveBalance(r.room, input), /refused after live delivery/);
    assert.equal(c.savesDb.blackMarket, oldBook); assert.deepEqual(copy(r.own()), oldBasis);
    assert.deepEqual(copy(p), oldPlayer); assert.deepEqual(copy(c.savesDb.accounts), oldAccounts,
      'Rejected live group delivery leaked authoritative account telemetry heads');
    c.serverDeliverEconomicRewardItems = deliver;
    const group = c.serverSettlePveBalance(r.room, input);
    assert.equal(group.awards[p.characterId].bonusLoot.loot[0].qty, 2); assert.equal(qty(c, p, 'water'), 2);
    assert.equal(r.goods('ammo9').qty, 3); assert.equal(r.own().pending.usedQty, 0); assert.equal(r.own().eventHead, 1);
    assert(c.serverConsumeOwnedItem(p, 'ammo9', 1)); assert.equal(r.own().pending.knownQty, 1);
    assert.equal(r.own().pending.unknownQty, 0); assert.equal(r.own().pending.complete, true);
  } finally { r.cleanup(); }
}

premiumQuest();
offlineCompletion();
for (const stage of ['before-journal', 'after-journal', 'before-world', 'before-saves']) offlineCompletion(stage);
personalAndSharedCache(); labAndEventCompletionSources(); shelfConditionsAndClaim(); worldTaskItems(); onboardingDraftBasis(); liveCompletionBasis();
console.log('Premium completion OK: actual quest/cache +50% physical rewards, shared chest unchanged, contribution-owned offline/alternate-character delivery with loaded instances/conditions, no bystander loot, frozen premium and durable replay; all four joint faults/retry/restart, COW, exact partial shelf claims and unrelated known basis preserved.');
