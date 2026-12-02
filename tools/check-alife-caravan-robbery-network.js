#!/usr/bin/env node
'use strict';

// A real Socket.IO client robs one mobile A-Life caravan in an open sector.
// The second caravan and a road patrol deliberately share its faction, so a
// faction-wide hostility regression cannot pass this scenario.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const http = require('node:http');

const DEV_TOKEN = 'alife-caravan-robbery-check-0123456789';
process.env.NODE_ENV = 'test';
process.env.DEV_API_MODE = 'token';
process.env.DEV_ADMIN_TOKEN = DEV_TOKEN;
process.env.KROMKA_TEST_SKIP_ONBOARDING = '1';
const h = require('./check-combat-runtime');
const zoneWalk = require('./lib/zone-walk');
const { createZoneRuntime } = require('../src/server/zone-runtime');

const root = path.resolve(__dirname, '..');
const accounts = {};
const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'kromka-alife-caravan-robbery-'));
// Keep unrelated authored lairs out of this isolated caravan fixture: their
// species are intentionally absent from the tiny ecology catalog below.
const alife = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/open-world-alife.json'), 'utf8'));
alife.lairAnchors = [];
alife.huntingGrounds = [];
alife.outposts = [];
alife.anomalyRoutes = [];
fs.writeFileSync(path.join(scratch, 'open-world-alife.json'), JSON.stringify(alife));
process.env.KROMKA_OPEN_WORLD_ALIFE_FILE = path.join(scratch, 'open-world-alife.json');
const graph = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/zone-graph.json'), 'utf8'));
const zoneId = 'z_09_07';
const zone = graph.zones.find(row => row.id === zoneId);
assert(zone && !zone.city && zone.mode !== 'pve', 'The fixture uses a combat-enabled open sector');
const runtime = createZoneRuntime({ graph, zonesDir: path.join(root, 'data/zones'), normalize: row => row });
const definition = runtime.ensure({}, zoneId);
const coreEntry = definition.transitions.find(row => row.type === 'location' && row.to === 'coreZone');
assert(coreEntry, 'The sector has a stable exterior portal for the caravan fixture');

const economy = JSON.parse(fs.readFileSync(path.join(root, 'data/kromka/economy.json'), 'utf8'));
economy.worldModel.dangerEcology = true;
fs.writeFileSync(path.join(scratch, 'economy.json'), JSON.stringify(economy));
process.env.KROMKA_ECONOMY_FILE = path.join(scratch, 'economy.json');
fs.writeFileSync(path.join(scratch, 'danger-ecology.json'), JSON.stringify({
  tickSeconds: 1,
  maxGroups: 6,
  woundHealPerMinute: 0,
  lairs: { capacity: { pve: 0, pvp: 0, pvpFullDrop: 0, pvpBlack: 0 } },
  roam: { restMinutes: [60, 60], stepSeconds: [3600, 3600], huntStepSeconds: [3600, 3600],
    senseSeconds: 3600, radius: 1, clashPerMinute: 0, clashCooldownMinutes: 60 },
  species: [
    { id: 'robbery_caravan', name: 'Караван', kind: 'traveller', faction: 'tract_league',
      members: [
        { type: 'caravaneer', role: 'merchant', name: 'Караванщик', min: 1, max: 1,
          equipment: { weapon: 'pistol', armor: 'leather' } },
        { type: 'caravan_guard', role: 'guard', name: 'Охранник каравана', min: 2, max: 2,
          equipment: { weapon: 'rifle', armor: 'ballisticVest' } }
      ],
      habitat: { pve: 1, pvp: 1, pvpFullDrop: 1 }, aggression: 0,
      travel: { mode: 'caravan', count: 0, restMinutes: [60, 60] } },
    { id: 'robbery_patrol', name: 'Дозор', kind: 'traveller', faction: 'tract_league',
      members: [{ type: 'patrol_guard', role: 'guard', name: 'Дозорный', min: 2, max: 2 }],
      habitat: { pve: 1, pvp: 1, pvpFullDrop: 1 }, aggression: 0,
      travel: { mode: 'patrol', count: 0, restMinutes: [60, 60] } },
    { id: 'distant_raiders', name: 'Налётчики', kind: 'traveller', faction: 'raiders',
      members: [{ type: 'raider', role: 'guard', name: 'Дальний налётчик', min: 1, max: 1 }],
      habitat: { pve: 1, pvp: 1, pvpFullDrop: 1 }, aggression: 0,
      travel: { mode: 'patrol', count: 0, restMinutes: [60, 60] } }
  ]
}));
process.env.KROMKA_DANGER_ECOLOGY_FILE = path.join(scratch, 'danger-ecology.json');

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const devGet = route => new Promise((resolve, reject) => {
  http.get(h.baseUrl() + route, { headers: { 'x-dev-token': DEV_TOKEN } }, res => {
    let body = '';
    res.on('data', chunk => { body += chunk; });
    res.on('end', () => {
      try { resolve(JSON.parse(body)); } catch (error) { reject(new Error(`${res.statusCode}: ${body.slice(0, 200)}`)); }
    });
  }).on('error', reject);
});
async function waitFor(label, probe, timeoutMs = 12000) {
  const end = Date.now() + timeoutMs;
  while (Date.now() < end) {
    const value = await probe();
    if (value) return value;
    await delay(150);
  }
  throw new Error(`Timed out waiting for ${label}`);
}

