#!/usr/bin/env node
'use strict';

// Real production server wrappers, world simulation and joint state journal.
// Only transport/authored setup is substituted; faults affect actual temp files.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const monetaryLedger = require('../src/server/monetary-ledger');
const monetaryCoverage = require('../src/server/monetary-coverage');
const { usesAuthoredWorldSites } = require('../src/server/authored-world-sites');
const worldItemMarketBridge = require('../src/server/world-item-market-bridge');
const rewardMarket = require('../src/server/reward-market');
const rewardBudgetControl = require('../src/server/reward-budget-control');
const selfProvisionBasis = require('../src/server/self-provision-basis');
const retiredMaterialsMigration = require('../src/server/retired-materials-migration');
const crypto = require('node:crypto');
const economyObservation = require('../src/server/economy-observation');
const ephemeralMoney = require('../src/server/ephemeral-money');
const ephemeralItems = require('../src/server/ephemeral-items');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { loadWorldEconomy } = require('../src/server/world-economy');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const economy = loadWorldEconomy(path.join(__dirname, '../data/kromka/economy.json'));
const itemCatalog = require('../src/server/kromka-tiers').readTieredCatalogs(path.join(__dirname, '../data')).itemCatalog.items;
const fixtureItemIds = new Set([...itemCatalog, ...retiredMaterialsMigration.RETIRED_ITEMS].map(row => row.id));
const clone = value => JSON.parse(JSON.stringify(value));
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}

