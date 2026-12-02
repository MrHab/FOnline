#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const opening = require('../src/server/item-custody-opening');
const flows = require('../src/server/world-item-flows');
const exploration = require('../src/server/exploration-caches');
const { createRuntime } = require('./check-world-economic-mutation');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const clone = value => structuredClone(value);
const record = (suffix, loaded = 0) => ({ id: `ui_pistol_${suffix}_one`, baseId: 'pistol', loaded, condition: 100, weaponMods: {} });
const baseIdOf = value => String(value || '').replace(/^ui_([a-zA-Z0-9]+)_[a-z0-9]+_[a-z0-9]+$/, '$1');
const itemIds = new Set(['water', 'ammo9', 'pistol', 'leather', 'scrap', 'artifactFlux', 'blue']);
const options = { now: 10000, baseIdOf, isItem: id => itemIds.has(id), ammoTypeOf: id => id === 'pistol' ? 'ammo9' : '',
  runtimeAmmo(record, base) {
    if (base !== 'pistol') return null;
    if (!Number.isSafeInteger(record.loaded) || record.loaded < 0 || record.loaded > 12
      || baseIdOf(record.baseId || record.weaponId || base) !== base) throw new Error('Invalid owned magazine');
    return { id: 'ammo9', qty: record.loaded };
  } };