(async () => {
  await h.bootstrapCharacters(accounts);
  zoneWalk.placeInZone(h, accounts, 'untargeted', zoneId, zoneWalk.world(definition.spawn));
  zoneWalk.placeInZone(h, accounts, 'trade', zoneId, zoneWalk.world(coreEntry));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const traderState = saves.characters[users.users[accounts.trade.login].id][accounts.trade.characterId].state;
  traderState.inventory.ui_rifle_caravantrade_1 = 1;
  traderState.inventory.trophy = 2;
  traderState.itemRuntime.ui_rifle_caravantrade_1 = { baseId: 'rifle', condition: 100,
    loaded: 3, weaponMods: { scope: 'scope_reflex' }, createdAt: Date.now() };
  saves.blackMarket.orders.rifle = { requested: 10, rate: 0, multiplier: 1,
    lastAt: Date.now(), sampledAt: Date.now() };
  delete saves.blackMarket.stock.rifle;
  saves.blackMarket.stock.medkit = [{ qty: 1, c: 100, t: Date.now(), source: 'fixture' }];
  saves.blackMarket.orders.trophy = { requested: 2, rate: 0, multiplier: 1,
    purpose: 'sink', demandAt: Date.now(), lastAt: Date.now(), sampledAt: Date.now() };
  fs.writeFileSync(savesPath, JSON.stringify(saves));
  const far = Date.now() + 3600000;
  const members = (type, role, count, label) => Array.from({ length: count }, (_, i) => ({
    id: `${role}_${i}`, type, spec: role === 'merchant' ? 0 : 1,
    name: `${role === 'merchant' ? 'Караванщик' : 'Охранник каравана'} ${label} ${i + 1}`,
    hp: 55, maxHp: 55
  }));
  const group = (id, speciesId, list, dest = '') => ({
    id, speciesId, lairId: '', sx: zone.col, sy: zone.row, members: list,
    state: 'rest', target: null, restUntil: far, nextStepAt: far,
    shakenUntil: 0, size0: list.length, bornAt: Date.now(), dest
  });
  fs.writeFileSync(path.join(h.DATA_DIR, 'danger-ecology.json'), JSON.stringify({
    version: 1, mapRevision: 'check', nextId: 5, lairs: [], groups: [
      group('robbed_caravan', 'robbery_caravan', [
        ...members('caravaneer', 'merchant', 1, 'Первый'), ...members('caravan_guard', 'guard', 2, 'Первый')
      ], 'coreZone'),
      group('other_caravan', 'robbery_caravan', [
        ...members('caravaneer', 'merchant', 1, 'Второй'), ...members('caravan_guard', 'guard', 2, 'Второй')
      ]),
      group('road_patrol', 'robbery_patrol', [
        { id: 'patrol_0', type: 'patrol_guard', spec: 0, name: 'Дозорный третий 1', hp: 55, maxHp: 55 },
        { id: 'patrol_1', type: 'patrol_guard', spec: 0, name: 'Дозорный третий 2', hp: 55, maxHp: 55 }
      ]),
      group('distant_raiders', 'distant_raiders', [
        { id: 'raider_0', type: 'raider', spec: 0, name: 'Дальний налётчик', hp: 55, maxHp: 55 }
      ])
    ]
  }));

  await h.startServer();
  try {
    const health = await devGet('/health');
    assert.equal(health.ok, true, 'The isolated server answers /health');
    await h.connectAndJoin(accounts.untargeted);
    const observer = accounts.untargeted;
    assert.equal(observer.join.roomId, zoneId);
    const groups = await waitFor('both caravans and the patrol in one room', async () => {
      const state = await devGet(`/api/dev/danger-ecology?sx=${zone.col}&sy=${zone.row}&radius=0`);
      const byId = Object.fromEntries(state.near.map(row => [row.id, row]));
      return ['robbed_caravan', 'other_caravan', 'road_patrol', 'distant_raiders'].every(id =>
        byId[id]?.actors?.some(actor => actor.roomId === zoneId)) ? byId : null;
    });
    const actorCount = id => groups[id].actors.filter(actor => actor.roomId === zoneId).length;
    assert.equal(actorCount('robbed_caravan'), 3, JSON.stringify(groups.robbed_caravan));
    assert.equal(actorCount('other_caravan'), 3, JSON.stringify(groups.other_caravan));
    assert.equal(actorCount('road_patrol'), 2, JSON.stringify(groups.road_patrol));
    assert.equal(actorCount('distant_raiders'), 1, JSON.stringify(groups.distant_raiders));

    await h.connectAndJoin(accounts.trade);
    const robber = accounts.trade;
    assert.equal(robber.join.roomId, zoneId);
    let snapshot = robber.join.worldState;
    robber.socket.on('enemySnapshot', payload => { snapshot = payload; });
    await waitFor('all fixture actors in the public snapshot', () => {
      const rows = snapshot?.enemies || [];
      return rows.filter(row => /Первый|Второй|третий|Дальний/.test(row.name)).length === 9;
    });
    const byEnemyId = id => (snapshot?.enemies || []).find(row => row.id === id);
    const ids = marker => new Set((snapshot?.enemies || [])
      .filter(row => row.name?.includes(marker)).map(row => row.id));
    const robbedIds = ids('Первый');
    const otherIds = ids('Второй');
    const patrolIds = ids('третий');
    assert.equal(robbedIds.size, 3);
    assert.equal(otherIds.size, 3);
    assert.equal(patrolIds.size, 2);
    const merchant = [...robbedIds].map(byEnemyId).find(row => row?.role === 'merchant');
    assert(merchant && merchant.canRob === true && merchant.hostileToPlayer === false,
      'A neutral player sees the open-sector caravan merchant as robbable');
    const distantRaider = (snapshot?.enemies || []).find(row => row.name === 'Дальний налётчик');
    assert(distantRaider && Math.hypot(distantRaider.x - merchant.x, distantRaider.z - merchant.z) > 30,
      'The hostile raider is in the same sector but outside the caravan combat range');
    assert([...otherIds, ...patrolIds].every(id => byEnemyId(id)?.hostileToPlayer === false),
      'Both other groups begin neutral to the robber');
    const tooFar = await h.socketAck(observer.socket, 'robEncounterActor', { enemyId: merchant.id });
    assert(!tooFar.ok && /Подойдите ближе/.test(tooFar.error),
      'The server rejects a robbery attempt outside interaction range: ' + JSON.stringify(tooFar));
    const position = { x: robber.join.self.x, z: robber.join.self.z };
    if (Math.hypot(position.x - merchant.x, position.z - merchant.z) > 4) {
      await zoneWalk.driveTo(h, robber, position, merchant.x, merchant.z, 20);
    }
    assert(Math.hypot(position.x - merchant.x, position.z - merchant.z) <= 4.4,
      `The robber reaches the merchant's interaction radius: ${JSON.stringify({ position, merchant: [merchant.x, merchant.z] })}`);
    const before = await h.socketAck(robber.socket, 'syncNpcTradeState', { enemyId: merchant.id });
    assert(before.ok && before.market?.stock,
      'A distant faction foe must not close neutral caravan trade: ' + JSON.stringify(before.error));
    assert(before.caravanTradeRemainingMs > 0 && before.caravanTradeRemainingMs <= 60000,
      'The caravan trade window has a server deadline');
    const repeated = await h.socketAck(robber.socket, 'syncNpcTradeState', { enemyId: merchant.id });
    assert(repeated.ok && repeated.caravanTradeUntil === before.caravanTradeUntil,
      'Repeated trade sync does not extend the one-minute window');
    const offer = before.market.stock.find(row => row.id === 'medkit');
    const order = before.market.blackMarket.orders.find(row => row.itemId === 'rifle');
    assert(offer && order?.qty > 0 && order.price < order.fullPrice,
      'caravan must sell shared supplies and fill discounted shared procurement');
    const itemQty = require('./lib/authoritative-quantity');
    const ammoBefore = itemQty(robber.join.self, 'ammo556');
    const medkitsBefore = itemQty(robber.join.self, 'medkit');
    const stockBefore = offer.qty;
    const tradeRequest = { requestId: 'caravan_shared_exchange', enemyId: merchant.id,
      marketRevision: before.market.blackMarket.revision, expectedBuyTotal: offer.price,
      expectedSellTotal: before.market.sellPricesByItem.ui_rifle_caravantrade_1 + before.market.sellPrices.trophy * 2,
      buys: [{ id: 'medkit', qty: 1 }],
      sells: [{ id: 'rifle', itemRuntimeId: 'ui_rifle_caravantrade_1', qty: 1 }, { id: 'trophy', qty: 2 }] };
    const traded = await h.socketAck(robber.socket, 'npcTradeExchange', tradeRequest);
    assert(traded.ok, 'real mixed caravan exchange failed: ' + JSON.stringify(traded.error));
    assert.equal(itemQty(traded.self, 'medkit'), medkitsBefore + 1);
    assert.equal(itemQty(traded.self, 'ammo556'), ammoBefore + 3);
    assert.equal(traded.market.stock.find(row => row.id === 'medkit')?.qty || 0, stockBefore - 1);
    const replay = await h.socketAck(robber.socket, 'npcTradeExchange', tradeRequest);
    assert(replay.ok, replay.error);
    assert.equal(itemQty(replay.self, 'medkit'), medkitsBefore + 1, 'replay bought supplies again');
    assert.equal(itemQty(replay.self, 'ammo556'), ammoBefore + 3, 'replay returned loaded ammunition again');
    const savedMarket = JSON.parse(fs.readFileSync(savesPath)).blackMarket;
    const stored = savedMarket.stock.rifle.find(row => row.record?.id === 'ui_rifle_caravantrade_1');
    assert(stored && stored.record.loaded === 0 && stored.record.weaponMods.scope === 'scope_reflex',
      'caravan warehouse lost the exact instance or copied loaded ammunition');
    assert.equal(savedMarket.metrics.consumedByItem.trophy, 2);
    assert.equal(savedMarket.stock.trophy, undefined);
    const reserve = savedMarket.supplyReserve.medkit;
    assert(reserve > 0 && reserve < offer.price, 'caravan did not retain wholesale replacement and burn the margin');
    const refillView = await h.socketAck(robber.socket, 'syncNpcTradeState', { enemyId: merchant.id });
    assert(refillView.ok, refillView.error);
    const supplyOrder = refillView.market.blackMarket.orders.find(row => row.itemId === 'medkit');
    assert(supplyOrder?.qty > 0 && supplyOrder.price > 0 && supplyOrder.price <= reserve,
      'sold supply has no backed replacement order');
    const refillRequest = { requestId: 'caravan_supply_replacement', enemyId: merchant.id,
      marketRevision: refillView.market.blackMarket.revision, expectedBuyTotal: 0,
      expectedSellTotal: refillView.market.sellPrices.medkit, buys: [], sells: [{ id: 'medkit', qty: 1 }] };
    const refilled = await h.socketAck(robber.socket, 'npcTradeExchange', refillRequest);
    assert(refilled.ok, refilled.error);
    assert.equal(itemQty(refilled.self, 'medkit'), medkitsBefore);
    assert.equal(refilled.market.stock.find(row => row.id === 'medkit').qty, 1);
    const afterRefill = JSON.parse(fs.readFileSync(savesPath)).blackMarket;
    assert.equal(afterRefill.supplyReserve.medkit, reserve - refillRequest.expectedSellTotal);
    assert.equal(afterRefill.treasury, savedMarket.treasury, 'replacement emitted more virtual procurement money');
    assert.equal(afterRefill.metrics.procurementIssued, savedMarket.metrics.procurementIssued);
    assert.equal(afterRefill.metrics.procurementTransferred - savedMarket.metrics.procurementTransferred,
      refillRequest.expectedSellTotal);
    const refillReplay = await h.socketAck(robber.socket, 'npcTradeExchange', refillRequest);
    assert(refillReplay.ok, refillReplay.error);
    assert.equal(JSON.parse(fs.readFileSync(savesPath)).blackMarket.supplyReserve.medkit, afterRefill.supplyReserve.medkit);
    const emptyExchange = await h.socketAck(robber.socket, 'npcTradeExchange', {
      enemyId: merchant.id, buys: [], sells: []
    });
    assert(!emptyExchange.ok && /Выберите товары/.test(emptyExchange.error),
      'Exchange reaches item validation instead of a stale schedule or combat lock: ' + JSON.stringify(emptyExchange));
    let forcedClose = null;
    robber.socket.on('caravanTradeClosed', payload => { forcedClose = payload; });

    const robbery = await h.socketAck(robber.socket, 'robEncounterActor', { enemyId: merchant.id });
    assert(robbery.ok && robbery.changed === robbedIds.size,
      'Close-range robbery succeeds and turns only this caravan hostile: ' + JSON.stringify(robbery).slice(0, 700));
    assert.equal(robbery.enemies.length, robbedIds.size, 'The response lists only the robbed group');
    assert(robbery.enemies.every(row => robbedIds.has(row.id) && row.hostileToPlayer),
      'The robbed merchant and guards target the robber');
    await waitFor('trade forced closed on caravan attack', () => forcedClose);
    assert.equal(forcedClose.reason, 'combat');
    assert.equal(forcedClose.enemyId, merchant.id);
    await waitFor('viewer-specific hostility snapshot', () => {
      const rows = [...robbedIds].map(byEnemyId);
      return rows.every(row => row?.hostileToPlayer) ? rows : null;
    });
    assert([...otherIds, ...patrolIds].every(id => byEnemyId(id)?.hostileToPlayer === false),
      'The other caravan and same-faction patrol stay neutral');
    const closed = await h.socketAck(robber.socket, 'syncNpcTradeState', { enemyId: merchant.id });
    assert(!closed.ok && /нельзя торговать/.test(closed.error),
      'The robbed merchant closes trade during combat: ' + JSON.stringify(closed));
    const exchange = await h.socketAck(robber.socket, 'npcTradeExchange', {
      enemyId: merchant.id, buys: [{ id: 'medkit', qty: 1 }], sells: []
    });
    assert(!exchange.ok && /нельзя торговать/.test(exchange.error),
      'Direct trade packets cannot bypass the combat lock: ' + JSON.stringify(exchange).slice(0, 300));
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer(); await h.startServer(); await h.connectAndJoin(observer);
    const restored = JSON.parse(fs.readFileSync(savesPath)).blackMarket;
    assert.equal(restored.supplyReserve.medkit, afterRefill.supplyReserve.medkit, 'restart lost held supply receipts');
    assert.equal(restored.metrics.procurementTransferred, afterRefill.metrics.procurementTransferred);
    console.log('PASS mobile A-Life caravan shared exchange: supply replacement from held receipts, no extra emission, replay/restart/ammunition/mods; robbery range, group-only hostility, unaffected same-faction groups, closed trade');
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer();
    h.cleanupSync();
    fs.rmSync(scratch, { recursive: true, force: true });
  }
})().catch(async error => {
  console.error(error);
  console.error(h.serverLogs().slice(-3500));
  for (const account of Object.values(accounts)) h.closeSocket(account);
  await h.stopServer();
  h.cleanupSync();
  fs.rmSync(scratch, { recursive: true, force: true });
  process.exitCode = 1;
});
