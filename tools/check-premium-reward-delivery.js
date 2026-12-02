'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const root = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const tiers = require('../src/server/kromka-tiers');
const catalogs = tiers.readTieredCatalogs(path.join(root, 'data'));
const items = catalogs.itemCatalog.items;
const indexes = require('../src/server/kromka-items').itemCatalogIndexes(catalogs.itemCatalog);
const artifacts = require('../data/artifacts.json');
const artifactEffects = require('../src/server/artifact-effects');
const artifactInstances = require('../src/server/artifact-instances');
const factionMarket = require('../src/server/faction-market');
const premiumRewards = require('../src/server/premium-rewards');
const modCatalog = require('../data/generated/kromka/weapon-modifications.json');
const physicalMods = require('../src/server/weapon-modifications').createWeaponModifications(modCatalog, items);
const plain = value => JSON.parse(JSON.stringify(value));
function functionSource(name) {
  const start = source.indexOf(`function ${name}(`);
  if (start < 0) throw new Error(`${name} missing`);
  return source.slice(start, source.indexOf('\n}', start) + 2);
}
function loadFunctions(context, names) {
  for (const name of names) vm.runInContext(functionSource(name), context, { filename: `server.js:${name}` });
}
function freeze(value) {
  if (value && typeof value === 'object') {
    Object.freeze(value);
    for (const row of Object.values(value)) freeze(row);
  }
  return value;
}

// Only persistence/basis notifications and capacity inputs are fixtures. Carry,
// inventory, physical records, artifact validation and shelf writes execute the
// actual server functions and production modules. Importing this file runs no checks.
function createDeliveryFixture() {
  const shelves = new Map(), players = new Map(), flows = [];
  const counters = { basis: 0, queued: 0, draws: 0 };
  let sequence = 0;
  const noDraw = () => { counters.draws++; throw new Error('Delivery attempted a second stock draw'); };
  const context = vm.createContext({ console, Object, Number, String, Array, Map, Set, Math, Date,
    structuredClone, crypto, premiumRewards, players,
    culinary: require('../src/server/culinary'), KROMKA_CULINARY_CATALOG: catalogs.culinaryConfig,
    KROMKA_ITEM_INDEXES: indexes, KROMKA_ARTIFACT_CATALOG: artifacts,
    KROMKA_ARTIFACT_INDEXES: artifactInstances.artifactIndexes(artifacts),
    SERVER_ITEM_IDS: new Set(items.map(row => row.id)), SERVER_ITEM_WEIGHTS: indexes.weights,
    SERVER_ITEM_STACK_LIMITS: indexes.stackLimits,
    SERVER_REPAIRABLE_ITEM_IDS: new Set(items.filter(row => row.conditionMode !== 'none').map(row => row.id)),
    SERVER_PHYSICAL_WEAPON_MODS: physicalMods,
    SERVER_WEAPON_MODIFICATION_CATALOG: Object.fromEntries(modCatalog.modifications.map(row => [row.id, row])),
    sanitizeArtifactRecords: artifactEffects.sanitizeArtifactRecords,
    lootBags: require('../src/server/loot-bags'),
    marketCreditShelfItems: factionMarket.creditShelfItems,
    ZONE_RUNTIME: { cityOf: id => ['settlement', 'sluiceCity'].includes(id) ? { title: id } : null },
    serverAuctionStore: id => {
      if (!shelves.has(id)) shelves.set(id, factionMarket.normalizeMarketStore(null));
      return shelves.get(id);
    },
    clamp: (value, min, max) => Math.max(min, Math.min(max, value)),
    serverCarryCapacity: player => player.capacity ?? 1000,
    serverWithItemBasis: (_player, mutate) => { counters.basis++; return mutate(); },
    serverQueueMonetaryRecipient: () => { counters.queued++; },
    serverNewWeaponRuntimeId: id => `ui_${id}_fixture_${++sequence}`,
    serverPremiumMultiplier: player => player.premium ? 1.5 : 1,
    serverRecordItemFlow: input => { flows.push(plain(input)); return true; },
    serverBlackMarketStore: noDraw,
    rewardMarket: new Proxy({}, { get: () => noDraw })
  });
  const start = source.indexOf('const SERVER_WEAPONS = {');
  vm.runInContext(source.slice(start, source.indexOf('\n};', start) + 3) + '\nthis.SERVER_WEAPONS = SERVER_WEAPONS;', context);
  loadFunctions(context, ['serverBaseItemId', 'serverItemStackLimit', 'serverItemWeight',
    'sanitizeServerInventorySnapshot', 'serverInventoryQty', 'serverOwnedItemQty', 'serverInventoryAdd',
    'serverPlayerInventoryWeight', 'sanitizeCarrySnapshot', 'serverLimitItemsByCarry',
    'sanitizeServerItemConditions', 'serverSetPlayerItemCondition', 'serverRuntimeItemKey',
    'sanitizeServerWeaponModifications', 'serverWeaponModRefundMap', 'serverApplyWeaponModificationEffects',
    'sanitizeServerWeaponRuntimeRecord', 'serverEnsureCombatState', 'serverRestoreWeaponRuntimeRecords',
    'serverDeliverEconomicRewardItems', 'serverGrantPremiumArtifactReward']);
  const player = (id = 'recipient', extra = {}) => {
    const row = { id: `socket_${id}`, characterId: id, inventory: [], equipment: {}, capacity: 1000, ...extra };
    players.set(row.id, row);
    return row;
  };
  return { context, shelves, players, flows, counters, player,
    shelf: (owner, hub = 'settlement') => factionMarket.shelfFor(context.serverAuctionStore(hub), owner) };
}

