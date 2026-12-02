#!/usr/bin/env node
'use strict';

// Actual paid NPC medicine on an isolated server; no Unity or user saves.
const assert = require('node:assert/strict');
const fs = require('node:fs'), path = require('node:path'), crypto = require('node:crypto');
const cp = require('node:child_process'), net = require('node:net'), os = require('node:os');
const quantity = require('./lib/authoritative-quantity');
const { sanitizeKromkaOnboarding } = require('../src/server/kromka-onboarding');
const onboarding = require('../data/kromka/onboarding.json');
const ROOT = path.resolve(__dirname, '..'), HOME = 'settlement', UNSAFE = 'medicUnsafeFixture';
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
function need(value, message) { assert(value, message); }
const errorText = error => String(error?.message || error).split('\n')[0].slice(0, 300);
const injuries = self => Object.keys(self.injuries || {}).filter(key => self.injuries[key] === true).sort();
const view = self => ({ hp: self.hp, maxHp: self.maxHp, injuries: injuries(self), marks: quantity(self, 'silver') });
const quoteExpected = self => {
  const missingHp = Math.max(0, Math.round(self.maxHp - self.hp)), injuryCount = injuries(self).length;
  return { missingHp, injuryCount, healCost: missingHp > 0 ? Math.max(5, Math.ceil(missingHp)) : 0, cureCost: injuryCount * 40 };
};
function closedPort(port) {
  return new Promise(resolve => {
    const socket = net.connect({ host: '127.0.0.1', port });
    socket.once('connect', () => { socket.destroy(); resolve(false); });
    socket.once('error', error => resolve(error.code === 'ECONNREFUSED'));
    socket.setTimeout(800, () => { socket.destroy(); resolve(false); });
  });
}
async function until(label, query, ms = 10000) {
  const end = Date.now() + ms;
  do { const value = await query(); if (value) return value; await wait(75); } while (Date.now() < end);
  throw new Error('Timed out: ' + label);
}