function createRuntime({ playerMarks = 100, secondMarks = 20, actorMarks = 0, ownerJsonCacheMode = false } = {}) {
  const tempParent = fs.realpathSync(os.tmpdir());
  const directory = fs.mkdtempSync(path.join(tempParent, 'roa-economic-frame-'));
  const files = Object.fromEntries(['saves', 'world', 'dangerEcology', 'users', 'journal']
    .map(id => [id, path.join(directory, `${id}.json`)]));
  const writes = [], notifications = [], errors = [], transport = new Map();
  let fault = '', alwaysFail = false, faultHit = false;
  function fail(stage) {
    if (fault === stage && (alwaysFail || !faultHit)) { faultHit = true; throw new Error(`Injected ${stage} failure`); }
  }
  const writer = (file, data, options = {}) => {
    const component = Object.keys(files).find(id => files[id] === file) || 'unknown';
    fail(`before-${component}`);
    fs.writeFileSync(`${file}.tmp`, options.serializedJson ?? JSON.stringify(data), 'utf8');
    fs.renameSync(`${file}.tmp`, file);
    writes.push({ component, data: clone(data) });
    fail(`after-${component}`);
  };
  const fileSystem = { ...fs, unlinkSync(file) { if (file === files.journal) fail('remove-journal'); return fs.unlinkSync(file); } };
  const store = createKromkaStateStore({ fs: fileSystem, writeJsonAtomic: writer,
    writeSerializedJsonAtomic: (file, json) => writer(file, JSON.parse(json), { serializedJson: json }),
    ...(ownerJsonCacheMode ? {
      writePreparedJsonAtomic: (file, chunks) => {
        const json = Buffer.concat(chunks).toString('utf8'); writer(file, JSON.parse(json), { serializedJson: json });
      },
      ownerJsonVersion: (component, key, partition, _owner, value) => component === 'saves'
        && key === 'characters' && partition === savesDb.characters
        ? context.persistSaves.characterJsonVersions?.version(value) : undefined,
      verifyOwnerJsonCache: ownerJsonCacheMode === 'verify'
    } : {}),
    journalFile: files.journal, usersFile: files.users, savesFile: files.saves, worldFile: files.world,
    dangerEcologyFile: files.dangerEcology,
    durableIntent: true, onDeferredWriteError: error => errors.push(error.message) });
  const player = { id: 'socket_one', userId: 'user_one', characterId: 'char_one', marksOnAccount: true,
    inventory: [{ id: 'silver', qty: playerMarks }] };
  const second = { id: 'socket_two', userId: 'user_two', characterId: 'char_two', marksOnAccount: true,
    inventory: [{ id: 'silver', qty: secondMarks }] };
  const idle = { id: 'socket_idle', userId: 'user_idle', characterId: 'char_idle', marksOnAccount: true,
    inventory: [{ id: 'silver', qty: 3 }] };
  const players = new Map([player, second, idle].map(p => [p.id, p]));
  const actor = { id: 'npc_local', inventory: actorMarks ? [{ id: 'silver', qty: actorMarks }] : [], inventoryVersion: 3 };
  const room = { id: 'room', enemies: new Map([[actor.id, actor]]) }, rooms = new Map([[room.id, room]]);
  const savesDb = { accounts: {}, characters: {}, market: { orders: {}, shelves: {}, metrics: { issued: 0, burned: 0, transferred: 0 } } };
  savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState({}, economy.blackMarket), itemCatalog);
  for (const p of players.values()) {
    savesDb.accounts[p.userId] = { marks: p.inventory[0].qty, sin: 0 };
    savesDb.characters[p.userId] = { [p.characterId]: { state: { inventory: {} }, updatedAt: 1, summary: {} } };
    const socket = { emit: (event, data) => notifications.push({ id: p.id, event, data: clone(data), journal: fs.existsSync(files.journal) }) };
    transport.set(p.id, socket);
  }
  const context = vm.createContext({ console: { error: (...args) => errors.push(args.join(' ')) },
    Object, Number, String, Array, Map, Set, WeakMap, WeakSet, Math, Date, structuredClone, performance,
    savesDb, players, rooms, monetaryLedger, monetaryCoverage, usesAuthoredWorldSites, retiredMaterialsMigration,
    GLOBAL_MAP: {}, ZONE_RUNTIME: { cities: () => [] }, worldItemMarketBridge, rewardMarket, rewardBudgetControl, crypto,
    SERVER_REWARD_BUDGET_AUDITS: new WeakMap(), SERVER_ITEM_BASIS_FRAMES: new WeakMap(),
    serverRewardBudgetPolicyReady: false, selfProvisionBasis,
    SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(), serverBlackMarketStore: () => savesDb.blackMarket,
    economyObservation, ephemeralMoney, ephemeralItems, collectMonetaryCustody, WORLD_ECONOMY: economy,
    KROMKA_STATE_STORE: store, serverMonetaryReady: false, serverMonetaryAuditAt: 0,
    serverWorldPersistenceReady: false, serverEconomicMutationFrame: null,
    serverEcologyPersistenceReady: false, serverEcologyPersistenceRequested: false,
    dangerEcologyState: null,
    SERVER_PENDING_PLAYER_PERSISTENCE: new Set(), SERVER_DEFERRED_PLOT_PAYOUTS: new WeakMap(),
    SERVER_DEFERRED_PLOT_PAYERS: new WeakMap(), serverAccountMarksActive: () => true,
    serverNpcIsNaturalCreature: () => false, serverSinAccountFor: p => savesDb.accounts[p.userId],
    normalizeCharacterId: id => String(id || ''), ensureUserCharacterStore: id => savesDb.characters[id] || {},
    mergeAuthoritativeCharacterState: (previous, _client, p) => ({ ...previous, inventory: clone(p.inventory) }),
    summarizeState: state => ({ inventory: clone(state.inventory) }),
    serverBaseItemId: id => String(id || ''), SERVER_ITEM_IDS: new Set(fixtureItemIds),
    serverItemStackLimit: () => 1e9, clamp: (value, min, max) => Math.max(min, Math.min(max, value)),
    activePlayerPersistenceMetrics: { writeAttempts: 0, writeFailures: 0, rowsStaged: 0,
      coalescedWritesAvoided: 0, writeTotalMs: 0, writeMaxMs: 0 },
    io: { sockets: { sockets: transport } }, publicAuthoritativePlayerState: p => clone(p),
    serverConvertSinCassettes: () => 0
  });
  for (const name of ['sanitizeServerInventorySnapshot', 'serverInventoryQty', 'serverInventoryAdd', 'serverInventoryRemove',
    'serverItemBasisActive', 'serverItemBasisSnapshot', 'serverItemBasisOwner', 'serverStoreItemBasisOwner',
    'serverWithItemBasis', 'serverReplacePlayerInventory',
    'serverExactLegacyMarks',
    'serverStateInventoryWithout', 'serverNpcWalletMarks', 'serverNpcWalletCustody',
    'serverMonetaryActorSnapshot', 'serverLiveMonetaryActors', 'serverSyncRetiringNpcWallets',
    'serverMonetaryCounterSources', 'serverMonetaryCustody', 'serverMonetaryAdapterContract',
    'serverSyncMonetaryLedger', 'serverRecordMonetaryFlow', 'serverSyncWorldItemFlows',
    'persistSaves', 'serverPersistWorldSnapshot', 'serverRequireStateRecovery', 'serverQueueEconomicParticipants',
    'serverAfterEconomicCommit', 'serverRunWorldEconomicMutation', 'serverOnWorldEconomicAction',
    'persistActivePlayerStates', 'persistActivePlayerState', 'emitAuthoritativePlayerState']) {
    vm.runInContext(production(name), context);
  }
  if (ownerJsonCacheMode)
    context.persistSaves.characterJsonVersions = new (require('../src/server/owner-json-cache').OwnerJsonVersions)();
  const sim = createWastelandSimulation({ stateFile: files.world,
    getGlobalMap: () => ({ nodes: [], cells: {}, grid: { cols: 1, rows: 1, cellPoints: 1, cellKm: 10 } }),
    worldSimulationConfig: {}, sharedRewardMarket: true, itemIds: new Set(fixtureItemIds),
    getLiveMonetaryActors: () => context.serverLiveMonetaryActors(),
    persistSnapshot: snapshot => context.serverPersistWorldSnapshot(snapshot) });
  context.WASTELAND_SIM = sim;
  context.serverWorldPersistenceReady = true;
  sim.upsertSite({ id: 'fixture', type: 'settlement', locationId: 'randomAshGrove', owner: 'uprava',
    stockpile: { silver: 200, water: 10 } });
  const world = sim.state();
  savesDb.monetaryLedger = monetaryLedger.initialize(context.serverMonetaryCustody(), context.serverMonetaryCounterSources(), Date.now());
  context.serverMonetaryReady = true;
  context.persistSaves({ audit: true });
  writes.length = 0; notifications.length = 0; errors.length = 0;
  return { context, sim, world, savesDb, players, player, second, idle, actor, room, files, store, writes, notifications, errors,
    fault(stage, repeat = false) { fault = stage; alwaysFail = repeat; faultHit = false; },
    clearFault() { fault = ''; faultHit = false; },
    read: id => JSON.parse(fs.readFileSync(files[id], 'utf8')),
    cleanup() {
      const resolved = fs.realpathSync(directory);
      assert.equal(path.dirname(resolved), tempParent);
      assert.ok(path.basename(resolved).startsWith('roa-economic-frame-'));
      fs.rmSync(resolved, { recursive: true, force: true });
    }
  };
}