function checkDelivery() {
  const f = createDeliveryFixture(), c = f.context;
  const mod = modCatalog.modifications.find(row => physicalMods.compatible(row.id, 'smg'));
  assert.ok(mod, 'canonical SMG fixture needs a compatible physical modification');
  const records = [0, 1, 2].map((_, i) => plain(c.sanitizeServerWeaponRuntimeRecord({
    id: `ui_smg_reward_${i}`, baseId: 'smg', loaded: 7 + i, condition: 61 + i,
    weaponMods: { [mod.slot]: mod.id }, createdAt: 10 + i
  })));
  const reward = freeze({ loot: [{ id: 'smg', qty: 1 }, { id: 'smg', qty: 2 }],
    itemRuntimeRecords: { smg: records }, itemConditions: { smg: [61, 62, 63] } });
  const before = JSON.stringify(reward);
  const carried = f.player('mixed', { capacity: indexes.weights.smg * 2 });
  const result = c.serverDeliverEconomicRewardItems(carried, reward, { locationId: 'settlement' }, 123);
  assert.equal(c.serverInventoryQty(carried.inventory, 'smg'), 2, 'duplicate SKU carry acceptance was overwritten');
  assert.deepEqual(plain(result.items), [{ id: 'smg', qty: 1 }, { id: 'smg', qty: 1 }]);
  for (const record of records.slice(0, 2)) {
    const held = carried.serverCombat.weapons[record.id];
    assert.equal(held.loaded, record.loaded); assert.equal(held.condition, record.condition);
    assert.equal(held.createdAt, record.createdAt); assert.deepEqual(plain(held.weaponMods), record.weaponMods);
  }
  const shelf = f.shelf(carried.characterId).items;
  assert.equal(shelf.length, 1); assert.equal(shelf[0].condition, 63);
  assert.deepEqual(plain(shelf[0].records), [records[2]], 'overflow changed the actual loaded instance');
  assert.equal(JSON.stringify(reward), before, 'delivery mutated the frozen receipt');
  assert.equal(carried.carry.weight, indexes.weights.smg * 2);
  assert.equal(f.counters.basis, 1); assert.equal(f.counters.queued, 1);

  // Stack overflow and shared-condition items use the same native carry path;
  // an existing shared condition must not be repaired.
  const stack = f.player('stack', { inventory: [{ id: 'medkit', qty: indexes.stackLimits.medkit - 1 }] });
  c.serverDeliverEconomicRewardItems(stack, freeze({ loot: [{ id: 'medkit', qty: 1 }, { id: 'medkit', qty: 2 }] }), null, 124);
  assert.equal(c.serverInventoryQty(stack.inventory, 'medkit'), indexes.stackLimits.medkit);
  assert.equal(f.shelf('stack').items.reduce((sum, row) => sum + row.qty, 0), 2);
  const shared = f.player('shared');
  c.serverDeliverEconomicRewardItems(shared, freeze({ loot: [{ id: 'knife', qty: 1 }], itemConditions: { knife: [41] } }));
  assert.equal(shared.itemConditions.knife, 41);
  c.serverDeliverEconomicRewardItems(shared, freeze({ loot: [{ id: 'knife', qty: 1 }], itemConditions: { knife: [99] } }));
  assert.equal(shared.itemConditions.knife, 41);

  const type = artifacts.types.find(row => row.id === 'spring');
  const artifact = artifactEffects.sanitizeArtifactRecords([{ id: 'artifact_delivery', typeId: type.id,
    itemId: type.itemId, tier: 3, seed: 'delivery_seed', stabilized: true, recordVersion: 2, acquiredAt: 12 }], artifacts)[0];
  const wrapper = plain(c.sanitizeServerWeaponRuntimeRecord({ baseId: type.itemId, artifact }));
  const artifactReward = freeze({ loot: [{ id: type.itemId, qty: 1 }], itemRuntimeRecords: { [type.itemId]: [wrapper] } });
  const artifactOwner = f.player('artifact');
  c.serverDeliverEconomicRewardItems(artifactOwner, artifactReward);
  assert.deepEqual(plain(artifactOwner.artifactRecords), [{ ...artifact, ownerCharacterId: 'artifact' }]);

  // A socket may have switched characters while an old completion is pending.
  // Neither an offline target nor forceShelf may credit that live character.
  const offline = { id: artifactOwner.id, characterId: 'offline', inventory: [], equipment: {} };
  const activeBefore = JSON.stringify(artifactOwner);
  c.serverDeliverEconomicRewardItems(offline, artifactReward, { locationId: 'sluiceCity' }, 125);
  assert.equal(offline.inventory.length, 0);
  assert.deepEqual(plain(f.shelf('offline', 'sluiceCity').items[0].records), [wrapper]);
  assert.equal(JSON.stringify(artifactOwner), activeBefore);
  const forced = f.player('forced');
  c.serverDeliverEconomicRewardItems(forced, reward, null, 126, { forceShelf: true });
  assert.equal(forced.inventory.length, 0); assert.equal(forced.serverCombat, undefined);
  assert.deepEqual(plain(f.shelf('forced').items.flatMap(row => row.records)), records);
  assert.equal(JSON.stringify(reward), before);
  assert.equal(f.counters.draws, 0, 'settled delivery rerolled or withdrew stock');
}