function canonicalOwners() {
  const held = record('held', 7), stored = record('stored', 2), baseGun = record('base', 1), clanGun = record('clan', 2);
  const ask = record('ask', 4), shelf = record('shelf', 5), reward = record('reward', 6), bag = record('bag', 8), ground = record('ground', 9);
  const cacheId = Object.keys(exploration.stageOpen({ entries: {} }, { ownerId: 'character', locationId: 'settlement', defId: 'once',
    now: 1, loot: [{ id: 'water', qty: 6 }] }).state.entries)[0];
  const saves = { characters: { user: {
    offline: { state: { inventory: { [held.id]: 1, leather: 1, ammo9: 5, artifactFlux: 1 }, equipment: { weapon: held.id, armor: 'leather' },
      itemRuntime: { [held.id]: held, [record('stale').id]: record('stale', 12) },
      factionStorages: { uprava: { [stored.id]: 1, ammo9: 3 } }, factionStorageRuntime: { uprava: { [stored.id]: stored } },
      storage: { water: 999 }, artifactRecords: [{ id: 'claimed-field', itemId: 'artifactFlux' }], artifactSlots: ['claimed-field'],
      worldState: { enemies: [{ inventory: [{ id: 'water', qty: 999 }] }] } } },
    live: { state: { inventory: { water: 999 } } }
  } }, personalBases: { user: { inventory: { pistol: 1, water: 2 }, inventoryRuntime: { [baseGun.id]: baseGun }, jobs: [{ output: { water: 999 } }] } },
  kromkaClans: { clans: { clan: { storage: { pistol: 1, water: 3 }, storageRuntime: { [clanGun.id]: clanGun } } } },
  market: { orders: { stale: { side: 'sell', itemId: 'water', qty: 999 } } },
  markets: { migratedAt: 1, books: { settlement: { orders: { ask: { side: 'sell', itemId: 'pistol', qty: 1, records: [ask] },
    bid: { side: 'buy', itemId: 'water', qty: 999, escrow: 999 } }, shelves: { user: { items: [{ itemId: 'pistol', qty: 1, records: [shelf] }] } } } },
    legacyShelves: { user: { items: [{ itemId: 'water', qty: 5 }] } } },
  blackMarket: { stock: { water: [{ qty: 2 }], pistol: [{ qty: 1, record: reward }] },
    itemFlows: { startedAt: 1, byItem: { water: { opening: 999, world: 8, consumed: 4 } } } },
  lootBags: { loaded: [{ id: 'bag', loot: [{ id: 'water', qty: 999 }], expiresAt: 999999 }],
    unloaded: [{ id: 'bag', loot: [{ id: 'pistol', qty: 1 }], itemRuntimeRecords: { pistol: [bag] }, expiresAt: 1 }] },
  groundDrops: { unloaded: [{ id: 'ground', itemId: 'pistol', qty: 1, itemRuntimeRecords: [ground], createdAt: 1 }] },
  explorationCaches: { entries: { [cacheId]: { ownerId: 'character', locationId: 'settlement', defId: 'once', openedAt: 1, claimedAt: 0,
    loot: [{ id: 'water', qty: 6 }], itemRecords: {} } } },
  worldBosses: { boss: { reward: { contents: { box: { loot: [{ id: 'water', qty: 7 }] } }, claimed: [] } } },
  anomalyBirths: { locations: { settlement: { artifacts: { field: { id: 'field', itemId: 'artifactFlux' },
    claimed: { id: 'claimed-field', itemId: 'artifactFlux' } } } }, npcClaims: { npc: { id: 'npc', itemId: 'artifactFlux', consumedAt: 0 } } },
  kromkaSieges: { events: { siege: { challengers: [{ clanId: 'clan', pledge: { water: 9, silver: 30 } }] } } },
  accounts: { user: { sin: 999, marks: 999 } }, sinExchange: { orders: { credit: { side: 'sell', itemId: 'blue', qty: 999 } } },
  artifactMarketRuntime: { metadata: { artifact: { itemId: 'artifactFlux' } } },
  ephemeralItemCustody: { version: 1, capturedAt: 1, owners: { witness: { rows: [{ id: 'water', qty: 999 }] } } },
  worldItemFlowHead: { version: 1, epoch: 'test', byItem: {} }, worldSiteItemOpeningHead: { water: 25 } };
  const worldActor = { id: 'actor', monetaryWalletEpoch: 'actor_epoch', inventory: [{ id: 'water', qty: 4 }] };
  const world = { sites: { a: { stockpile: { water: .1, silver: 100 }, monetaryEpochs: { treasury: 'site_a' },
    retailMarkets: { merchant: { monetaryEpoch: 'retail_a', stock: [{ id: 'water', qty: 2 }] } } },
    b: { stockpile: { water: .2 }, monetaryEpochs: { treasury: 'site_b' } } },
    parties: { party: { cargo: { water: 3 }, inventory: [{ id: 'water', qty: 4 }],
      monetaryEpochs: { cargo: 'cargo', inventory: 'inventory' }, actorSnapshots: [worldActor] } },
    worldZones: [{ id: 'zone', status: 'active', details: { actors: [{ ...worldActor, inventory: [{ id: 'water', qty: 5 }] }] } }],
    retiredWorldSites: { sites: { a: { stockpile: { water: 999 }, monetaryEpochs: { treasury: 'site_a' } } } },
    itemRetirementHoldings: { retained: { goods: [{ id: 'water', qty: '0.4' }], inventory: [{ id: 'water', qty: 999 }], status: 'frozen' } },
    itemFlowMetrics: flows.normalize(null, { epoch: 'test' }), siteItemOpening: { fractionalHead: { water: '0.3' } } };
  const player = { userId: 'user', characterId: 'live', inventory: [{ id: 'water', qty: 2 }, { id: 'ammo9', qty: 2 }],
    equipment: { weapon: 'pistol', armor: 'leather' }, equipmentRuntime: { weapon: 'pistol' },
    serverCombat: { weapons: { pistol: { weaponId: 'pistol', loaded: 3 } } } };
  const room = { id: 'loaded', enemies: new Map([['rendered', { id: 'rendered', worldBattleActorId: 'actor', monetaryWalletEpoch: 'actor_epoch',
    inventory: [{ id: 'water', qty: 6 }, { id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 6 }], equipment: { weapon: 'pistol' },
    loot: [{ id: 'water', qty: 999 }], traderStock: [{ id: 'water', qty: 999 }] }]]),
    lootBags: new Map(), groundItems: new Map(), containers: new Map([['template', { loot: [{ id: 'water', qty: 999 }] }]]) };
  const input = { ...options, saves, world, players: [player], rooms: [room], dangerEcology: { lairs: { lair: { loot: [{ id: 'water', qty: 8 }] } } } };
  const before = clone({ saves, world, player, room }), snapshot = opening.capture(undefined, input);
  assert.deepEqual({ saves, world, player, room }, before, 'Opening changed an actual owner or an existing flow');
  assert.equal(snapshot.byCustody.characters.pistol, '2', 'Persisted equipped weapon counted twice or live equipment omitted');
  assert.equal(snapshot.byCustody.characters.leather, '2');
  assert.equal(snapshot.byCustody.characters.ammo9, '17', 'Owned magazines or reserve/old runtime dedup failed');
  assert.equal(snapshot.byCustody.characterStorage.ammo9, '5');
  assert.equal(snapshot.byCustody.characterStorage.water, undefined);
  assert.equal(snapshot.byCustody.personalBases.ammo9, '1');
  assert.equal(snapshot.byCustody.clans.ammo9, '2');
  assert.equal(snapshot.byCustody.auctionEscrow.ammo9, '4');
  assert.equal(snapshot.byCustody.auctionShelves.ammo9, '5');
  assert.equal(snapshot.byCustody.auctionShelves.water, '5');
  assert.equal(snapshot.byCustody.rewardStock.ammo9, '6');
  assert.equal(snapshot.byCustody.worldStockpiles.water, '0.3');
  assert.equal(snapshot.byCustody.worldActors.water, '6', 'Live/zone/roster mirrors became extra stock');
  assert.equal(snapshot.byCustody.worldActors.ammo9, '6', 'NPC cosmetic gun created a hidden magazine');
  assert.equal(snapshot.byCustody.worldRetirement.water, '0.4');
  assert.equal(snapshot.byCustody.lootBags.ammo9, '8');
  assert.equal(snapshot.byCustody.lootBags.water, undefined, 'Loaded empty room failed to replace saved bag mirror');
  assert.equal(snapshot.byCustody.groundDrops.ammo9, '9');
  assert.equal(snapshot.byCustody.explorationRemainders.water, '6');
  assert.equal(snapshot.byCustody.bossRemainders.water, '7');
  assert.equal(snapshot.byCustody.lairRemainders.water, '8');
  assert.equal(snapshot.byCustody.siegePledges.water, '9');
  assert.equal(snapshot.byItem.artifactFlux, '3', 'Artifact inventory metadata was counted as a new physical instance');
  assert.equal(snapshot.byItem.blue, undefined, 'Account exchange credit became physical cassettes');
  assert.equal(snapshot.byItem.silver, undefined);
  assert.deepEqual(snapshot.unresolved, []);
  assert.equal(snapshot.reconciliation, 'not-performed');
  assert.equal(snapshot.owners, undefined, 'Opening duplicated all owner inventories in saves');
  assert.deepEqual(snapshot.flowHeads.market.byItem, saves.blackMarket.itemFlows.byItem);
  assert.deepEqual(snapshot.flowHeads.world, flows.snapshot(world.itemFlowMetrics));
  const noScan = new Proxy({}, { get() { throw new Error('Existing opening rescanned live state'); } });
  assert.equal(opening.capture(snapshot, noScan), snapshot);
  assert.throws(() => { snapshot.byItem.water = '1'; }, TypeError);
  const saved = JSON.parse(JSON.stringify(snapshot));
  assert.equal(opening.capture(saved, noScan), saved);
  const corrupt = clone(snapshot); corrupt.byItem.water = '123';
  assert.throws(() => opening.capture(corrupt, input), /integrity/);
  assert.throws(() => opening.capture(null, input), /Invalid immutable/);
}