function runChecks() {
  // Nested mutation and inner writes collect exactly touched actors. Real
  // world.save cannot publish its component before the player debit finishes.
  {
    const r = createRuntime();
    try {
      const before = r.store.metrics().commits;
      const result = r.context.serverRunWorldEconomicMutation([r.player], () => {
        r.world.sites.fixture.stockpile.silver += 10;
        r.sim.save(true);
        assert.equal(r.writes.length, 0);
        r.context.serverInventoryRemove(r.player, 'silver', 10);
        r.context.persistActivePlayerState(r.player);
        return r.context.serverRunWorldEconomicMutation([r.second], () => {
          r.context.serverInventoryRemove(r.second, 'silver', 2);
          r.world.sites.fixture.stockpile.silver += 2;
          r.sim.save(true);
          r.context.persistSaves();
          r.context.emitAuthoritativePlayerState(r.second, { reason: 'fixture' });
          assert.equal(r.notifications.length, 0);
          return 'accepted';
        });
      });
      assert.equal(result, 'accepted');
      assert.equal(r.store.metrics().commits, before + 1);
      assert.deepEqual(r.writes.map(row => row.component), ['journal', 'world', 'saves']);
      assert.equal(r.read('saves').accounts.user_one.marks, 90);
      assert.equal(r.read('saves').accounts.user_two.marks, 18);
      assert.equal(r.read('world').sites.fixture.stockpile.silver, 212);
      assert.equal(r.context.activePlayerPersistenceMetrics.rowsStaged, 2);
      assert.equal(r.notifications.length, 1);
      assert.equal(r.sim.persistenceSnapshot(), null);
      assert.equal(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
    } finally { r.cleanup(); }
  }

  // A pre-existing dirty world cannot cause a no-op/read-only action to write.
  {
    const r = createRuntime();
    try {
      r.sim.withDeferredPersistence(() => r.sim.save(true));
      const sequence = r.sim.deferredPersistenceRequestSequence();
      assert.ok(r.sim.persistenceSnapshot());
      r.context.serverRunWorldEconomicMutation([r.player], () => 'read-only');
      assert.equal(r.writes.length, 0);
      assert.equal(r.sim.deferredPersistenceRequestSequence(), sequence);
      assert.throws(() => r.context.serverRunWorldEconomicMutation([r.player], () => Promise.resolve()), /synchronous/);
      assert.equal(r.context.serverEconomicMutationFrame, null);
    } finally { r.cleanup(); }
  }

  // Explicit saves-only work with no world mutation still commits its touched
  // wallet. World-only work with no player commits jointly, including saves.
  for (const worldOnly of [false, true]) {
    const r = createRuntime();
    try {
      r.context.serverRunWorldEconomicMutation(worldOnly ? [] : [r.player], () => {
        if (worldOnly) {
          r.world.sites.fixture.stockpile.silver += 7;
          r.world.monetaryMetrics.issued += 7;
          r.sim.save(true);
        } else {
          r.context.serverInventoryRemove(r.player, 'silver', 7);
          r.context.serverRecordMonetaryFlow('fixture-cost', { burned: 7 });
          r.context.persistActivePlayerState(r.player);
        }
      });
      assert.equal(r.read('saves').accounts.user_one.marks, worldOnly ? 100 : 93);
      assert.equal(r.context.activePlayerPersistenceMetrics.rowsStaged, worldOnly ? 0 : 1);
      if (worldOnly) {
        assert.equal(r.read('world').sites.fixture.stockpile.silver, 207);
        assert.equal(r.read('saves').monetaryLedger.sources['world-sim'].totals.issued, 7);
      }
    } finally { r.cleanup(); }
  }

  // Transport callbacks run after acceptance. Their failure cannot turn a
  // committed debit into a rollback or keep its actor in the retry registry.
  {
    const r = createRuntime();
    try {
      const result = r.context.serverRunWorldEconomicMutation([r.player], () => {
        r.context.serverInventoryRemove(r.player, 'silver', 1);
        r.context.serverRecordMonetaryFlow('fixture-cost', { burned: 1 });
        r.context.persistActivePlayerState(r.player);
        r.context.serverAfterEconomicCommit(() => { throw new Error('Injected post-commit notification failure'); });
        return 'committed';
      });
      assert.equal(result, 'committed');
      assert.equal(r.read('saves').accounts.user_one.marks, 99);
      assert.equal(r.read('saves').monetaryLedger.totals.burned, 1);
      assert.equal(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
      assert.equal(r.store.needsRecovery(), false);
      assert.equal(r.errors.length, 1);
      assert.ok(r.errors[0].includes('post-commit notification failure'));
    } finally { r.cleanup(); }
  }

  // Real file faults before publication reject the frame; every post-prepare
  // fault is accepted as durable intent and repaired before another mutation.
  for (const stage of ['before-journal', 'after-journal', 'before-world', 'after-world', 'before-saves', 'after-saves', 'remove-journal']) {
    const r = createRuntime();
    try {
      const oldLedger = r.savesDb.monetaryLedger, oldEphemeral = r.savesDb.ephemeralMonetaryCustody;
      const mutate = () => {
        r.context.serverInventoryRemove(r.player, 'silver', 10);
        r.world.sites.fixture.stockpile.silver += 10;
        r.sim.save(true);
        r.context.persistActivePlayerState(r.player);
        r.context.serverAfterEconomicCommit(() => r.notifications.push({ event: 'accepted' }));
      };
      r.fault(stage, true);
      if (stage === 'before-journal') {
        assert.throws(() => r.context.serverRunWorldEconomicMutation([r.player], mutate), /before-journal/);
        assert.equal(r.savesDb.monetaryLedger, oldLedger);
        assert.equal(r.savesDb.ephemeralMonetaryCustody, oldEphemeral);
        assert.equal(r.read('world').sites.fixture.stockpile.silver, 200);
        assert.equal(r.read('saves').accounts.user_one.marks, 100);
        assert.equal(r.notifications.length, 0);
        assert.equal(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.size, 1);
        assert.ok(r.sim.persistenceSnapshot());
        r.clearFault();
        r.context.persistSaves({ audit: true });
      } else {
        assert.doesNotThrow(() => r.context.serverRunWorldEconomicMutation([r.player], mutate));
        assert.equal(r.notifications.length, 1, 'Durable intent was treated as rolled back');
        assert.equal(r.store.needsRecovery(), true);
        assert.equal(r.sim.persistenceSnapshot(), null, 'Accepted exact world snapshot was not acknowledged');
        r.fault('before-world', true);
        let nextMutation = false;
        assert.throws(() => r.context.serverRunWorldEconomicMutation([r.player], () => { nextMutation = true; }), /Injected/);
        assert.equal(nextMutation, false, 'A blocked recovery allowed a later economic mutation');
        r.clearFault();
        r.context.serverRequireStateRecovery();
      }
      assert.equal(r.read('world').sites.fixture.stockpile.silver, 210);
      assert.equal(r.read('saves').accounts.user_one.marks, 90);
      assert.equal(r.store.needsRecovery(), false);
      assert.equal(r.context.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
      assert.equal(r.read('saves').monetaryLedger.totals.issued, 0);
      assert.equal(r.read('saves').monetaryLedger.totals.burned, 0);
      const recovered = createKromkaStateStore({ fs, writeJsonAtomic: (file, value) => {
        fs.writeFileSync(`${file}.tmp`, JSON.stringify(value)); fs.renameSync(`${file}.tmp`, file);
      }, journalFile: r.files.journal, usersFile: r.files.users, savesFile: r.files.saves, worldFile: r.files.world, durableIntent: true });
      assert.equal(recovered.recover(), false);
      assert.equal(r.read('world').sites.fixture.stockpile.silver + r.read('saves').accounts.user_one.marks, 300);
    } finally { r.cleanup(); }
  }

  // The actual socket adapter sends success only after the accepted joint
  // commit, including a path that forgot to request an explicit player save.
  {
    const r = createRuntime(), handlers = new Map(), acknowledgments = [];
    try {
      const socket = { id: r.player.id, on: (event, handler) => handlers.set(event, handler) };
      r.context.serverOnWorldEconomicAction(socket, 'fixtureTransfer', (_data, ack) => {
        r.context.serverInventoryRemove(r.player, 'silver', 3);
        r.world.sites.fixture.stockpile.silver += 3;
        r.sim.save(true);
        ack({ ok: true });
        assert.equal(acknowledgments.length, 0);
      });
      handlers.get('fixtureTransfer')({}, payload => {
        acknowledgments.push(payload);
        assert.equal(r.read('saves').accounts.user_one.marks, 97);
        assert.equal(r.read('world').sites.fixture.stockpile.silver, 203);
      });
      assert.deepEqual(acknowledgments, [{ ok: true }]);
    } finally { r.cleanup(); }
  }
  console.log('World economic mutation OK: production frame/socket wrappers + real world/joint journal; nested exact participants, no read-only write, pre-prepare retry, all component faults/recovery, durable intent and post-commit notification ordering.');
}

function runReconnectAndSettlementChecks() {
  const { migrateAccountMarks } = require('../src/server/account-marks-migration');
  // Use the registered production join adapter and production account loader.
  // Transport/authentication identity is supplied by this isolated fixture;
  // the pending-holder barrier, migration, staging and journal remain real.
  for (const sameCharacter of [true, false]) {
    const r = createRuntime(), c = r.context, handlers = new Map(), acknowledgments = [];
    try {
      Object.assign(c, { migrateAccountMarks });
      for (const name of ['serverInventorySetRows', 'serverLoadAccountMarks'])
        vm.runInContext(production(name), c);
      r.fault('before-journal', true);
      assert.throws(() => c.serverRunWorldEconomicMutation([r.player], () => {
        c.serverInventoryRemove(r.player, 'silver', 10);
        r.world.sites.fixture.stockpile.silver += 10;
        r.sim.save(true);
        c.persistActivePlayerState(r.player);
      }), /before-journal/);
      assert.equal(c.serverInventoryQty(r.player.inventory, 'silver'), 90);
      assert.equal(r.read('saves').accounts.user_one.marks, 100);
      r.players.delete(r.player.id);
      const characterId = sameCharacter ? r.player.characterId : 'char_alt';
      if (!sameCharacter) r.savesDb.characters.user_one[characterId] = {
        state: { inventory: {} }, updatedAt: 1, summary: {}
      };
      // Even a caller bypassing join must not combine a stale loaded holder
      // with the still-pending disconnected account holder.
      const bypass = { ...r.player, id: 'bypass_socket', characterId,
        inventory: [{ id: 'silver', qty: 100 }] };
      r.players.set(bypass.id, bypass);
      assert.throws(() => c.persistActivePlayerState(bypass), /detached account holder/);
      assert.equal(r.read('saves').accounts.user_one.marks, 100);
      assert.equal(r.read('world').sites.fixture.stockpile.silver, 200);
      r.players.delete(bypass.id);
      c.SERVER_PENDING_PLAYER_PERSISTENCE.delete(bypass);

      let joinEntered = 0, joined;
      const socket = { id: 'reconnect_socket', on: (event, handler) => handlers.set(event, handler) };
      c.serverOnWorldEconomicAction(socket, 'join', (_data, ack) => {
        joinEntered++;
        joined = { ...r.player, id: socket.id, characterId, marksOnAccount: false, inventory: [] };
        assert.equal(c.serverLoadAccountMarks(joined), true);
        r.players.set(joined.id, joined);
        ack({ ok: true, marks: c.serverInventoryQty(joined.inventory, 'silver') });
      });
      handlers.get('join')({}, payload => acknowledgments.push(payload));
      assert.equal(joinEntered, 0, 'Join loaded an account before its pending holder was durable');
      assert.equal(acknowledgments[0].ok, false);
      assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.has(r.player), true);
      r.clearFault();
      handlers.get('join')({}, payload => acknowledgments.push(payload));
      assert.equal(joinEntered, 1);
      assert.deepEqual(acknowledgments[1], { ok: true, marks: 90 });
      assert.equal(r.read('saves').accounts.user_one.marks, 90);
      assert.equal(r.read('world').sites.fixture.stockpile.silver, 210);
      assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
      c.serverRunWorldEconomicMutation([joined], () => {
        c.serverInventoryRemove(joined, 'silver', 20);
        c.serverRecordMonetaryFlow('fixture-reconnected-cost', { burned: 20 });
        c.persistActivePlayerState(joined);
      });
      assert.equal(c.serverInventoryQty(joined.inventory, 'silver'), 70);
      const saved = r.read('saves');
      assert.equal(saved.accounts.user_one.marks, 70);
      assert.equal(r.read('world').sites.fixture.stockpile.silver, 210);
      assert.equal(saved.monetaryLedger.totals.issued, 0);
      assert.equal(saved.monetaryLedger.totals.burned, 20);
      c.persistSaves({ audit: true });
      assert.equal(r.read('saves').monetaryLedger.lastAudit.gap, 0);
      const restarted = createKromkaStateStore({ fs, writeJsonAtomic: (file, value) => {
        fs.writeFileSync(`${file}.tmp`, JSON.stringify(value)); fs.renameSync(`${file}.tmp`, file);
      }, journalFile: r.files.journal, usersFile: r.files.users, savesFile: r.files.saves,
      worldFile: r.files.world, durableIntent: true });
      assert.equal(restarted.recover(), false);
      assert.equal(r.read('saves').accounts.user_one.marks, 70);
    } finally { r.cleanup(); }
  }

  // Run an actual completion and payout, rather than timing the owner lookup
  // in isolation. Count traversals of the whole character store, which is a
  // stable complexity contract regardless of machine speed or writer latency.
  {
    const r = createRuntime(), c = r.context;
    try {
      const rewardMarket = require('../src/server/reward-market');
      const activityRewardGroups = require('../src/server/activity-reward-groups');
      const { accountFor: sinAccountFor } = require('../src/server/account-sin');
      const { creditShelfSilver } = require('../src/server/faction-market');
      const catalogs = require('../src/server/kromka-tiers').readTieredCatalogs(path.join(__dirname, '../data'));
      r.players.clear();
      r.savesDb.characters = {};
      r.savesDb.accounts = {};
      const characterStore = r.savesDb.characters, participantIds = [];
      for (let index = 0; index < 10000; index++) {
        const userId = `bench_user_${index}`, characterId = `bench_char_${index}`;
        characterStore[userId] = { [characterId]: { state: { inventory: {}, lastVisitedSettlementId: 'settlement' },
          updatedAt: 1, summary: {} } };
        r.savesDb.accounts[userId] = { marks: index < 100 ? 10 : 0, sin: 0 };
        if (index < 100) {
          participantIds.push(characterId);
          const player = { id: `bench_socket_${index}`, userId, characterId, marksOnAccount: true,
            inventory: [{ id: 'silver', qty: 10 }], lastVisitedSettlementId: 'settlement' };
          r.players.set(player.id, player);
        }
      }
      // The last participant's historical duplicate is ambiguous and must
      // remain ineligible even though its live account is otherwise valid.
      characterStore.bench_user_9999.bench_char_99 = { state: { inventory: {} }, updatedAt: 1, summary: {} };
      const market = rewardMarket.attachCatalog(rewardMarket.normalizeState({}, economy.blackMarket), catalogs.itemCatalog.items);
      r.savesDb.blackMarket = market;
      Object.assign(c, { rewardMarket, activityRewardGroups, sinAccountFor,
        SERVER_MARKET_CHARACTER_ACCOUNTS: new Map(), SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(),
        ZONE_RUNTIME: { cities: () => [], cityOf: id => id === 'settlement' ? { title: 'Ключи' } : null },
        serverAccountSinActive: () => true, serverRoomTier: () => 3,
        locationPvpMode: () => 'pvpBlack', roomLocation: () => ({ pvpMode: 'pvpBlack' }),
        serverBlackMarketStore: () => market, serverAuctionStore: () => r.savesDb.market,
        marketCreditShelfSilver: creditShelfSilver, serverMarkBlackMarketDirty: () => {} });
      for (const name of ['serverSinAccountFor', 'serverPayMarketProceeds', 'serverActivityRewardParticipants',
        'serverPveBalanceCharacterOwner', 'serverSettlePveBalance']) vm.runInContext(production(name), c);
      r.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), Date.now());
      c.persistSaves({ audit: true });
      let ownerTraversals = 0;
      c.Object = new Proxy(Object, { get(target, property, receiver) {
        if (property === 'entries') return value => {
          if (value === characterStore) ownerTraversals++;
          return Object.entries(value);
        };
        return Reflect.get(target, property, receiver);
      } });
      const startedAt = performance.now();
      const group = c.serverSettlePveBalance(r.room, { eventId: 'hundred_player_completion',
        now: Date.now(), participantIds, baseMarks: 10000 });
      const elapsedMs = Math.round(performance.now() - startedAt);
      assert.equal(ownerTraversals, 1, 'Completion rescanned every account for individual recipients');
      assert.equal(Object.keys(group.awards).length, 99);
      assert.equal(group.awards.bench_char_99, undefined, 'Ambiguous ownership received a payout');
      assert(Object.values(group.awards).every(award => award.paidAt > 0));
      const saved = r.read('saves');
      for (const [characterId, award] of Object.entries(group.awards))
        assert.equal(saved.accounts[group.owners[characterId]].marks, 10 + award.marks);
      const paid = clone(saved.accounts), issued = saved.blackMarket.metrics.issued;
      const repeat = c.serverSettlePveBalance(r.room, { eventId: group.eventId });
      assert.equal(repeat, group);
      assert.equal(ownerTraversals, 1, 'Paid replay repeated the ownership scan');
      assert.deepEqual(r.read('saves').accounts, paid);
      assert.equal(r.savesDb.blackMarket.metrics.issued, issued);
      console.log(`PvE completion ownership OK: 100 participants, 10000 accounts, one traversal, 99 unambiguous payouts; complete joint commit ${elapsedMs}ms.`);
    } finally { r.cleanup(); }
  }
  console.log('Economic reconnect OK: same/alternate character, registered join barrier, rejected stale bypass, pending wallet retry, account90 then70, world210, no extra issuance and restart.');
}

module.exports = { createRuntime, clone };
if (require.main === module) {
  if (!process.argv.includes('--reconnect-and-settlement')) runChecks();
  runReconnectAndSettlementChecks();
}