function checkArtifactPickup() {
  const f = createDeliveryFixture(), c = f.context;
  const type = artifacts.types.find(row => row.id === 'spring');
  const p = f.player('pickup', { premium: true, roomId: 'field', x: 0, z: 0,
    equipment: { detector: 'artifactDetectorMk1' } });
  const room = { id: 'field', locationId: 'field', kromkaArtifactState: { artifacts: [] } };
  Object.assign(c, { socket: { id: p.id }, rooms: new Map([[room.id, room]]), savesDb: {},
    KROMKA_CLAIMED_ARTIFACT_IDS: new Set(),
    serverPickupArtifact: require('../src/server/artifact-spawns').pickupArtifact,
    serverEnsureRoomArtifacts: () => {}, serverRecordKromkaQuestEvent: () => {},
    sanitizeArtifactLoadout: artifactEffects.sanitizeArtifactLoadout,
    publicArtifactRecord: artifactInstances.publicArtifactRecord,
    persistActivePlayerState: () => {}, livePlayersInRoom: () => [p], emitServerArtifactState: () => {},
    publicAuthoritativePlayerState: () => ({}), emitAuthoritativePlayerState: () => {},
    serverOnWorldEconomicAction: (_socket, event, handler) => {
      assert.equal(event, 'pickupArtifact'); c.pickupHandler = handler;
    }
  });
  const start = source.indexOf("  serverOnWorldEconomicAction(socket, 'pickupArtifact',");
  const end = source.indexOf('\n  });', start) + '\n  });'.length;
  vm.runInContext(source.slice(start, end), c, { filename: 'server.js:pickupArtifact' });
  let bonuses = 0, misses = 0, shelved = 0;
  for (let index = 0; index < 1000; index++) {
    p.inventory = []; p.artifactRecords = []; f.shelves.clear();
    const id = `field_pickup_${index}`;
    room.kromkaArtifactState.artifacts = [{ id, itemId: type.itemId, typeId: type.id,
      tier: 3, seed: `base_seed_${index}`, x: 0, z: 0 }];
    const qty = premiumRewards.bonusQuantity(1, { eventId: `artifact:${id}`, ownerId: p.characterId,
      namespace: 'field-artifact', itemId: type.itemId, lootMultiplier: 1.5 });
    // Alternate enough capacity for both and capacity for only the base pickup.
    p.capacity = indexes.weights.artifactDetectorMk1 + indexes.weights[type.itemId] * (index % 2 ? 1 : 2);
    const flowStart = f.flows.length;
    let result; c.pickupHandler({ artifactId: id }, value => { result = value; });
    assert.equal(result.ok, true);
    assert.equal(f.flows.slice(flowStart).reduce((sum, flow) => sum + (flow.world || []).reduce((n, row) => n + row.qty, 0), 0),
      1 + qty, 'base artifact or personal bonus was emitted twice');
    const held = plain(p.artifactRecords), shelf = f.shelf('pickup').items;
    const bonus = held.find(row => row.id !== id) || shelf.flatMap(row => row.records).map(row => row.artifact)[0];
    if (qty) {
      bonuses++;
      assert.ok(bonus); assert.notEqual(bonus.id, id); assert.notEqual(bonus.seed, `base_seed_${index}`);
      assert.equal(bonus.id, `premium_${crypto.createHash('sha256').update(`${id}:${p.characterId}`).digest('hex').slice(0, 48)}`);
      assert.equal(bonus.seed, bonus.id); assert.equal(bonus.typeId, type.id); assert.equal(bonus.tier, 3);
      assert.equal(bonus.ownerCharacterId, p.characterId);
      if (index % 2) { shelved++; assert.equal(shelf.length, 1); assert.equal(held.length, 1); }
      else { assert.equal(shelf.length, 0); assert.equal(held.length, 2); }
    } else { misses++; assert.equal(held.length, 1); assert.equal(shelf.length, 0); }
    const beforeReplay = JSON.stringify({ p, shelves: [...f.shelves], flows: f.flows });
    c.pickupHandler({ artifactId: id }, value => { result = value; });
    assert.equal(result.ok, false);
    assert.equal(JSON.stringify({ p, shelves: [...f.shelves], flows: f.flows }), beforeReplay,
      'a repeated pickup delivered or recorded another artifact');
  }
  assert.ok(bonuses > 450 && bonuses < 550, `deterministic 50% artifact sample: ${bonuses}/1000`);
  assert.ok(misses && shelved); assert.equal(f.counters.draws, 0);
  p.inventory = []; p.artifactRecords = []; f.shelves.clear(); p.premium = false; p.capacity = 1000;
  room.kromkaArtifactState.artifacts = [{ id: 'nonpremium_pickup', itemId: type.itemId, typeId: type.id,
    tier: 3, seed: 'nonpremium_seed', x: 0, z: 0 }];
  const noPremiumStart = f.flows.length;
  let result; c.pickupHandler({ artifactId: 'nonpremium_pickup' }, value => { result = value; });
  assert.equal(result.ok, true); assert.equal(p.artifactRecords.length, 1); assert.equal(f.flows.length, noPremiumStart + 1);
  assert.equal(f.shelf('pickup').items.length, 0);
  p.inventory = []; p.artifactRecords = []; p.premium = true; p.capacity = 0;
  room.kromkaArtifactState.artifacts = [{ id: 'blocked_pickup', itemId: type.itemId, typeId: type.id,
    tier: 3, seed: 'blocked_seed', x: 0, z: 0 }];
  const blockedStart = f.flows.length;
  c.pickupHandler({ artifactId: 'blocked_pickup' }, value => { result = value; });
  assert.equal(result.ok, false); assert.equal(p.artifactRecords.length, 0); assert.equal(f.flows.length, blockedStart);
  assert.equal(room.kromkaArtifactState.artifacts[0].pickedUp, undefined);
  assert.equal(f.shelf('pickup').items.length, 0);
  return { pickups: 1000, bonuses, shelved };
}

if (require.main === module) {
  checkDelivery();
  console.log('Premium reward delivery OK:', JSON.stringify(checkArtifactPickup()),
    'native carry/stack overflow, duplicate SKUs, exact records/conditions/artifacts, offline owner, immutable receipts, no stock redraw.');
}
module.exports = { createDeliveryFixture, functionSource, loadFunctions, catalogs, items, indexes, plain };