function uncertainty() {
  const same = record('duplicate', 4);
  const snapshot = opening.capture(undefined, { ...options, saves: {
    personalBases: { owner: { inventory: { pistol: 1, unknownOre: 2, water: -1 }, inventoryRuntime: { [same.id]: same } } },
    kromkaClans: { clans: { clan: { storage: { pistol: 1 }, storageRuntime: { [same.id]: same } } } },
    lootBags: { room: [{ id: 'bad', loot: [{ id: 'pistol', qty: 1 }], itemRuntimeRecords: { pistol: [record('bad', 1000)] } }] }
  }, world: { worldZones: [{ id: 'a', status: 'active', details: { actors: [{ id: 'actor', monetaryWalletEpoch: 'epoch', inventory: [{ id: 'water', qty: 1 }] }] } },
    { id: 'b', status: 'active', details: { actors: [{ id: 'actor', monetaryWalletEpoch: 'epoch', inventory: [{ id: 'water', qty: 2 }] }] } }] } });
  const reasons = new Set(snapshot.unresolved.map(row => row.reason));
  for (const reason of ['invalidItemQuantity', 'unknownItem', 'unprovenLoadedMagazine', 'instanceHasMultipleOwners', 'conflictingOwnerMirrors'])
    assert(reasons.has(reason), reason);
  assert.equal(snapshot.byItem.unknownOre, '2', 'Unknown SKU quantity was silently erased');
  assert.equal(snapshot.byCustody.worldActors, undefined, 'Ambiguous mirrors were arbitrarily chosen');
  const many = opening.capture(undefined, { ...options, saves: { lootBags: { room: Array.from({ length: 200 }, (_, id) => ({ id: String(id), loot: [{ id: 'water', qty: -1 }] })) } } });
  assert.equal(many.unresolved[0].count, 200);
  assert.equal(many.unresolved[0].examples.length, 3, 'Diagnostics grew with all raw inventories');
  const extra = record('extra', 5);
  const ambiguous = opening.capture(undefined, { ...options, saves: { personalBases: { owner: {
    inventory: { pistol: 1 }, inventoryRuntime: { [same.id]: same, [extra.id]: extra }
  } } } });
  assert.equal(ambiguous.byItem.ammo9, undefined, 'Ambiguous runtime records arbitrarily contributed a magazine');
  assert(ambiguous.unresolved.some(row => row.reason === 'tooManyOwnedRuntimeRecords'));
  for (const source of ['lootBag', 'auction']) {
    const saves = source === 'lootBag'
      ? { lootBags: { room: [{ id: 'extra-records', loot: [{ id: 'pistol', qty: 1 }], itemRuntimeRecords: { pistol: [same, extra] } }] } }
      : { market: { orders: { ask: { side: 'sell', itemId: 'pistol', qty: 1, records: [same, extra] } } } };
    const snapshot = opening.capture(undefined, { ...options, saves });
    assert.equal(snapshot.byItem.pistol, '1', `${source}: ambiguous magazines removed an actual gun`);
    assert.equal(snapshot.byItem.ammo9, undefined, `${source}: chose the first of two ambiguous magazines`);
    assert(snapshot.unresolved.some(row => row.reason === 'tooManyOwnedRuntimeRecords'));
  }
}

