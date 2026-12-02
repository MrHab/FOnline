#!/usr/bin/env node
'use strict';

// Execute the production gathering socket handlers and carry/inventory helpers.
// Geometry and transport are fixtures; session gates, tier checks, quantities,
// herb rolls and economic accounting use their actual server implementations.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const tiers = require('../src/server/kromka-tiers');
const gathering = require('../src/server/gathering');
const rewards = require('../src/server/reward-market');
const economy = require('../src/server/world-economy');
const { itemCatalogIndexes } = require('../src/server/kromka-items');
const root = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const { config, itemCatalog, culinaryConfig } = tiers.readTieredCatalogs(path.join(root, 'data'));
const indexes = itemCatalogIndexes(itemCatalog);
const worldEconomy = economy.normalizeWorldEconomy(JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/economy.json'), 'utf8')));
const plain = value => JSON.parse(JSON.stringify(value));
function functionSource(name) {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, `executable function ${name} exists`);
  const end = source.indexOf('\n}', start);
  assert(end > start, `function ${name} has its top-level closing brace`);
  return source.slice(start, end + 2);
}
function handlerSource(event) {
  const start = source.indexOf(`  socket.on('${event}',`);
  assert(start >= 0, `executable handler ${event} exists`);
  const end = source.indexOf('\n  });', start);
  assert(end > start, `handler ${event} has its closing callback`);
  return source.slice(start, end + '\n  });'.length);
}

function fixture({ type = 'fiber', tier = 1, premium = 1, capacity = 100, random = () => 0 } = {}) {
  let now = Date.now(), dirty = 0, rngCalls = 0;
  const handlers = new Map();
  const player = { id: 'gatherer', roomId: 'field', characterId: 'hunter', hp: 100, x: 0, z: 0,
    inventory: [], equipment: {}, professionXp: {}, lastServerDamageAt: 0, fixtureCapacity: capacity, premium };
  const resource = { id: 'plant_fixture', type, tier, tx: 0, tz: 0, hp: 5, maxHp: 5 };
  const room = { id: 'field', locationId: 'field', resources: new Map([[resource.id, resource]]),
    rng: () => { rngCalls++; return random(); } };
  const book = rewards.attachCatalog(rewards.normalizeState({}, worldEconomy.blackMarket, now), itemCatalog.items);
  const savesDb = { blackMarket: book };
  const context = vm.createContext({ console, Number, String, Object, Array, Map, Set, Math,
    Date: { now: () => now },
    gathering, kromkaTiers: tiers, rewardMarket: rewards, KROMKA_TIER_CONFIG: config,
    KROMKA_CULINARY_CATALOG: culinaryConfig, KROMKA_ITEM_INDEXES: indexes,
    SERVER_ITEM_IDS: new Set(itemCatalog.items.map(row => row.id)),
    SERVER_ITEM_STACK_LIMITS: indexes.stackLimits, SERVER_ITEM_WEIGHTS: indexes.weights,
    SERVER_TIER_FAMILY_BY_RESOURCE: new Map(config.families.map(row => [row.resourceType, row])),
    TILE_TYPES: { ORE: 1, WOOD: 2, OIL: 3 },
    WORLD_ECONOMY: worldEconomy, RESOURCE_RESPAWN_MS: 60000, ENEMY_HEARING_HARVEST_RANGE: 8,
    players: new Map([[player.id, player]]), rooms: new Map([[room.id, room]]),
    socket: { id: player.id, on: (event, handler) => handlers.set(event, handler) },
    clamp: (value, min, max) => Math.max(min, Math.min(max, value)),
    serverBaseItemId: value => String(value || ''),
    serverCarryCapacity: p => p.fixtureCapacity,
    savesDb, SERVER_BLACK_MARKET_NORMALIZED: new WeakSet([book]),
    serverBlackMarketStore: () => savesDb.blackMarket,
    serverMarkBlackMarketDirty: () => dirty++,
    ensureRoomWorld: () => {}, findRoomResource: (r, data) => r.resources.get(data.resourceId),
    roomTileDims: () => ({ w: 100, h: 100 }), tileToWorld: (tx, tz) => ({ x: tx, z: tz }),
    serverRoomTier: () => tier, serverInteractionHasLineOfSight: () => true,
    ensureServerWorldActivityForRoom: () => null,
    sanitizeServerWorldTaskIds: ids => ids || [],
    serverEmitPlayerGathering: () => {}, publicResource: row => plain(row),
    syncServerActionProgressionPlayer: () => {}, serverPlayerItemCondition: () => 100,
    serverHarvestBonusChance: () => 0,
    serverPremiumMultiplier: p => p.premium,
    rollQuantity: economy.rollQuantity, zoneGatherYield: economy.zoneGatherYield,
    locationPvpMode: () => 'peaceful', roomLocation: () => ({ pvpMode: 'peaceful' }),
    updateResourceTile: () => {}, addRoomNoise: () => {}, serverPlayerNoiseRadius: (_p, value) => value,
    refreshRoomWorldState: () => {}, serverWearPlayerItem: () => {}, serverRecordTutorialFact: () => {},
    serverGrantXp: (_p, amount) => ({ gained: amount }), serverHarvestXp: qty => qty,
    recordServerWorldActivityHarvest: () => ({ activity: null }), serverMedicalApAck: () => ({}),
    syncServerInventorySnapshot: p => plain(p.inventory), publicAuthoritativePlayerState: p => ({ hp: p.hp }),
    emitResourceUpdate: () => {}
  });
  const defsStart = source.indexOf('const SERVER_RESOURCE_DEFS = {');
  assert(defsStart >= 0);
  vm.runInContext(source.slice(defsStart, source.indexOf('\n};', defsStart) + 3), context);
  for (const name of ['normalizeServerResourceType', 'serverResourceDef', 'serverResourceYieldItemId',
    'serverItemTier', 'serverItemTierGroup', 'serverPlayerProfessionXp', 'serverProfessionXpOf',
    'serverGrantProfessionXp', 'serverProfessionTierRefusal', 'serverBestGatherTool', 'serverGatherContext',
    'serverEndGather', 'serverItemStackLimit', 'serverItemWeight', 'sanitizeServerInventorySnapshot',
    'serverInventoryQty', 'serverInventoryAdd', 'serverPlayerInventoryWeight', 'sanitizeCarrySnapshot',
    'serverLimitItemsByCarry', 'serverRecordItemFlow']) vm.runInContext(functionSource(name), context);
  vm.runInContext(handlerSource('startGather'), context);
  vm.runInContext(handlerSource('harvestResource'), context);
  const call = event => {
    let response;
    handlers.get(event)({ resourceId: resource.id }, value => { response = plain(value); });
    assert(response, `${event} acknowledged`);
    return response;
  };
  return { player, resource, room, get book() { return savesDb.blackMarket; }, context, call,
    advance: amount => { now += amount; },
    finish: () => { now = player.gather.readyAt; return call('harvestResource'); },
    get dirty() { return dirty; }, get rngCalls() { return rngCalls; }, get now() { return now; } };
}

