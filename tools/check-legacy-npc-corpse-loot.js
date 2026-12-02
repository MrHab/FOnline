#!/usr/bin/env node
'use strict';

// A saved pre-bag corpse is a real monetary owner. Exercise the production
// socket handler against the production economic frame and durable journal.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createRuntime } = require('./check-world-economic-mutation');
const legacyCurrency = require('../src/server/legacy-loot-currency');
const { createPasswordHasher } = require('../src/server/password-hashing');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { ZONE_FRAME_REVISION } = require('../src/server/zone-migration');
const onboarding = require('../src/server/kromka-onboarding');
const lootBags = require('../src/server/loot-bags');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const onboardingCatalog = require('../data/kromka/onboarding.json');

const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const clone = value => structuredClone(value);

function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Missing production helper ${name}`);
  return source.slice(start, end + 2);
}

function lootRegistration() {
  const start = source.indexOf("  serverOnWorldEconomicAction(socket, 'lootEnemy',");
  assert(start >= 0, 'Missing lootEnemy registration');
  const end = source.indexOf('\n  }, { persistSuccessfulAck: false });', start);
  assert(end > start, 'Cannot isolate lootEnemy registration');
  return source.slice(start, end + '\n  }, { persistSuccessfulAck: false });'.length);
}

function containerRegistration() {
  const start = source.indexOf("  serverOnWorldEconomicAction(socket, 'lootWorldContainer',");
  assert(start >= 0, 'Missing lootWorldContainer registration');
  const end = source.indexOf('\n  });', start);
  assert(end > start, 'Cannot isolate lootWorldContainer registration');
  return source.slice(start, end + '\n  });'.length);
}

function originalLegacyMigrationLeavesCanonicalWallet() {
  const now = Date.now();
  const actor = { id: 'npc_local', monetaryWalletEpoch: 'legacy-epoch', dead: true,
    corpseLootPrepared: true, rewardMarketSettled: false,
    inventory: [{ id: 'silver', qty: 23 }], loot: [{ id: 'silver', qty: 23 }] };
  const world = { worldZones: [{ id: 'zone', kind: 'battle', status: 'active',
    details: { simBattle: true, actors: [actor] } }] };
  const staged = legacyCurrency.stageMigration({ saves: { characters: {} }, world, now });
  const migrated = staged.world || world;
  const owned = migrated.worldZones[0].details.actors[0];
  assert.equal(owned.inventory.find(row => row.id === 'silver')?.qty, 23);
  assert.equal(owned.loot.find(row => row.id === 'silver')?.qty, 23);
  return true;
}

function runtime(options = {}) {
  const r = createRuntime({ playerMarks: 100, actorMarks: options.wallet ?? 23 });
  const c = r.context, wallet = options.wallet ?? 23;
  const actor = r.actor;
  Object.assign(actor, { dead: true, hp: 0, x: 0, z: 0, maxHp: 40,
    name: 'Legacy corpse', monetaryWalletEpoch: 'legacy-epoch',
    worldBattleActorId: actor.id, worldZoneId: 'legacy-zone',
    corpseLootPrepared: true, rewardMarketSettled: false, looted: false,
    inventoryVersion: 3, loot: [{ id: 'silver', qty: wallet }, { id: 'scrap', qty: 2 },
      { id: 'pistol', qty: 1 }],
    inventory: [{ id: 'silver', qty: wallet }, { id: 'scrap', qty: 2 }, { id: 'pistol', qty: 1 }],
    itemRuntimeRecords: { pistol: [{ id: 'ui_pistol_a1_b1', baseId: 'pistol', condition: 47,
      weaponMods: { barrel: 'barrel_suppressor' }, createdAt: Date.now() - 1000 }] } });
  r.player.roomId = r.room.id;
  r.player.x = 0; r.player.z = 0;
  r.room.worldZoneId = 'legacy-zone';
  r.room.groundItems = new Map();
  r.room.lootBags = new Map();
  r.room.containers = new Map();
  const canonical = { id: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch,
    side: 'attacker', faction: 'raiders', dead: true, hp: 0, maxHp: 40,
    corpseLootPrepared: true, rewardMarketSettled: false, looted: false,
    inventoryVersion: 3, inventory: clone(actor.inventory), loot: clone(actor.loot) };
  r.world.worldZones.push({ id: 'legacy-zone', kind: 'battle', status: 'active',
    locationId: 'randomAshGrove', roomId: r.room.id,
    details: { simBattle: true, actors: [canonical] } });
  r.sim.save(true);
  c.serverMonetaryAuditAt = 0;
  c.persistSaves({ audit: true });
  r.writes.length = 0;
  const handlers = new Map();
  c.socket = { id: r.player.id, connected: true, on: (name, handler) => handlers.set(name, handler) };
  c.ensureRoomWorld = () => {};
  c.serverInteractionHasLineOfSight = () => true;
  c.serverTouchCorpseLootHold = () => {};
  vm.runInContext(production('sanitizeLootRequest'), c);
  c.serverLimitItemsByCarry = (_player, _data, rows) => ({ items: clone(rows), carry: {} });
  c.serverNpcHoldsTraderBalance = () => false;
  c.SERVER_ITEM_IDS.add('pistol');
  c.mergeAuthoritativeCharacterState = (previous, _client, player) => ({ ...previous,
    inventory: clone(player.inventory), itemRuntimeRecords: clone(player.itemRuntimeRecords || {}) });
  c.lootBags = lootBags;
  c.isRoomWalkableWorld = () => true;
  c.worldToTile = () => ({ tx: 20, tz: 20 });
  c.roomTileDims = () => ({ width: 80, height: 80 });
  c.serverNpcEquipmentSnapshot = equipment => equipment || {};
  c.npcItemProvenance = npcItemProvenance;
  c.rewardBudgetTelemetry = require('../src/server/reward-budget-telemetry');
  c.rewardIncomeAttribution = require('../src/server/reward-income-attribution');
  c.SERVER_REWARD_TELEMETRY_CONFIGS = new WeakMap();
  for (const name of ['serverRewardTelemetryConfig', 'serverRewardIncomeSourceKey',
    'serverRegisterNpcIncomeSource', 'serverTakeNaturalIncomeSource', 'serverReceiveNaturalIncomeRows',
    'serverPublishRewardTelemetry']) vm.runInContext(production(name), c);
  c.receivedIncomeSources = [];
  const receiveIncome = c.serverReceiveNaturalIncomeRows;
  c.serverReceiveNaturalIncomeRows = (...args) => {
    c.receivedIncomeSources.push({ before: clone(args[3]), after: clone(args[4]), rows: clone(args[5]) });
    return receiveIncome(...args);
  };
  vm.runInContext(production('serverNpcItemProofSnapshot'), c);
  c.serverDecorateLootBag = bag => bag;
  c.emitWorldContainersSnapshot = () => {};
  c.cleanupGroundItems = () => false;
  c.scheduleServerGroundDropPersist = () => {};
  c.SERVER_GROUND_ITEM_TTL_MS = 600000;
  c.serverOwnedItemQty = (player, id) => c.serverInventoryQty(player.inventory, id);
  c.serverRestoreWeaponRuntimeRecords = (player, records) => {
    for (const record of records) (player.itemRuntimeRecords ||= {})[record.baseId] =
      [...(player.itemRuntimeRecords[record.baseId] || []), clone(record)];
  };
  c.serverPremiumMultiplier = () => 1.5;
  c.rollQuantity = value => Math.floor(value);
  c.serverApplyBlackMarketLootCondition = () => false;
  c.refreshRoomWorldState = () => {};
  c.serverShouldRemoveCorpse = () => false;
  c.publicEnemy = enemy => ({ id: enemy.id, dead: enemy.dead, loot: clone(enemy.loot) });
  c.syncServerInventorySnapshot = player => clone(player.inventory);
  c.roomEnemyDelete = (room, id) => room.enemies.delete(id);
  c.emitEnemySnapshot = () => {};
  for (const name of ['serverCheckSettledNpcCurrency', 'serverSyncNpcOwningWorldActors',
    'worldZoneActorSnapshotsFromRoom', 'serverSyncNpcMonetaryBurnProof', 'serverFinishNpcBagSource',
    'serverPlaceLootBag', 'serverAttachLootBags', 'serverDropNpcLootBag',
    'serverRecordPhysicalItemDestruction', 'serverRemoveLootBag', 'serverGroundDropStore', 'serverLootBagStore',
    'serverSyncRoomGroundDrops']) vm.runInContext(production(name), c);
  vm.runInContext(lootRegistration(), c);
  assert.equal(typeof handlers.get('lootEnemy'), 'function');
  return { ...r, c, actor, canonical, handlers, send(data, onAck) {
    handlers.get('lootEnemy')(data, onAck);
  } };
}

function oneClaim() {
  const r = runtime();
  try {
    const beforeCommits = r.store.metrics().commits;
    const replies = [];
    r.send({ enemyId: r.actor.id, mode: 'all' }, payload => {
      replies.push(payload);
      assert.equal(payload.ok, true, `Legacy corpse rejected: ${payload.error || 'unknown error'}; ${r.errors.join(' | ')}`);
      assert(r.store.metrics().commits > beforeCommits, 'ACK preceded durable joint commit');
      assert.equal(r.read('saves').accounts.user_one.marks, 123);
      assert.equal(r.read('world').worldZones[0].details.actors[0].inventory.find(row => row.id === 'silver'), undefined);
    });
    assert.equal(replies.length, 1);
    assert.equal(replies[0].ok, true);
    assert.equal(r.c.serverInventoryQty(r.player.inventory, 'silver'), 123);
    assert.equal(r.read('saves').monetaryLedger.totals.issued, 0, 'Legacy wallet transfer minted premium cash');
  } finally { r.cleanup(); }
}

function partialReplayAndFaults() {
  {
    const r = runtime();
    try {
      const issueBefore = r.read('saves').monetaryLedger.totals.issued;
      const ask = rows => { const replies = []; r.send({ enemyId: r.actor.id, requested: rows }, payload => replies.push(payload));
        assert.equal(replies.length, 1); return replies[0]; };
      let reply = ask([{ id: 'silver', qty: 10 }, { id: 'scrap', qty: 1 }, { id: 'pistol', qty: 1 }]);
      assert.equal(reply.ok, true, reply.error);
      assert.equal(r.read('saves').accounts.user_one.marks, 110);
      assert.equal(r.read('world').worldZones[0].details.actors[0].lootBagId, `bag_${r.actor.id}`);
      assert.equal(r.read('saves').lootBags[r.room.id][0].loot.find(row => row.id === 'silver').qty, 13);
      assert.equal(r.read('saves').characters.user_one.char_one.state.itemRuntimeRecords.pistol[0].condition, 47);
      assert.equal(r.read('saves').characters.user_one.char_one.state.itemRuntimeRecords.pistol[0].weaponMods.barrel, 'barrel_suppressor');
      assert.equal(r.read('saves').lootBags[r.room.id][0].itemRuntimeRecords?.pistol, undefined);
      const commits = r.store.metrics().commits;
      reply = ask([{ id: 'silver', qty: 10 }, { id: 'scrap', qty: 1 }]);
      assert.equal(reply.ok, true, reply.error);
      assert.equal(r.read('saves').accounts.user_one.marks, 120);
      assert.equal(r.read('saves').lootBags[r.room.id][0].loot.find(row => row.id === 'silver').qty, 3);
      assert.equal(r.store.metrics().commits, commits + 1);
      reply = ask([{ id: 'silver', qty: 10 }]);
      assert.equal(reply.ok, true, reply.error);
      assert.equal(r.read('saves').accounts.user_one.marks, 123);
      assert.equal(r.read('saves').monetaryLedger.totals.issued, issueBefore);
      const after = r.store.metrics().commits;
      reply = ask([{ id: 'silver', qty: 10 }]);
      assert.equal(reply.ok, false);
      assert.equal(r.store.metrics().commits, after, 'Empty replay published a duplicate source');
      assert.equal(r.read('saves').accounts.user_one.marks, 123);
    } finally { r.cleanup(); }
  }
  for (const stage of ['before-journal', 'after-journal']) {
    const r = runtime();
    try {
      const replies = [], before = r.store.metrics().commits;
      r.fault(stage, true);
      r.send({ enemyId: r.actor.id, requested: [{ id: 'silver', qty: 10 }] }, payload => replies.push(payload));
      assert.equal(replies.length, 1);
      if (stage === 'before-journal') {
        assert.equal(replies[0].ok, false);
        assert.equal(r.read('saves').accounts.user_one.marks, 100);
        assert.equal(r.read('world').worldZones[0].details.actors[0].inventory[0].qty, 23);
        assert.equal(r.store.metrics().commits, before);
        assert(r.c.SERVER_PENDING_PLAYER_PERSISTENCE.has(r.player));
        r.clearFault();
        r.c.persistActivePlayerStates([...r.c.SERVER_PENDING_PLAYER_PERSISTENCE]);
        assert.equal(r.read('saves').accounts.user_one.marks, 110);
      } else {
        assert.equal(replies[0].ok, true);
        assert.equal(r.store.needsRecovery(), true);
        r.clearFault();
        r.c.serverRequireStateRecovery();
        assert.equal(r.read('saves').accounts.user_one.marks, 110);
      }
      assert.equal(r.read('world').worldZones[0].details.actors[0].inventory.find(row => row.id === 'silver'), undefined);
      assert.equal(r.read('saves').monetaryLedger.totals.issued, 0);
      assert.equal(r.read('saves').lootBags[r.room.id][0].loot.find(row => row.id === 'silver').qty, 13);
      const again = [];
      r.send({ enemyId: r.actor.id, requested: [{ id: 'silver', qty: 10 }] }, payload => again.push(payload));
      assert.equal(again.length, 1);
      assert.equal(again[0].ok, true, again[0].error);
      assert.equal(r.read('saves').accounts.user_one.marks, 120);
      assert.equal(r.read('saves').monetaryLedger.totals.issued, 0);
    } finally { r.cleanup(); }
  }
}

function oldNpcBagTransfer() {
  const r = runtime();
  try {
    r.c.serverRunWorldEconomicMutation([r.player], () => r.c.serverDropNpcLootBag(r.room, r.actor));
    const bag = r.room.lootBags.get(`bag_${r.actor.id}`);
    assert(bag?.lootBag && bag.loot.some(row => row.id === 'silver' && row.qty === 23));
    r.c.serverPlayerWorldContainer = (_player, room, id) => room.containers.get(id);
    r.c.serverBossLootError = () => '';
    r.c.serverPublicEventChestError = () => '';
    r.c.serverRefreshTutorialSupplies = () => false;
    r.c.applyContainerProgressionLoot = () => false;
    r.c.serverTakeTutorialSupplies = () => {};
    r.c.serverAlifeRecordLairLoot = () => {};
    r.c.serverNoteBossRewardTaken = () => {};
    r.c.io.to = () => ({ emit: () => {} });
    r.c.publicWorldContainer = container => ({ id: container.id, empty: !container.loot?.length });
    vm.runInContext(containerRegistration(), r.c);
    const ask = rows => { const replies = [];
      r.handlers.get('lootWorldContainer')({ id: bag.id, requested: rows }, payload => replies.push(payload));
      assert.equal(replies.length, 1); return replies[0]; };
    let reply = ask([{ id: 'silver', qty: 10 }, { id: 'pistol', qty: 1 }]);
    assert.equal(reply.ok, true, `${reply.error}; ${r.errors.join(' | ')}`);
    assert.equal(r.read('saves').accounts.user_one.marks, 110);
    assert.equal(r.read('saves').lootBags[r.room.id][0].loot.find(row => row.id === 'silver').qty, 13);
    assert.deepEqual(r.c.receivedIncomeSources[0], {
      before: [{ id: 'silver', qty: 23 }, { id: 'scrap', qty: 2 }, { id: 'pistol', qty: 1 }],
      after: [{ id: 'silver', qty: 13 }, { id: 'scrap', qty: 2 }],
      rows: [{ id: 'silver', qty: 10 }, { id: 'pistol', qty: 1 }]
    }, 'Income attribution must receive independent source snapshots before and after the actual partial claim');
    assert.equal(r.read('saves').characters.user_one.char_one.state.itemRuntimeRecords.pistol[0].condition, 47);
    assert.equal(r.read('saves').characters.user_one.char_one.state.itemRuntimeRecords.pistol[0].weaponMods.barrel, 'barrel_suppressor');
    assert.equal(r.read('saves').monetaryLedger.totals.issued, 0);
    reply = ask([{ id: 'silver', qty: 99 }, { id: 'scrap', qty: 2 }]);
    assert.equal(reply.ok, true, reply.error);
    assert.equal(r.read('saves').accounts.user_one.marks, 123);
    assert.equal(r.read('saves').lootBags[r.room.id], undefined);
    assert.equal(r.read('saves').monetaryLedger.totals.issued, 0);
    reply = ask([{ id: 'silver', qty: 99 }]);
    assert.equal(reply.ok, false);
    assert.equal(r.read('saves').accounts.user_one.marks, 123);
  } finally { r.cleanup(); }
}

function canonicalBagSurvivesStartupMigration() {
  const r = runtime();
  try {
    const replies = [];
    r.send({ enemyId: r.actor.id, requested: [{ id: 'silver', qty: 10 }] }, payload => replies.push(payload));
    assert.equal(replies[0]?.ok, true, replies[0]?.error);
    const saves = r.read('saves'), world = r.read('world');
    const bag = saves.lootBags[r.room.id][0];
    assert.equal(bag.loot.find(row => row.id === 'silver').qty, 13);
    assert(bag.npcCurrencySource && world.npcLootBagTransfers,
      `Missing joint NPC bag receipt: bag=${JSON.stringify(bag.npcCurrencySource)} world=${JSON.stringify(world.npcLootBagTransfers)}`);
    assert.equal(require('../src/server/npc-loot-bag-currency').provenBags(saves, world, saves.legacyCurrencyMigration).has(bag), true,
      `Joint proof rejected: source=${JSON.stringify(bag.npcCurrencySource)} receipt=${JSON.stringify(world.npcLootBagTransfers)} actor=${JSON.stringify(world.worldZones[0].details.actors[0])} holdings=${JSON.stringify(world.monetaryLifecycle?.holdings)}`);
    const orphan = { ...clone(bag), id: 'bag_orphan_legacy', sourceId: 'orphan_enemy',
      loot: [{ id: 'silver', qty: 7 }], createdAt: bag.createdAt - 1 };
    delete orphan.npcCurrencySource;
    saves.lootBags[r.room.id].push(orphan);
    const staged = legacyCurrency.stageMigration({ saves, world, now: Date.now() });
    const bagAfter = (staged.saves || saves).lootBags[r.room.id][0];
    assert.equal(bagAfter.loot.find(row => row.id === 'silver')?.qty, 13,
      'Startup migration removed canonical new NPC bag cash that its world actor already dropped');
    const orphanAfter = (staged.saves || saves).lootBags[r.room.id][1];
    assert.equal(orphanAfter.loot.find(row => row.id === 'silver'), undefined,
      'Unknown old NPC bag was incorrectly exempted from legacy migration');
    const invalidCase = (label, mutate) => {
      const changedSaves = clone(saves), changedWorld = clone(world);
      mutate(changedSaves, changedWorld);
      const result = legacyCurrency.stageMigration({ saves: changedSaves, world: changedWorld, now: Date.now() });
      const after = (result.saves || changedSaves).lootBags;
      const remainingCash = Object.values(after || {}).flat().filter(row => row?.loot?.some(item => item.id === 'silver'));
      assert.equal(remainingCash.length, 0, `${label} improperly exempted physical cash from legacy migration`);
    };
    invalidCase('duplicate bag identity', changed => {
      changed.lootBags[r.room.id].push(clone(changed.lootBags[r.room.id][0]));
    });
    invalidCase('amount greater than transfer receipt', changed => {
      changed.lootBags[r.room.id][0].loot.find(row => row.id === 'silver').qty = 24;
      changed.lootBags[r.room.id].pop();
    });
    invalidCase('wallet epoch mismatch', changed => {
      changed.lootBags[r.room.id][0].npcCurrencySource.walletEpoch = 'wrong-epoch';
      changed.lootBags[r.room.id].pop();
    });
    invalidCase('actor mismatch', changed => {
      changed.lootBags[r.room.id][0].npcCurrencySource.actorId = 'wrong-actor';
      changed.lootBags[r.room.id].pop();
    });
    invalidCase('room mismatch', changed => {
      changed.lootBags.other_room = changed.lootBags[r.room.id].splice(0, 1);
      changed.lootBags[r.room.id].pop();
    });
    invalidCase('nonempty actor source', (changed, changedWorld) => {
      changed.lootBags[r.room.id].pop();
      changedWorld.worldZones[0].details.actors[0].inventory = [{ id: 'silver', qty: 1 }];
    });
    const oldWorld = clone(world); delete oldWorld.npcLootBagTransfers;
    const oldStage = legacyCurrency.stageMigration({ saves: clone(saves), world: oldWorld, now: Date.now() });
    invalidCase('prior legacy reserve', changed => {
      changed.lootBags[r.room.id].pop();
      changed.legacyCurrencyMigration = clone((oldStage.saves || saves).legacyCurrencyMigration);
    });
  } finally { r.cleanup(); }
}

function ambiguousCorpseStaysUnpaid() {
  const r = runtime({ wallet: 0 });
  try {
    r.actor.loot = [{ id: 'silver', qty: 23 }];
    r.canonical.loot = [{ id: 'silver', qty: 23 }];
    r.sim.save(true);
    const replies = [];
    r.send({ enemyId: r.actor.id, mode: 'all' }, payload => replies.push(payload));
    assert.equal(replies.length, 1);
    assert.equal(replies[0].ok, false, 'Ambiguous loot-only cash was incorrectly monetized');
    assert.equal(r.read('saves').accounts.user_one.marks, 100);
    assert.equal(r.read('saves').monetaryLedger.totals.issued, 0);
    assert.equal(r.read('world').worldZones[0].details.actors[0].loot[0].qty, 23);
    assert.equal(r.room.lootBags.size, 0);
  } finally { r.cleanup(); }
}

async function connectedJourney() {
  const h = require('./check-combat-runtime');
  const userId = 'u_legacy_corpse', characterId = 'c_legacy_corpse';
  const locationId = 'legacyCorpseArena', zoneId = 'legacy_corpse_zone';
  const account = { role: 'legacy-corpse', login: 'legacy_corpse_fixture',
    password: 'fixture-password-legacy-corpse', deviceId: 'legacy-corpse-device',
    clientInstanceId: 'legacy-corpse-client', characterId, name: 'Архивист' };
  const file = name => path.join(h.DATA_DIR, name);
  const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
  const write = (name, value) => fs.writeFileSync(file(name), JSON.stringify(value), 'utf8');
  try {
    assert.equal(fs.existsSync(file('saves.json')), false);
    const now = Date.now(), password = await createPasswordHasher().hashPassword(account.password);
    const users = { users: { [account.login]: { id: userId, login: account.login,
      email: 'legacy-corpse@example.test', salt: password.salt, passwordHash: password.hash,
      createdAt: now, lastLoginAt: now } }, sessions: {} };
    const progress = onboarding.initialKromkaOnboarding(onboardingCatalog, { now });
    Object.assign(progress, { phase: 'complete', stepId: '', tutorialCompleted: true, missionCompleted: true,
      completedTutorialSteps: onboardingCatalog.tutorial.steps.map(row => row.id),
      completedMissionSteps: onboardingCatalog.firstMission.steps.map(row => row.id) });
    const state = { version: 4, worldRevision: 'kromka-1', zoneFrameRevision: ZONE_FRAME_REVISION, savedAt: now,
      characterProfile: { name: account.name, traits: ['trainedEye'], taggedSkills: ['lightWeapons'],
        special: {}, serverCharacterId: characterId, createdAt: now,
        appearance: { schema: 'realm.character-appearance.v1', sex: 'male', hairId: 'short_crop',
          skinToneId: 'skin_03', hairColorId: 'hair_03' } },
      inventory: {}, itemRuntime: {}, equipment: { weapon: 'fists' }, storage: {}, factionStorages: {},
      skillRanks: {}, talentRanks: {}, progressionLedger: { version: 1, skillSteps: {} },
      kromkaOnboarding: progress, locationStates: {}, worldTaskAccepted: [], worldTaskRewardClaims: [],
      criticalActionLedger: [], inventoryMutationLedger: [] };
    const saves = { characters: { [userId]: { [characterId]: { id: characterId, login: account.login,
      createdAt: now, updatedAt: now, state,
      summary: { name: account.name, level: 1, locationId } } } },
    accounts: { [userId]: { marks: 0 } } };
    h.seedCharacterState(account, { locationId, spawnX: 0, spawnZ: -22,
      special: { str: 4, per: 10, end: 4, cha: 4, int: 4, agi: 10, luck: 4 } }, users, saves);
    state.serverLocationContext = { locationId, worldZoneId: zoneId, pvpMode: 'pvp' };
    write('users.json', users); write('saves.json', saves);
    fs.mkdirSync(file('locations'), { recursive: true });
    write(`locations/${locationId}.json`, { schema: 'realm.location.v1', version: 1, id: locationId,
      name: 'Legacy corpse fixture', safe: false, pvpMode: 'pvp', noRespawn: true,
      enemyCap: 0, spawnCount: 0, map: { width: 80, depth: 80, origin: 'center' },
      ground: { preset: 'dryDirt' }, spawn: { x: 0, z: -22 }, objects: [] });
    const globalMap = JSON.parse(fs.readFileSync(path.resolve(__dirname, '../data/global-map.json'), 'utf8'));
    const sim = createWastelandSimulation({ stateFile: file('wasteland-sim.json'),
      getGlobalMap: () => globalMap, sharedRewardMarket: true });
    const corpse = { id: 'legacy_body', side: 'attacker', faction: 'raiders', role: 'raider',
      name: 'Старый кошелёк', visual: 'wastelandSettler', modelKey: 'wastelandSettler',
      dead: true, hp: 0, maxHp: 55, atk: 0, speed: 0.1, stationary: true, canDialogue: false,
      tx: 20, tz: 8, equipment: { weapon: 'fists' }, inventoryVersion: 3,
      corpseLootPrepared: true, rewardMarketSettled: false, looted: false,
      inventory: [{ id: 'silver', qty: 23 }, { id: 'scrap', qty: 2 }, { id: 'pistol', qty: 1 }],
      loot: [{ id: 'silver', qty: 23 }, { id: 'scrap', qty: 2 }, { id: 'pistol', qty: 1 }],
      itemRuntimeRecords: { pistol: [{ id: 'ui_pistol_a1_b1', baseId: 'pistol', condition: 47,
        weaponMods: { barrel: 'barrel_suppressor' }, createdAt: now - 1000 }] } };
    const witness = (id, side, faction, tx) => ({ ...corpse, id, side, faction, name: 'Свидетель',
      dead: false, hp: 400, maxHp: 400, tx, tz: 31, inventory: [], loot: [], corpseLootPrepared: false });
    sim.state().worldZones.push({ id: zoneId, kind: 'battle', status: 'active',
      locationId, roomId: locationId, pvpMode: 'pvp', x: 100, y: 100,
      sourceType: 'fixture', encounterId: 'legacy_corpse_fixture', createdHour: 0, expiresHour: 10000,
      details: { simBattle: true, realTimeBattle: true, simulationDisabled: true,
        actors: [corpse, witness('attacker_witness', 'attacker', 'raiders', 4),
          witness('defender_witness', 'defender', 'uprava', 34)] } });
    sim.save(true);
    assert.equal(read('wasteland-sim.json').worldZones.find(zone => zone.id === zoneId)
      .details.actors[0].itemRuntimeRecords?.pistol?.[0]?.id, 'ui_pistol_a1_b1',
    'Canonical world snapshot dropped per-instance weapon record before activation');
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    const loginResponse = await h.request('/api/auth/login', { method: 'POST', json: {
      login: account.login, password: account.password, deviceId: account.deviceId,
      deviceType: 'desktop', controlType: 'keyboard_mouse' } });
    assert.equal(loginResponse.statusCode, 200);
    const login = JSON.parse(loginResponse.body);
    assert(login.ok && login.token); account.token = login.token;
    await h.connectAndJoin(account);
    assert.equal(account.join.locationId, locationId);
    const body = account.join.worldState.enemies.find(actor => actor.name === corpse.name);
    assert(body?.dead, 'Saved corpse did not materialize');
    assert(Math.hypot(body.x - account.join.self.x, body.z - account.join.self.z) <= 4.4,
      'Saved corpse is outside loot interaction range');
    const before = read('saves.json'), worldBefore = read('wasteland-sim.json');
    assert.equal(worldBefore.worldZones.find(zone => zone.id === zoneId).details.actors[0].inventory[0].qty, 23);
    assert(worldBefore.worldZones.find(zone => zone.id === zoneId).details.actors[0].monetaryWalletEpoch,
      'Canonical corpse lost wallet epoch before looting');
    assert.equal(worldBefore.worldZones.find(zone => zone.id === zoneId).details.actors[0]
      .itemRuntimeRecords?.pistol?.[0]?.id, 'ui_pistol_a1_b1',
    'World actor lost per-instance weapon record during startup or join');
    const first = await h.socketAck(account.socket, 'lootEnemy', { enemyId: body.id,
      requested: [{ id: 'silver', qty: 10 }] });
    assert.equal(first.ok, true, `${first.error || 'Legacy corpse loot failed'}; canonical=${JSON.stringify(worldBefore.worldZones.find(zone => zone.id === zoneId).details.actors[0])}; logs=${h.serverLogs().slice(-1000)}`);
    const after = read('saves.json'), worldAfter = read('wasteland-sim.json');
    assert.equal(after.accounts[userId].marks, before.accounts[userId].marks + 10,
      'Accepted partial claim did not durably credit the account');
    assert.equal(after.monetaryLedger.totals.issued, before.monetaryLedger.totals.issued,
      'Legacy claim created premium/new cash');
    assert.equal(worldAfter.worldZones.find(zone => zone.id === zoneId).details.actors[0].inventory
      .some(row => row.id === 'silver'), false, 'Canonical corpse still owns cash after bag conversion');
    const bag = after.lootBags?.[locationId]?.find(row => row.sourceId === body.id);
    assert(bag?.loot.some(row => row.id === 'silver' && row.qty === 13),
      'Partial corpse claim did not preserve the remaining physical cash in its saved bag');
    assert.equal(bag.itemRuntimeRecords?.pistol?.[0]?.id, 'ui_pistol_a1_b1',
      'Saved NPC bag lost the original per-instance pistol record during world actor materialization');
    await h.stopServer(); h.closeSocket(account);
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    assert.equal(read('saves.json').accounts[userId].marks, after.accounts[userId].marks);
    await h.connectAndJoin(account);
    const second = await h.socketAck(account.socket, 'lootWorldContainer', { id: bag.id,
      requested: [{ id: 'silver', qty: 99 }, { id: 'scrap', qty: 2 }, { id: 'pistol', qty: 1 }] });
    assert.equal(second.ok, true, second.error || 'Saved bag was unavailable after restart');
    const settled = read('saves.json');
    assert.equal(settled.accounts[userId].marks, 23,
      `Saved bag completion credited ${settled.accounts[userId].marks}; taken=${JSON.stringify(second.items)}; migration=${JSON.stringify(settled.legacyCurrencyMigration?.diagnostics || {})}`);
    assert.equal(settled.monetaryLedger.totals.issued, before.monetaryLedger.totals.issued);
    const [pistolId, pistol] = Object.entries(settled.characters[userId][characterId].state.itemRuntime || {})
      .find(([, record]) => record?.baseId === 'pistol') || [];
    assert.equal(pistolId, 'ui_pistol_a1_b1', 'Original pistol identity was not preserved');
    assert.equal(pistol?.condition, 47, 'Original pistol condition was not preserved');
    assert.equal(pistol?.weaponMods?.barrel, 'barrel_suppressor', 'Original pistol modification was not preserved');
    assert.equal(settled.lootBags?.[locationId]?.some(row => row.id === bag.id) || false, false);
    const replay = await h.socketAck(account.socket, 'lootWorldContainer', { id: bag.id,
      requested: [{ id: 'silver', qty: 99 }] });
    assert.equal(replay.ok, false);
    assert.equal(read('saves.json').accounts[userId].marks, 23);
    console.log('Connected legacy corpse/bag transfer PASS: startup migration, Socket.IO, joint partial source/account, restart, final bag claim, replay, no premium.');
  } finally {
    h.closeSocket(account); await h.stopServer(); h.cleanupSync();
  }
}

(async () => {
  originalLegacyMigrationLeavesCanonicalWallet();
  oneClaim();
  partialReplayAndFaults();
  oldNpcBagTransfer();
  ambiguousCorpseStaysUnpaid();
  canonicalBagSurvivesStartupMigration();
  if (process.argv.includes('--network')) await connectedJourney();
  console.log('Legacy NPC corpse loot OK: startup migration leaves canonical actor; actual socket handler commits source and account without issuance.');
})().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