async function main() {
  assert.equal(process.versions.node.split('.')[0], '22', 'Pinned Node22 required');
  need(!process.env.COMBAT_RUNTIME_PORT || process.env.COMBAT_RUNTIME_PORT === '0', 'Only PORT0 allowed');
  process.env.COMBAT_RUNTIME_PORT = '0'; process.env.COMBAT_RUNTIME_WAIT_MS = '120000';
  if (process.env.MEDIC_NETWORK_REPORT) need(!fs.existsSync(process.env.MEDIC_NETWORK_REPORT), 'Never replace earlier evidence');
  const report = { schema: 'roa.paidMedicNetwork.v1', status: 'RUNNING', startedUtc: new Date().toISOString(),
    nodeVersion: process.version, requestedPort: 0, startupWaitMs: 120000, servers: [], memoryChecks: [], cases: [], acks: [],
    opening: 'Five fresh temporary characters; completed onboarding, health, non-DoT brokenArm and account marks seeded offline. Rich/poor/floor fixtures start beside unchanged authored Keys medic; far starts at authored Keys spawn; unsafe is a temp-only empty red-zone fixture.',
    limitations: ['No Unity UI, physical route, all capitals/injuries, blocked-LOS fixture or combat healing acceptance.',
      'HTTP checks own character HP/injuries/receipts; account marks are checked through authoritative Socket.IO self and temp account disk, not the character HTTP endpoint.'] };
  const nativeSpawn = cp.spawn, children = [];
  cp.spawn = function(executable, args, options) {
    if (!args?.some(arg => path.resolve(arg) === path.join(ROOT, 'server.js'))) return nativeSpawn.apply(this, arguments);
    assert.equal(options.env.PORT, '0');
    const child = nativeSpawn.apply(this, arguments), row = { pid: child.pid, startedUtc: new Date().toISOString(), port: null, exitCode: null, signal: null };
    children.push(child); report.servers.push(row);
    child.once('exit', (code, signal) => Object.assign(row, { exitCode: code, signal, exitedUtc: new Date().toISOString() }));
    return child;
  };
  const h = require('./check-combat-runtime'), accounts = {}, serviceEvents = [];
  report.temporaryDataDirectory = h.DATA_DIR;
  let phase = 'register', users, savedFinal, expectedMarks;
  const start = async () => {
    const free = os.freemem(); report.memoryChecks.push({ atUtc: new Date().toISOString(), freePhysicalBytes: free });
    need(free >= 3 * 1024 ** 3, 'Insufficient free physical memory for an isolated server; Unity was not touched');
    await h.startServer(); const port = Number(new URL(h.baseUrl()).port);
    need(port > 0 && port !== 3000, 'Actual server must have a non-production ephemeral port');
    const response = await h.request('/health'); assert.equal(response.statusCode, 200); need(JSON.parse(response.body).ok, 'Actual health must be ok');
    Object.assign(report.servers.at(-1), { port, health: 200, healthOk: true });
  };
  const stop = async () => { Object.values(accounts).forEach(h.closeSocket); await wait(250); await h.stopServer(); };
  const state = async account => {
    const result = await h.socketAck(account.socket, 'state', { profileOnly: true }); need(result.ok && result.self, 'Normal authoritative state required'); return result.self;
  };
  const act = async (account, action, requestId, ok = true, service = 'medic') => {
    const result = await h.socketAck(account.socket, 'baseServiceAction', { service, action, ...(requestId ? { requestId } : {}) });
    const row = { role: account.role, action, requestId: requestId || null, ok: result.ok === true,
      reused: result.reused === true, cost: result.cost ?? null, error: String(result.error || '').slice(0, 180) };
    if (result.self) row.self = view(result.self); report.acks.push(row);
    assert.equal(result.ok, ok, 'Actual medic ' + action + ' expected ok=' + ok + ': ' + row.error); return result;
  };
  const quote = async account => {
    const before = await state(account), result = await act(account, 'state');
    const expected = quoteExpected(before);
    for (const key of Object.keys(expected)) assert.equal(result[key], expected[key], 'Independent quote ' + key);
    assert.deepEqual(view(await state(account)), view(before), 'Read-only quote must not charge/treat'); return { self: before, expected };
  };
  const rejectUnchanged = async (account, action, id, pattern, service) => {
    const before = view(await state(account)), result = await act(account, action, id, false, service);
    need(pattern.test(result.error || ''), 'Expected exact medic guard category: ' + String(result.error || '').slice(0, 180));
    assert.deepEqual(view(await state(account)), before, 'Rejected medic action changed wallet/HP/injury state');
  };
  const receiptRows = saved => (saved.criticalActionLedger || []).filter(row => row.kind === 'baseServiceAction')
    .map(row => ({ requestId: row.requestId, fingerprint: row.fingerprint, result: row.result, t: row.t })).sort((a, b) => a.requestId.localeCompare(b.requestId));
  const disk = account => {
    const book = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'saves.json')));
    const id = users.users[account.login].id;
    return { state: book.characters[id][account.characterId].state, marks: book.accounts[id].marks };
  };
  const httpLoad = async account => {
    const response = await h.request('/api/characters/' + encodeURIComponent(account.characterId), { headers: {
      Authorization: 'Bearer ' + account.token, 'X-Device-Id': account.deviceId,
      'X-Client-Instance-Id': account.clientInstanceId, 'X-Character-Lease-Id': account.join.characterLeaseId } });
    assert.equal(response.statusCode, 200); const result = JSON.parse(response.body); need(result.ok && result.save, 'Own HTTP character load required'); return result.save;
  };
  const assertCured = (saved, label) => {
    assert.equal(saved.currentLocationId, HOME, label + ': actual destination');
    assert.deepEqual(injuries(saved.player), [], label + ': no injury returns');
    need(saved.player.hp > 0 && saved.player.hp <= saved.player.maxHp, label + ': valid live HP');
    assert.deepEqual(receiptRows(saved), receiptRows(savedFinal), label + ': exact persisted medical receipts');
  };
  try {
    await start();
    for (const role of ['rich', 'poor', 'floor', 'far', 'unsafe']) {
      const a = accounts[role] = await h.registerAccount('medic_' + role, crypto.randomBytes(4).toString('hex'));
      await h.connectAndJoin(a); h.closeSocket(a); await wait(100);
    }
    await stop(); phase = 'offline-fixture';
    users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savePath = path.join(h.DATA_DIR, 'saves.json'), book = JSON.parse(fs.readFileSync(savePath));
    const home = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/locations/settlement.json')));
    const medic = home.objects.find(row => row.entity?.service === 'medic'); need(medic, 'Authored Keys medic required');
    report.authoredMedic = { id: medic.id, locationId: HOME, x: medic.position.x, z: medic.position.z };
    fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
    fs.writeFileSync(path.join(h.DATA_DIR, 'locations', UNSAFE + '.json'), JSON.stringify({ id: UNSAFE, name: 'Unsafe medic guard fixture',
      safe: false, pvpMode: 'pvp', enemyCap: 0, spawnCount: 0, map: { width: 40, depth: 40, origin: 'center' }, spawn: { tx: 10, tz: 10 }, objects: [] }));
    for (const [role, a] of Object.entries(accounts)) {
      const point = role === 'far' ? home.spawn : role === 'unsafe' ? { x: 1, z: 1 } : { x: medic.position.x + 1.5, z: medic.position.z + 1.5 };
      h.seedCharacterState(a, { locationId: role === 'unsafe' ? UNSAFE : HOME, spawnX: point.x, spawnZ: point.z,
        special: { str: 5, per: 6, end: 6, cha: 5, int: 6, agi: 7, luck: 5 } }, users, book);
      const id = users.users[a.login].id, saved = book.characters[id][a.characterId].state;
      saved.kromkaOnboarding = sanitizeKromkaOnboarding({ ...saved.kromkaOnboarding, phase: 'complete', tutorialCompleted: true, missionCompleted: true,
        completedTutorialSteps: onboarding.tutorial.steps.map(row => row.id), completedMissionSteps: onboarding.firstMission.steps.map(row => row.id) }, onboarding);
      saved.globalMap = { ...(saved.globalMap || {}), onWorldMap: false };
      saved.inventory = {}; saved.equipment = { weapon: 'fists' }; saved.itemRuntime = {}; saved.artifactRuntime = {}; saved.artifactSlots = []; saved.artifactRecords = [];
      saved.player.hp = saved.player.maxHp - (role === 'floor' ? 2 : 17);
      saved.player.injuries = role === 'rich' || role === 'poor' ? { brokenArm: true } : {};
      book.accounts ||= {}; book.accounts[id] = { ...(book.accounts[id] || {}), marks: role === 'poor' ? 0 : 1000, sin: 0 };
    }
    fs.writeFileSync(savePath, JSON.stringify(book)); phase = 'paid-heal-cure'; await start();
    const rich = accounts.rich; await h.connectAndJoin(rich);
    rich.socket.on('authoritativePlayerState', value => { if (value.reason === 'baseService') serviceEvents.push(view(value)); });
    assert.equal(rich.join.locationId, HOME); assert.equal(rich.join.self.kromkaOnboarding.phase, 'complete');
    const actor = rich.join.worldState.enemies.find(row => row.service === 'medic' && row.hostileToPlayer === false && !row.dead);
    need(actor, 'Actual living nonhostile Keys medic must exist');
    need(Math.hypot(rich.join.x - actor.x, rich.join.z - actor.z) <= 5.2, 'Actual positive fixture must be near the actual medic');
    const first = await quote(rich); assert.equal(first.expected.missingHp, 17); assert.equal(first.expected.injuryCount, 1);
    const healId = 'medic_paid_heal', cureId = 'medic_paid_cure';
    const healed = await act(rich, 'heal', healId); assert.equal(healed.cost, 17); assert.equal(healed.self.hp, healed.self.maxHp);
    assert.deepEqual(injuries(healed.self), ['brokenArm']); assert.equal(quantity(healed.self, 'silver'), first.self.account.marks - 17);
    const healedView = view(healed.self), replayHeal = await act(rich, 'heal', healId);
    assert.equal(replayHeal.reused, true); assert.deepEqual(view(replayHeal.self), healedView);
    await rejectUnchanged(rich, 'heal', 'new_full_health', /Лечение не требуется/);
    await rejectUnchanged(rich, 'cure', healId, /id критического действия/);
    const second = await quote(rich); assert.equal(second.expected.cureCost, 40);
    const cured = await act(rich, 'cure', cureId); assert.equal(cured.cost, 40); assert.deepEqual(injuries(cured.self), []);
    expectedMarks = first.self.account.marks - 17 - 40; assert.equal(quantity(cured.self, 'silver'), expectedMarks);
    const curedView = view(cured.self), replayCure = await act(rich, 'cure', cureId);
    assert.equal(replayCure.reused, true); assert.deepEqual(view(replayCure.self), curedView);
    await rejectUnchanged(rich, 'cure', 'new_no_injury', /Травм нет/);
    await until('two actual service authoritative events', () => serviceEvents.length === 2);
    const durable = await until('paid medical account and receipts on disk', () => {
      const value = disk(rich); return value.marks === expectedMarks && receiptRows(value.state).length === 2 ? value : null;
    });
    savedFinal = durable.state; assertCured(savedFinal, 'live disk'); assert.equal(savedFinal.player.hp, cured.self.hp);
    const loaded = await httpLoad(rich); assertCured(loaded, 'live HTTP'); assert.equal(loaded.player.hp, cured.self.hp);
    report.cases.push({ name: 'paid-heal-cure-and-replay', result: 'PASS', quote: first.expected, healCost: 17, cureCost: 40,
      walletBefore: first.self.account.marks, walletAfter: expectedMarks, authoritativeServiceEvents: serviceEvents.length,
      exactPersistedMedicalReceipts: 2, resultingState: curedView });
    h.closeSocket(rich); await wait(200); phase = 'negatives-and-minimum-price';
    for (const role of ['poor', 'floor', 'far', 'unsafe']) {
      const a = accounts[role]; await h.connectAndJoin(a);
      if (role === 'poor') {
        const q = await quote(a); assert.equal(q.self.account.marks, 0); assert.equal(q.expected.healCost, 17); assert.equal(q.expected.cureCost, 40);
        await rejectUnchanged(a, 'heal', 'poor_heal', /Не хватает марок/); await rejectUnchanged(a, 'cure', 'poor_cure', /Не хватает марок/);
      } else if (role === 'floor') {
        const q = await quote(a); assert.equal(q.expected.missingHp, 2); assert.equal(q.expected.healCost, 5);
        const result = await act(a, 'heal', 'minimum_heal'); assert.equal(result.cost, 5);
        assert.equal(result.self.hp, result.self.maxHp); assert.equal(quantity(result.self, 'silver'), q.self.account.marks - 5);
      } else if (role === 'far') {
        need(Math.hypot(a.join.x - actor.x, a.join.z - actor.z) > 5.2, 'Far fixture must actually exceed service radius');
        await rejectUnchanged(a, 'heal', 'far_heal', /Медик должен быть рядом/);
      } else await rejectUnchanged(a, 'heal', 'unsafe_heal', /только в защищённом поселении/);
      report.cases.push({ name: role, result: 'PASS' }); h.closeSocket(a); await wait(200);
    }
    phase = 'restart-reconnect'; await stop();
    assert.equal(disk(rich).marks, expectedMarks); assertCured(disk(rich).state, 'stopped disk');
    await start(); await h.connectAndJoin(rich);
    assert.equal(rich.join.locationId, HOME); assert.deepEqual(injuries(rich.join.self), []);
    assert.equal(quantity(rich.join.self, 'silver'), expectedMarks); assert.equal(rich.join.self.hp, rich.join.self.maxHp);
    const beforeReplay = view(rich.join.self);
    for (const [action, id] of [['heal', healId], ['cure', cureId]]) {
      const replay = await act(rich, action, id); assert.equal(replay.reused, true); assert.deepEqual(view(replay.self), beforeReplay);
    }
    await rejectUnchanged(rich, 'heal', 'restart_new_full', /Лечение не требуется/);
    await rejectUnchanged(rich, 'cure', 'restart_new_empty', /Травм нет/);
    const restarted = await httpLoad(rich); assertCured(restarted, 'restart HTTP');
    assert.equal(disk(rich).marks, expectedMarks); assertCured(disk(rich).state, 'restart disk');
    report.cases.push({ name: 'real-process-restart-reconnect-replay', result: 'PASS', exactReceipts: true,
      exactAccountMarks: expectedMarks, noRepeatedPayment: true, hp: rich.join.self.hp, maxHp: rich.join.self.maxHp });
    report.status = 'PASS';
  } catch (error) { report.status = 'FAIL'; report.failure = { phase, message: errorText(error) }; throw error; }
  finally {
    await stop(); h.cleanupSync(); cp.spawn = nativeSpawn;
    report.finishedUtc = new Date().toISOString();
    report.cleanup = { temporaryDataRemoved: !fs.existsSync(h.DATA_DIR), ownedProcessesExited: children.every(child => child.exitCode !== null || child.signalCode !== null),
      ports: await Promise.all(report.servers.filter(row => row.port).map(async row => ({ port: row.port, closed: await closedPort(row.port) }))) };
    if (!report.cleanup.temporaryDataRemoved || !report.cleanup.ownedProcessesExited || report.cleanup.ports.some(row => !row.closed)) {
      report.status = 'FAIL'; report.cleanupFailure = true;
    }
    if (process.env.MEDIC_NETWORK_REPORT) fs.writeFileSync(process.env.MEDIC_NETWORK_REPORT, JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
    if (report.status === 'PASS') console.log('Paid medic network PASS: actual authored NPC, independent prices, heal+cure, exact account debits, replay/shortage/context guards, HTTP+disk, restart/reconnect and no double payment.');
    if (report.cleanupFailure) throw new Error('Owned medic fixture cleanup failed');
  }
  return report;
}
module.exports = { main };
if (require.main === module) main().catch(error => { console.error('Paid medic network FAIL: ' + errorText(error)); process.exitCode = 1; });
