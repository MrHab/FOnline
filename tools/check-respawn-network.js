#!/usr/bin/env node
'use strict';

// Victim-side, real-server respawn contract. No user saves or production port.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const net = require('node:net');
const cp = require('node:child_process');
const { io } = require('socket.io-client');
const { sanitizeKromkaOnboarding } = require('../src/server/kromka-onboarding');
const onboarding = require('../data/kromka/onboarding.json');

const ARENA = 'respawnNetworkArena', HOME = 'settlement';
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const hash = value => crypto.createHash('sha256').update(value).digest('hex');
const briefError = error => String(error?.message || error).split('\n')[0].slice(0, 300);
const distance = (a, b) => Math.hypot(Number(a.x) - Number(b.x), Number(a.z) - Number(b.z));
function need(value, message) { assert(value, message); }
async function until(label, query, milliseconds = 10000) {
  const deadline = Date.now() + milliseconds;
  do { const value = await query(); if (value) return value; await wait(75); } while (Date.now() < deadline);
  throw new Error('Timed out: ' + label);
}
function portClosed(port) {
  return new Promise(resolve => {
    const socket = net.connect({ host: '127.0.0.1', port });
    socket.once('connect', () => { socket.destroy(); resolve(false); });
    socket.once('error', () => resolve(true));
    socket.setTimeout(800, () => { socket.destroy(); resolve(false); });
  });
}
function projection(self) {
  return { hp: self.hp, maxHp: self.maxHp, dead: self.dead, downed: self.downed,
    downedUntil: self.downedUntil, x: self.x, z: self.z,
    medkits: (self.inventory || []).filter(row => row.id === 'medkit').reduce((n, row) => n + row.qty, 0),
    stimSeconds: self.artifactRuntime?.stimSeconds,
    activeCooldownCount: Object.keys(self.artifactRuntime?.activeCooldowns || {}).length,
    deathMarker: self.deathMapMarker || null };
}