const normal = fixture();
assert.equal(normal.call('startGather').ok, true);
assert.equal(normal.call('harvestResource').reason, 'early');
assert.equal(normal.dirty, 0);
assert.equal(normal.rngCalls, 0, 'an early request never rolls production');
assert.equal(normal.resource.hp, 5);
const first = normal.finish();
assert.equal(first.ok, true);
assert.deepEqual(first.item, { id: 'fiber', qty: 1 });
assert.deepEqual(first.bonusItems, [{ id: 'culinaryHerbs', qty: 1 }]);
assert.equal(normal.book.itemFlows.byItem.fiber.world, 1);
assert.equal(normal.book.itemFlows.byItem.culinaryHerbs.world, 1);
assert.equal(normal.dirty, 1, 'fiber and herbs belong to one successful economic event');
assert.equal(normal.resource.hp, 4, 'extra herbs do not consume an extra node charge');
const afterFirst = JSON.stringify(normal.book.itemFlows);
assert.equal(normal.call('harvestResource').reason, 'early');
assert.equal(JSON.stringify(normal.book.itemFlows), afterFirst, 'replaying the completed cycle creates no extra production');
assert.equal(normal.dirty, 1);
assert.equal(normal.finish().ok, true);
assert.equal(normal.book.itemFlows.byItem.fiber.world, 2);
assert.equal(normal.book.itemFlows.byItem.culinaryHerbs.world, 2);

const premium = fixture({ premium: 1.5 });
assert.equal(premium.call('startGather').ok, true);
const premiumResult = premium.finish();
assert.deepEqual(premiumResult.item, { id: 'fiber', qty: 2 });
assert.deepEqual(premiumResult.bonusItems, [{ id: 'culinaryHerbs', qty: 2 }]);
assert.equal(premium.book.itemFlows.byItem.fiber.world, 2);
assert.equal(premium.book.itemFlows.byItem.culinaryHerbs.world, 2);
assert.equal(premium.book.itemFlows.rates.fiber.supplySamples, 2, 'premium actual yield is counted once');
assert.equal(premium.book.itemFlows.rates.culinaryHerbs.supplySamples, 2);
assert.equal(premium.dirty, 1);
assert.equal(premium.book.orders.culinaryHerbs, undefined, 'production alone cannot fabricate a procurement order');

