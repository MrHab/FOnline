#!/usr/bin/env node
'use strict';

// Проверяем реальные услуги двух стационарных NPC после шума в их комнате.
// Аукционер ведёт книгу столицы, а скупщик в Ключах даёт доступ к Чёрному рынку.
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const { cityDefinition, delay } = require('./lib/zone-walk');

const accounts = [];
const stations = [
  { locationId: 'scrapTown', service: 'auction' },
  { locationId: 'settlement', service: 'blackMarket' }
];

async function seedShooters() {
  await h.startServer();
  const suffix = Date.now().toString(36);
  for (const { service } of stations) {
    const account = await h.registerAccount(service.toLowerCase(), suffix);
    accounts.push(account);
    await h.connectAndJoin(account);
    h.closeSocket(account);
  }
  await delay(300);
  await h.stopServer();
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const filename = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(filename));
  for (const [i, { locationId, service }] of stations.entries()) {
    const row = cityDefinition(locationId).objects.find(row => row.entity?.service === service);
    assert(row?.entity?.stationary, `${locationId}: нет стационарного NPC сервиса ${service}`);
    h.seedCharacterState(accounts[i], {
      locationId, spawnX: row.position.x, spawnZ: row.position.z - 2,
      special: { str: 5, per: 5, end: 5, cha: 5, int: 5, agi: 10, luck: 5 },
      weapon: 'laserPistol', ammoType: 'energyCell', loaded: 3, reserveAmmo: 0
    }, users, saves);
  }
  fs.writeFileSync(filename, JSON.stringify(saves));
}

async function checkService(account, station, actor) {
  if (station.service === 'auction') {
    const book = await h.socketAck(account.socket, 'auctionAction', { action: 'state' });
    assert(book.ok, book.error);
    assert.equal(book.auction.marketId, station.locationId);
    assert.equal(actor.tradeOpen, false);
    const direct = await h.socketAck(account.socket, 'syncNpcTradeState', { enemyId: actor.id });
    assert.equal(direct.ok, false);
    assert.match(direct.error, /не торгует/);
  } else {
    const view = await h.socketAck(account.socket, 'syncNpcTradeState', { enemyId: actor.id });
    assert(view.ok, view.error);
    assert.equal(view.enemy.id, actor.id);
    assert.equal(actor.tradeOpen, true);
    assert.equal(view.market.sharedRewardMarket, true);
    assert.equal(view.readOnly, true);
  }
}

async function exerciseStation(account, station) {
  const snapshot = async () => {
    const world = await h.socketAck(account.socket, 'requestWorldState', { reason: 'quietTraders' });
    assert(world.ok, world.error);
    return world.state.enemies;
  };
  const actors = await snapshot();
  const actor = actors.find(row => !row.dead && row.service === station.service);
  assert(actor, `${station.locationId}: рабочий NPC ${station.service} отсутствует`);
  const distance = Math.hypot(actor.x - account.join.x, actor.z - account.join.z);
  assert(distance <= 5.2, `${actor.name}: стреляющий персонаж вне зоны обслуживания (${distance} м)`);
  await checkService(account, station, actor);

  // Берём стационарных городских акторов. Движущиеся караваны с их боевым
  // состоянием и ограниченными сессиями торговли живут по другим правилам.
  const quietServices = new Set(['auction', 'repair', 'medic', 'registrar', 'blackMarket']);
  const observed = actors.filter(row => !row.dead && row.hostileToPlayer === false &&
    (quietServices.has(row.service) || (row.role === 'merchant' && row.traderQuests?.length > 0)));
  assert(observed.some(row => row.id === actor.id));
  if (station.service === 'auction') assert(observed.length >= 3, 'неполный снимок служебных NPC Раздолья');
  const assertQuiet = current => {
    for (const before of observed) {
      const now = current.find(row => row.id === before.id);
      assert(now && !now.dead, `${before.name} пропал после шума`);
      const moved = Math.hypot(now.x - before.x, now.z - before.z);
      assert(moved < 0.05, `${before.name} сдвинулся на ${moved.toFixed(2)} м`);
      assert.notEqual(now.aiState, 'investigate', `${before.name} пошёл проверять шум`);
      assert.equal(now.serviceAvailable, true, `${before.name} прервал свою услугу`);
    }
  };
  for (let shot = 0; shot < 3; shot++) {
    const token = 'quiet_' + station.service + '_' + shot;
    const fired = await h.socketAck(account.socket, 'combatAttack', {
      weapon: 'laserPistol', mode: 'single', attackToken: token,
      combat: { token, weapon: 'laserPistol', mode: 'single', shots: 1 },
      equipment: { weapon: 'laserPistol' },
      x: account.join.x, z: account.join.z,
      angle: Math.atan2(account.join.x - actor.x, account.join.z - actor.z)
    });
    assert(fired.ok, fired.error);
    assert.equal(fired.reused, false);
    assert.equal(fired.shots, 1);
    await delay(900);
    assertQuiet(await snapshot());
  }
  await delay(2500);
  const after = await snapshot();
  assertQuiet(after);
  await checkService(account, station, after.find(row => row.id === actor.id));
  console.log('Quiet service OK', JSON.stringify({ locationId: station.locationId, service: station.service,
    actorId: actor.id, actorPosition: [actor.x, actor.z], shooterPosition: [account.join.x, account.join.z],
    distance, shots: 3, stationaryActors: observed.map(row => row.name), checkedSnapshotsAfterGunfire: 4 }));
}

(async () => {
  try {
    await seedShooters();
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    for (const [i, station] of stations.entries()) {
      await h.connectAndJoin(accounts[i]);
      await exerciseStation(accounts[i], station);
      h.closeSocket(accounts[i]);
    }
    console.log('Quiet traders network OK: capital services and the stationary Keys broker remain available under nearby gunfire.');
  } finally {
    accounts.forEach(h.closeSocket);
    await h.stopServer();
    h.cleanupSync();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