function boundedScale() {
  const characters = {};
  for (let index = 0; index < 10000; index++) characters[`user_${index}`] = {
    [`char_${index}`]: { state: { inventory: { water: 2, scrap: 3 }, equipment: {} } }
  };
  const started = performance.now(), snapshot = opening.capture(undefined, { ...options, saves: { characters } });
  const elapsed = performance.now() - started, bytes = Buffer.byteLength(JSON.stringify(snapshot));
  assert.equal(snapshot.ownerCount, 10000);
  assert.equal(snapshot.byItem.water, '20000'); assert.equal(snapshot.byItem.scrap, '30000');
  assert.equal(snapshot.owners, undefined);
  const noScan = new Proxy({}, { get() { throw new Error('Ten thousand owners rescanned on restart'); } });
  assert.equal(opening.capture(snapshot, noScan), snapshot);
  console.log(`Item custody opening scale: 10000 distinct saved characters, ${elapsed.toFixed(1)} ms fresh capture, ${bytes} serialized bytes; existing snapshot returned without scanning.`);
}

function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name); return source.slice(start, end + 2);
}
function actualAdapterAndJournal() {
  for (const stage of ['', 'before-journal', 'after-journal']) {
    const r = createRuntime(), c = r.context;
    try {
      c.itemCustodyOpening = opening; c.SERVER_WEAPONS = { pistol: { ammoType: 'ammo9', magSize: 12 } };
      c.serverBaseItemId = baseIdOf;
      c.SERVER_ITEM_IDS.add('ammo9'); c.SERVER_ITEM_IDS.add('pistol');
      c.sanitizeServerWeaponModifications = mods => mods;
      c.serverApplyWeaponModificationEffects = weapon => weapon;
      for (const name of ['serverRuntimeItemKey', 'serverItemCustodyRuntimeAmmo', 'serverEnsureItemCustodyOpening']) vm.runInContext(production(name), c);
      assert.equal(c.serverItemCustodyRuntimeAmmo(record('valid', 3), 'pistol').qty, 3);
      assert.throws(() => c.serverItemCustodyRuntimeAmmo({ ...record('valid', 3), id: 'not-a-runtime-id' }, 'pistol'), /identity/);
      assert.throws(() => c.serverItemCustodyRuntimeAmmo({ ...record('valid', 3), itemRuntimeId: record('other').id }, 'pistol'), /identity/);
      const oldFlows = clone(r.savesDb.blackMarket.itemFlows);
      let snapshot;
      const capture = () => c.serverRunWorldEconomicMutation([], () => {
        c.serverSyncWorldItemFlows(); snapshot = c.serverEnsureItemCustodyOpening(10000);
        r.sim.save(true); c.persistSaves({ audit: true });
      });
      if (stage) r.fault(stage, true);
      if (stage === 'before-journal') {
        assert.throws(capture, /before-journal/);
        assert.equal(r.read('saves').itemCustodyOpening, undefined);
        r.clearFault(); c.persistSaves({ audit: true });
      } else {
        assert.doesNotThrow(capture);
        if (stage === 'after-journal') { assert(r.store.needsRecovery()); r.clearFault(); c.serverRequireStateRecovery(); }
      }
      assert.deepEqual(r.read('saves').itemCustodyOpening, snapshot);
      assert.deepEqual(r.savesDb.blackMarket.itemFlows, oldFlows, 'Opening emitted historical item flows');
      assert.equal(snapshot.provenance, 'cutover-unknown-acquisition');
      r.savesDb.itemCustodyOpening = JSON.parse(JSON.stringify(snapshot));
      const prior = r.savesDb.itemCustodyOpening;
      const state = c.WASTELAND_SIM.state;
      c.WASTELAND_SIM.state = () => { throw new Error('Retained startup opening rescanned world'); };
      assert.equal(c.serverEnsureItemCustodyOpening(20000), prior);
      c.WASTELAND_SIM.state = state;
    } finally { r.cleanup(); }
  }
}

