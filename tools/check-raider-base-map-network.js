#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const { io } = require('socket.io-client');
const h = require('./check-combat-runtime');
const zoneWalk = require('./lib/zone-walk');
const catalog = require('../src/server/public-events').normalizePublicEventCatalog(
  require('../data/kromka/public-events.json'));

const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const getMap = () => new Promise((resolve, reject) => {
  http.get(h.baseUrl() + '/api/world-map', response => {
    let body = '';
    response.on('data', chunk => { body += chunk; });
    response.on('end', () => {
      try { resolve(JSON.parse(body).map); } catch (error) { reject(error); }
    });
  }).on('error', reject);
});
const marker = (map, site) => map.zones.find(zone => zone.id === site.zoneId)
  ?.alifeSites?.find(row => row.id === site.id);

(async () => {
  let socket;
  let observer;
  try {
    const health = await h.startServer();
    assert.equal(health.ok, true);
    const initial = await getMap();
    for (const site of catalog.raiderBaseSites) {
      const row = marker(initial, site);
      assert(row, `${site.id} is on the world map before activation`);
      assert.equal(row.active, false);
      assert(row.nextActiveAt > Date.now(), 'inactive marker carries a future activation time');
    }
    observer = await h.registerAccount('raiderbase', Date.now().toString(36));
    await h.connectAndJoin(observer);
    h.closeSocket(observer);
    await h.stopServer();

    zoneWalk.placeInZone(h, { observer }, 'observer', catalog.raiderBaseSites[0].zoneId,
      zoneWalk.world({ tx: 80, tz: 80 }));

    const savesFile = path.join(h.DATA_DIR, 'saves.json');
    const saves = fs.existsSync(savesFile) ? JSON.parse(fs.readFileSync(savesFile, 'utf8')) : {};
    saves.publicEvents = { version: 1, startedAt: Date.now() - 300000,
      counter: 0, events: {}, raiderBaseNextAt: {} };
    fs.writeFileSync(savesFile, JSON.stringify(saves));
    assert.equal((await h.startServer()).ok, true);
    socket = io(h.baseUrl(), { transports: ['websocket'], forceNew: true,
      reconnection: false, timeout: 8000 });
    await new Promise((resolve, reject) => {
      socket.once('connect', resolve);
      socket.once('connect_error', reject);
    });
    const pushed = [];
    socket.on('raiderBase:sites', payload => pushed.push(payload));
    const deadline = Date.now() + 12000;
    let live;
    while (Date.now() < deadline) {
      live = await getMap();
      if (marker(live, catalog.raiderBaseSites[0])?.active) break;
      await wait(300);
    }
    const first = marker(live, catalog.raiderBaseSites[0]);
    const second = marker(live, catalog.raiderBaseSites[1]);
    assert.equal(first?.active, true, 'the scheduled base becomes active at its authored location');
    assert.equal(second?.active, false, 'the other base keeps its own countdown');
    assert.equal(first.id, catalog.raiderBaseSites[0].id, 'the active icon keeps its stable ID');
    assert(second.nextActiveAt > Date.now());
    assert(pushed.some(update => update.sites?.some(row => row.id === first.id && row.active)),
      'all connected maps receive the activation without reopening');
    await h.connectAndJoin(observer);
    const local = observer.join.worldState?.alife?.sites?.find(row => row.id === first.id);
    assert.equal(local?.active, true, 'the local map snapshot carries the active base at the same ID');
    assert(Number.isFinite(local.x) && Number.isFinite(local.z));
    console.log('Raider base map network OK: /health, Socket.IO, inactive world icons, live activation broadcast, local marker and independent countdown.');
  } finally {
    if (socket) socket.disconnect();
    h.closeSocket(observer);
    await h.stopServer();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