async function main() {
  assert.equal(process.versions.node.split('.')[0], '22', 'Use the pinned Node22 runtime');
  need(!process.env.COMBAT_RUNTIME_PORT || process.env.COMBAT_RUNTIME_PORT === '0', 'Only PORT0 is allowed');
  process.env.COMBAT_RUNTIME_PORT = '0';
  process.env.COMBAT_RUNTIME_WAIT_MS = String(Math.max(120000, Number(process.env.COMBAT_RUNTIME_WAIT_MS || 0)));
  if (process.env.RESPAWN_NETWORK_REPORT) need(!fs.existsSync(process.env.RESPAWN_NETWORK_REPORT), 'Never overwrite an earlier respawn report');
  const report = { schema: 'roa.victimRespawnNetwork.v1', status: 'RUNNING', startedUtc: new Date().toISOString(),
    nodeVersion: process.version, requestedPort: 0, startupWaitMs: Number(process.env.COMBAT_RUNTIME_WAIT_MS),
    openingFixture: 'Two fresh registered characters, completed onboarding seeded offline; one1HP victim in an empty shared red-zone fixture. Authored Keys settlement/respawn/medic data are not changed.',
    servers: [], phases: [], attackAcks: [], observedRespawnEvents: 0,
    limitations: ['One post-onboarding PvP death and ordinary accessible Keys respawn; no siege/downed rescue/other settlement fallback acceptance.',
      'No Unity/UI/physical movement, full loot-suite, medic paid heal/cure, performance or whole-system acceptance. Respawn grants55% HP; it is not medic treatment.'] };
  const originalSpawn = cp.spawn;
  const children = [];
  cp.spawn = function(executable, args, options) {
    if (!args?.some(arg => path.resolve(arg) === path.resolve(__dirname, '../server.js')))
      return originalSpawn.apply(this, arguments);
    assert.equal(options.env.PORT, '0');
    const child = originalSpawn.apply(this, arguments);
    const row = { pid: child.pid, startedUtc: new Date().toISOString(), port: null, exitCode: null, signal: null };
    report.servers.push(row); children.push(child);
    child.once('exit', (code, signal) => Object.assign(row, { exitCode: code, signal, exitedUtc: new Date().toISOString() }));
    return child;
  };
  const h = require('./check-combat-runtime');
  report.temporaryDataDirectory = h.DATA_DIR;
  const accounts = {};
  let phase = 'register', respawns = [], authoritative = [], lastAttack;
  const start = async () => {
    await h.startServer();
    const port = Number(new URL(h.baseUrl()).port);
    need(port > 0 && port !== 3000, 'The isolated server must use a non-production port');
    const health = await h.request('/health');
    assert.equal(health.statusCode, 200); need(JSON.parse(health.body).ok, '/health must be ok');
    Object.assign(report.servers.at(-1), { port, healthStatus: 200, healthOk: true });
  };
  const headers = account => ({ Authorization: 'Bearer ' + account.token, 'X-Device-Id': account.deviceId,
    'X-Client-Instance-Id': account.clientInstanceId, 'X-Character-Lease-Id': account.join.characterLeaseId });
  const loadHttp = async account => {
    const response = await h.request('/api/characters/' + encodeURIComponent(account.characterId), { headers: headers(account) });
    assert.equal(response.statusCode, 200, 'Own victim HTTP load must succeed');
    const result = JSON.parse(response.body); need(result.ok && result.save, 'HTTP load must return saved state'); return result.save;
  };
  const observe = account => {
    account.socket.on('serverRespawn', value => { respawns.push(value); report.observedRespawnEvents++; });
    account.socket.on('authoritativePlayerState', value => { if (value.reason === 'deathRespawn') authoritative.push(value); });
  };
  const joinVictim = async account => {
    // Observe BEFORE join acknowledgement: a reconnect must not replay death
    // during admission either, not just after connectAndJoin returns.
    account.socket = io(h.baseUrl(), { parser: require('../src/server/player-frame-parser'),
      transports: ['websocket'], reconnection: false, timeout: 9000, autoConnect: false });
    observe(account);
    await new Promise((resolve, reject) => {
      account.socket.once('connect', resolve); account.socket.once('connect_error', reject); account.socket.connect();
    });
    const joined = await h.socketAck(account.socket, 'join', { token: account.token, deviceId: account.deviceId,
      clientInstanceId: account.clientInstanceId, characterId: account.characterId, name: account.name,
      deviceType: 'desktop', controlType: 'keyboard_mouse' });
    need(joined.ok && joined.self && joined.characterLeaseId, 'Observed victim join must succeed'); account.join = joined;
  };
  const assertSaved = (state, label, transaction, diedAt, marker) => {
    assert.equal(state.currentLocationId, HOME, label + ': saved destination');
    assert.equal(state.lastVisitedSettlementId, HOME, label + ': remembered settlement');
    need(state.player.hp > 0 && !state.player.downed && !state.player.downedUntil, label + ': alive, not downed');
    assert.equal(Number(state.inventory.medkit || 0), 0, label + ': dropped inventory must not return');
    assert.equal(state.deathLootTransactionId, transaction, label + ': exact death transaction');
    assert.equal(state.player.diedAt, diedAt, label + ': exact death epoch');
    assert.deepEqual(state.deathMapMarker, marker, label + ': exact unexpired death marker');
    assert.deepEqual(state.artifactRuntime.activeCooldowns, {}, label + ': no old cooldowns');
    assert.equal(state.artifactRuntime.stimUntil, 0, label + ': death clears stim runtime');
  };
  try {
    await start();
    for (const role of ['victim', 'killer']) {
      const a = accounts[role] = await h.registerAccount('respawn_' + role, crypto.randomBytes(4).toString('hex'));
      await h.connectAndJoin(a); h.closeSocket(a);
    }
    await wait(300); await h.stopServer();
    phase = 'offline-fixture';
    fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
    fs.writeFileSync(path.join(h.DATA_DIR, 'locations', ARENA + '.json'), JSON.stringify({
      id: ARENA, name: 'Victim respawn fixture', safe: false, pvpMode: 'pvpFullDrop', enemyCap: 0, spawnCount: 0,
      map: { width: 40, depth: 40, origin: 'center' }, ground: { preset: 'dryDirt' },
      spawn: { tx: 10, tz: 10 }, objects: [], containers: [], anomalies: [] }));
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savePath = path.join(h.DATA_DIR, 'saves.json'), saves = JSON.parse(fs.readFileSync(savePath));
    for (const [role, a] of Object.entries(accounts)) {
      h.seedCharacterState(a, { locationId: ARENA, spawnX: role === 'victim' ? 1 : -1, spawnZ: 1,
        special: { str: 7, per: 7, end: 6, cha: 5, int: 5, agi: 8, luck: 5 } }, users, saves);
      const state = saves.characters[users.users[a.login].id][a.characterId].state;
      state.kromkaOnboarding = sanitizeKromkaOnboarding({ ...state.kromkaOnboarding, phase: 'complete',
        tutorialCompleted: true, missionCompleted: true,
        completedTutorialSteps: onboarding.tutorial.steps.map(row => row.id),
        completedMissionSteps: onboarding.firstMission.steps.map(row => row.id) }, onboarding);
      state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
      state.inventory = role === 'victim' ? { medkit: 2 } : { pickaxe: 1 };
      state.equipment = { weapon: role === 'victim' ? 'fists' : 'pickaxe', offhand: '' };
      state.itemRuntime = {}; state.artifactRecords = []; state.artifactSlots = [];
      state.player.hp = role === 'victim' ? 1 : state.player.maxHp;
      state.player.itemConditions = { pickaxe: 100 }; state.player.injuries = {};
      // Load sanitizes these to its own bounded20s/120s deadlines. The fixture
      // must remain live even when startup takes the allowed120s.
      const future = Date.now() + report.startupWaitMs + 60000;
      state.artifactRuntime = role === 'victim' ? { stimUntil: future,
        activeCooldowns: { respawn_fixture: future } } : {};
    }
    fs.writeFileSync(savePath, JSON.stringify(saves));
    phase = 'live-death'; await start();
    await joinVictim(accounts.victim);
    await h.connectAndJoin(accounts.killer);
    const victim = accounts.victim, killer = accounts.killer;
    assert.equal(victim.join.locationId, ARENA); assert.equal(killer.join.roomId, victim.join.roomId);
    assert.equal(victim.join.self.hp, 1); assert.equal(projection(victim.join.self).medkits, 2);
    assert.equal(victim.join.self.kromkaOnboarding.phase, 'complete');
    need(victim.join.self.artifactRuntime.stimSeconds > 0, 'Seeded live timer must exist before death');
    const stimDeadline = victim.join.self.artifactRuntime.serverTime + victim.join.self.artifactRuntime.stimSeconds * 1000;
    need(victim.join.self.artifactRuntime.activeCooldowns.respawn_fixture > Date.now(), 'Seeded live cooldown must exist before death');
    need(distance(victim.join, killer.join) <= 2.6, 'Fixture players must actually be in melee range');
    const homeResponse = await h.request('/api/locations/' + HOME);
    assert.equal(homeResponse.statusCode, 200);
    const home = JSON.parse(homeResponse.body).location;
    need(home.safe === true && home.respawnAllowed === true, 'Actual destination must support safe respawn');
    const preferred = { x: (home.respawn.tx - Math.round(home.map.width / 2) / 2 + .5) * 2,
      z: (home.respawn.tz - Math.round(home.map.depth / 2) / 2 + .5) * 2 };
    for (let attempt = 0; attempt < 12 && !lastAttack?.killed; attempt++) {
      const result = lastAttack = await h.socketAck(killer.socket, 'playerHit', {
        targetId: victim.socket.id, weapon: 'pickaxe', mode: 'single',
        attackToken: 'respawn_' + crypto.randomBytes(8).toString('hex'),
        shotDirX: victim.join.x - killer.join.x, shotDirZ: victim.join.z - killer.join.z });
      report.attackAcks.push({ ok: result.ok === true, hit: result.hit === true, killed: result.killed === true,
        error: String(result.error || '').slice(0, 160) });
      need(result.ok, 'Real melee attack refused: ' + String(result.error || '').slice(0, 160));
      if (!result.killed) await wait(1350);
    }
    need(lastAttack?.killed, 'Actual accepted melee must kill the low-HP victim');
    const respawn = await until('victim serverRespawn', () => respawns[0]);
    const self = await until('victim deathRespawn authoritative self', () => authoritative[0]);
    assert.equal(respawn.ok, true); assert.equal(respawn.reason, 'death');
    need(respawn.t < stimDeadline, 'The timer-clear witness must precede natural stim expiry');
    assert.equal(respawn.locationId, HOME); assert.equal(respawn.lastVisitedSettlementId, HOME);
    need(respawn.roomId !== victim.join.roomId, 'Respawn must actually leave the death room');
    assert.equal(respawn.hp, Math.ceil(respawn.maxHp * .55), 'Respawn is55%HP, not full medic healing');
    need(Math.abs(respawn.x - preferred.x) <= 16.01 && Math.abs(respawn.z - preferred.z) <= 16.01,
      'Arrival must be within the authored respawn eight-tile safe search');
    assert.equal(self.hp, respawn.hp); assert.equal(self.dead, false); assert.equal(self.downed, false);
    assert.equal(self.downedUntil, 0); assert.equal(projection(self).medkits, 0);
    assert.equal(self.artifactRuntime.stimSeconds, 0); assert.deepEqual(self.artifactRuntime.activeCooldowns, {});
    assert.equal(self.deathMapMarker.locationId, ARENA);
    need(distance(self.deathMapMarker, victim.join) < .05, 'Marker must refer to actual victim death position');
    need(distance(self, respawn) < .01, 'Self and respawn arrival must agree');
    const live = await h.socketAck(victim.socket, 'state', { profileOnly: true });
    need(live.ok && live.self, 'New-life authoritative state request must work');
    assert.equal(live.self.dead, false); need(live.self.hp > 0, 'New life must be playable');
    const disk = await until('durable respawn state', () => {
      const value = h.readSavedCharacterState(victim); return value.currentLocationId === HOME && value.deathLootTransactionId ? value : null;
    });
    const transaction = disk.deathLootTransactionId, diedAt = disk.player.diedAt, marker = self.deathMapMarker;
    need(diedAt >= Date.parse(report.servers[1].startedUtc), 'Death epoch must be from this actual server run');
    assertSaved(disk, 'live disk', transaction, diedAt, marker);
    const loaded = await loadHttp(victim); assertSaved(loaded, 'live HTTP', transaction, diedAt, marker);
    report.phases.push({ name: 'death-to-live-respawn', result: 'PASS', respawnLocation: HOME,
      hp: respawn.hp, maxHp: respawn.maxHp, arrival: { x: respawn.x, z: respawn.z },
      deathTransactionSHA256: hash(transaction), victim: projection(self), httpAndDiskAgree: true });
    phase = 'restart-reconnect';
    for (const a of Object.values(accounts)) h.closeSocket(a);
    await wait(450); await h.stopServer();
    assertSaved(h.readSavedCharacterState(victim), 'stopped disk', transaction, diedAt, marker);
    await start(); await joinVictim(victim);
    assert.equal(victim.join.locationId, HOME); assert.equal(victim.join.lastVisitedSettlementId, HOME);
    assert.equal(victim.join.self.dead, false); assert.equal(victim.join.self.downed, false);
    need(victim.join.self.hp >= respawn.hp && victim.join.self.hp <= victim.join.self.maxHp, 'Reconnect must preserve healed life, allowing ordinary regeneration');
    assert.equal(projection(victim.join.self).medkits, 0);
    const reloaded = await loadHttp(victim); assertSaved(reloaded, 'restart HTTP', transaction, diedAt, marker);
    assertSaved(h.readSavedCharacterState(victim), 'restart disk', transaction, diedAt, marker);
    await wait(800);
    assert.equal(respawns.length, 1, 'Reconnect must not produce another death respawn');
    assert.equal(authoritative.length, 1, 'Reconnect must not replay the death authoritative event');
    const current = await h.socketAck(victim.socket, 'state', { profileOnly: true });
    need(current.ok && current.self && !current.self.dead && current.self.hp > 0, 'Restarted victim must still accept normal state requests');
    report.phases.push({ name: 'disk-process-restart-reconnect', result: 'PASS', exactTransactionAndMarker: true,
      duplicateRespawnEvents: 0, victim: projection(current.self), httpAndDiskAgree: true });
    report.status = 'PASS';
  } catch (error) {
    report.status = 'FAIL'; report.failure = { phase, message: briefError(error) }; throw error;
  } finally {
    for (const a of Object.values(accounts)) h.closeSocket(a);
    await wait(200); await h.stopServer(); h.cleanupSync(); cp.spawn = originalSpawn;
    report.finishedUtc = new Date().toISOString();
    report.cleanup = { temporaryDataRemoved: !fs.existsSync(h.DATA_DIR),
      ownedProcessesExited: children.every(child => child.exitCode !== null || child.signalCode !== null),
      ports: await Promise.all(report.servers.filter(row => row.port).map(async row => ({ port: row.port, closed: await portClosed(row.port) }))) };
    if (!report.cleanup.temporaryDataRemoved || !report.cleanup.ownedProcessesExited || report.cleanup.ports.some(row => !row.closed)) {
      report.status = 'FAIL'; report.cleanupFailure = true;
    }
    if (process.env.RESPAWN_NETWORK_REPORT) fs.writeFileSync(process.env.RESPAWN_NETWORK_REPORT, JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
    if (report.status === 'PASS') console.log('Victim respawn network PASS: actual death/serverRespawn/state,55%HP, Keys arrival, HTTP+disk, process restart/reconnect, one death transaction and no replay.');
    if (report.cleanupFailure) throw new Error('Owned fixture cleanup did not complete');
  }
  return report;
}

module.exports = { main };
if (require.main === module) main().catch(error => { console.error('Victim respawn network FAIL: ' + briefError(error)); process.exitCode = 1; });