async function networkStartup() {
  const h = require('./check-combat-runtime');
  const read = name => JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, name), 'utf8'));
  const write = (name, value) => fs.writeFileSync(path.join(h.DATA_DIR, name), JSON.stringify(value), 'utf8');
  let account;
  try {
    await h.startServer();
    account = await h.registerAccount('opening', 'custody'); await h.connectAndJoin(account); h.closeSocket(account);
    await h.stopServer();
    const saves = read('saves.json');
    const user = Object.keys(saves.characters).find(user => Object.keys(saves.characters[user] || {}).length);
    assert(user, 'Fixture character was not saved');
    const character = Object.values(saves.characters[user])[0], weapon = record('cutover', 1);
    character.state.inventory = { [weapon.id]: 1, leather: 1, ammo9: 5 };
    character.state.equipment = { weapon: weapon.id, armor: 'leather' };
    character.state.itemRuntime = { [weapon.id]: weapon, [record('orphan').id]: record('orphan', 12) };
    character.state.factionStorages = {}; character.state.storage = {};
    delete saves.itemCustodyOpening; // Deliberate legacy fixture before this adapter existed.
    saves.ephemeralItemCustody = { version: 1, capturedAt: Date.now(), owners: {
      '["old-room","gone-npc"]': { rows: [{ id: 'water', qty: 13 }], runtimeRecords: {}, inventoryAmmo: true }
    } };
    write('saves.json', saves);
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    const first = read('saves.json'), snapshot = first.itemCustodyOpening;
    opening.retain(snapshot);
    assert.equal(snapshot.byCustody.characters.pistol, '1');
    assert.equal(snapshot.byCustody.characters.leather, '1');
    assert.equal(snapshot.byCustody.characters.ammo9, '6', 'Actual startup missed a loaded instance or counted an orphan');
    assert(snapshot.flowHeads.market.byItem.water.destroyed >= 13, 'Opening preceded explicit ephemeral retirement');
    assert.equal(Object.keys(first.ephemeralItemCustody.owners).length, 0);
    await h.connectAndJoin(account); h.closeSocket(account);
    await h.stopServer(); await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    assert.deepEqual(read('saves.json').itemCustodyOpening, snapshot, 'Restart or login replaced the original cutover snapshot');
    console.log('Item custody opening network PASS: real startup after ephemeral retirement, canonical saved equipment/magazine, /health + Socket.IO, unchanged restart snapshot.');
  } finally { h.closeSocket(account); await h.stopServer(); h.cleanupSync(); }
}

(async () => {
  if (process.argv.includes('--network')) await networkStartup();
  else { canonicalOwners(); uncertainty(); actualAdapterAndJournal(); boundedScale(); }
  console.log('Item custody opening OK: finite canonical owners, exact decimal cutover, mirror/magazine exclusions, uncertainty, immutable existing snapshot, actual joint-journal faults/recovery; no historical flow or periodic ledger.');
})().catch(error => { console.error(error.stack || error); process.exitCode = 1; });