const herbPartial = fixture({ premium: 1.5,
  capacity: indexes.byId.fiber.weight * 2 + indexes.byId.culinaryHerbs.weight });
herbPartial.call('startGather');
const herbLimited = herbPartial.finish();
assert.deepEqual(herbLimited.item, { id: 'fiber', qty: 2 });
assert.deepEqual(herbLimited.bonusItems, [{ id: 'culinaryHerbs', qty: 1 }]);
assert.equal(herbPartial.book.itemFlows.byItem.culinaryHerbs.world, 1,
  'economic herb production records only the portion that actually fits');
const herbStackFull = fixture();
herbStackFull.player.inventory.push({ id: 'culinaryHerbs', qty: indexes.byId.culinaryHerbs.stackLimit });
herbStackFull.call('startGather');
assert.deepEqual(herbStackFull.finish().bonusItems, [], 'herb rolls respect their item stack limit');
assert.equal(herbStackFull.book.itemFlows.byItem.culinaryHerbs, undefined);

const partial = fixture({ premium: 1.5, capacity: indexes.byId.fiber.weight });
assert.equal(partial.call('startGather').ok, true);
const limited = partial.finish();
assert.deepEqual(limited.item, { id: 'fiber', qty: 1 }, 'actual carry limit reduces the main yield');
assert.deepEqual(limited.bonusItems, [], 'herbs cannot bypass carry after the main yield fills the bag');
assert.equal(partial.book.itemFlows.byItem.fiber.world, 1);
assert.equal(partial.book.itemFlows.byItem.culinaryHerbs, undefined);
assert.equal(partial.context.serverPlayerInventoryWeight(partial.player), indexes.byId.fiber.weight);
const full = fixture({ capacity: 1 });
full.player.inventory.push({ id: 'plank', qty: 1 });
assert.equal(full.call('startGather').ok, true);
assert.equal(full.finish().ok, false);
assert.equal(full.resource.hp, 5, 'full bag does not spend a node charge');
assert.equal(full.player.gather, null);
assert.equal(full.dirty, 0);
assert.deepEqual(full.book.itemFlows.byItem, {});

const noHerbRoll = fixture({ random: () => 0.9 });
noHerbRoll.call('startGather');
assert.deepEqual(noHerbRoll.finish().bonusItems, []);
assert.equal(noHerbRoll.book.itemFlows.byItem.culinaryHerbs, undefined);
for (const type of ['ore', 'wood', 'oil', 'hide']) {
  const f = fixture({ type });
  assert.equal(f.call('startGather').ok, true);
  const result = f.finish();
  assert.equal(result.ok, true);
  assert.deepEqual(result.bonusItems, [], `${type} cannot produce culinary herbs`);
  assert.equal(f.book.itemFlows.byItem.culinaryHerbs, undefined);
}

const noSession = fixture();
assert.equal(noSession.call('harvestResource').stop, true);
assert.equal(noSession.dirty, 0);
const moved = fixture();
moved.call('startGather'); moved.player.x = config.gathering.moveToleranceM + 0.1;
assert.equal(moved.finish().reason, 'moved');
assert.equal(moved.dirty, 0);
const damaged = fixture();
damaged.call('startGather'); damaged.player.lastServerDamageAt = damaged.now + 1;
assert.equal(damaged.finish().reason, 'damaged');
assert.equal(damaged.dirty, 0);
const wrongRoom = fixture();
wrongRoom.call('startGather'); wrongRoom.player.gather.roomId = 'different_room';
assert.equal(wrongRoom.finish().stop, true);
assert.equal(wrongRoom.dirty, 0);
const lockedSkill = fixture({ tier: 3 });
assert.equal(lockedSkill.call('startGather').ok, false, 'actual skill gate blocks T3 for an untrained gatherer');
assert.equal(lockedSkill.dirty, 0);
const missingTool = fixture({ tier: 2 });
assert.equal(missingTool.call('startGather').ok, false, 'actual tool gate requires a T1 sickle for T2');
assert.equal(missingTool.dirty, 0);

console.log('Natural gathering OK: actual socket/session/tier/carry handlers, fiber herb yield, premium quantities counted once, partial/full bags, nonplant exclusion and no production from early/replayed/interrupted cycles.');
