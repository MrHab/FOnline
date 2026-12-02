#!/usr/bin/env node
'use strict';
// Actual authenticated sockets against one unchanged production entry point.
// Accounts/runtime data, port, reports and all owned processes are isolated.
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const crypto = require('node:crypto');
const http = require('node:http');
const { spawn, fork } = require('node:child_process');
const { performance } = require('node:perf_hooks');
const assert = require('node:assert/strict');
const ROOT = path.resolve(__dirname, '..');
const OUT = path.resolve(process.env.WORLD_LOAD_OUTPUT || `D:/tmp/kromka-world-load-${Date.now()}`);
fs.mkdirSync(OUT, { recursive: true }); process.env.COMBAT_RUNTIME_TMPDIR = OUT;
const h = require('./check-combat-runtime');
// The load generator needs spawn/navigation metadata, not millions of terrain
// vertices. Keep the full catalogue in the actual server process only.
const catalog = { profiles: (() => {
  const source = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/sector-surfaces.json'), 'utf8'));
  return source.profiles.map(({ locationId, width, depth, navigation, hub }) =>
    ({ locationId, width, depth, navigation, hub }));
})() };
const authoredLocations = require('../data/kromka/locations.json').locations;
const fixtureLocations = new Map();
const roomLimit = Number(process.env.WORLD_LOAD_ROOMS || 197);
const perRoom = Number(process.env.WORLD_LOAD_PER_ROOM || 100);
const duration = Number(process.env.WORLD_LOAD_SECONDS || 60);
const workerCount = Math.min(Number(process.env.WORLD_LOAD_WORKERS || 4), roomLimit);
const admissionConcurrency = Number(process.env.WORLD_LOAD_ADMISSION_CONCURRENCY || 12);
const serverHeapMb = Number(process.env.WORLD_LOAD_HEAP_MB || 3072);
assert(Number.isInteger(workerCount) && workerCount >= 1 && workerCount <= 4);
assert(Number.isInteger(admissionConcurrency) && admissionConcurrency >= 1 && admissionConcurrency <= 64);
assert(Number.isInteger(serverHeapMb) && serverHeapMb >= 256 && serverHeapMb <= 16384);
const profiles = catalog.profiles.slice(0, roomLimit);
assert.equal(Number(process.versions.node.split('.')[0]), 22, 'Use pinned Node 22');
assert.equal(catalog.profiles.length, 197); assert.equal(new Set(catalog.profiles.map(p => p.locationId)).size, 197);
assert(Number.isInteger(roomLimit) && roomLimit > 0 && roomLimit <= 197);
assert(Number.isInteger(perRoom) && perRoom > 0 && perRoom <= 100 && duration >= 10);
assert(fs.realpathSync(h.DATA_DIR).startsWith(fs.realpathSync(OUT) + path.sep));
const target = Number(process.env.WORLD_LOAD_PLAYERS || roomLimit * perRoom), workers = [], live = new Map();
assert(Number.isInteger(target) && target >= roomLimit && target <= roomLimit * perRoom);
const expected = id => {
  const index = profiles.findIndex(p => p.locationId === id);
  return Math.max(0, Math.min(perRoom, Math.floor((target - 1 - index) / roomLimit) + 1));
};
const savedTarget = Number(process.env.WORLD_LOAD_SAVED_PLAYERS || target);
assert(Number.isInteger(savedTarget) && savedTarget >= target);
let server, port = 0, abortReason = '', stage = 'fixture', reportTimer, watchdog, lowMemorySamples = 0;
let previousHostCpu = os.cpus();
const compressionVersion = process.env.WORLD_LOAD_COMPRESSION === '1' ? 1 : 0;
const binaryVersion = process.env.WORLD_LOAD_BINARY === '1' ? 1 : 0;
process.env.PLAYER_FRAME_BINARY = binaryVersion ? '1' : '0';
const report = { status: 'RUNNING', startedUtc: new Date().toISOString(), target: { rooms: roomLimit, perRoom, players: target, seconds: duration, workers: workerCount, compressionVersion },
  scope: 'One server, actual Socket.IO/WebSocket transports, one full-decoding observer per location; other transports consume all bytes. No Unity FPS measurement.',
  productionEntry: path.join(ROOT, 'server.js'), output: OUT, dataDir: h.DATA_DIR, healthSamples: [], errors: [], milestones: [], rooms: [] };
const delay = ms => new Promise(r => setTimeout(r, ms));
report.target.binaryVersion = binaryVersion;
report.target.admissionConcurrencyPerWorker = admissionConcurrency;
report.target.serverHeapMb = serverHeapMb;
report.target.interestMode = process.env.PLAYER_INTEREST_MODE || 'room';
report.target.placement = process.env.WORLD_LOAD_PLACEMENT || 'authored-nodes';
const clone = x => JSON.parse(JSON.stringify(x));
const percentile = (a, p) => a.length ? [...a].sort((a,b) => a-b)[Math.min(a.length-1, Math.floor(a.length*p))] : null;
function flush() {
  const rooms = profiles.map(p => live.get(p.locationId) || { locationId: p.locationId, admitted: 0, connected: 0 });
  report.stage = stage; report.rooms = rooms; report.admitted = rooms.reduce((n, r) => n + r.admitted, 0);
  report.connected = rooms.reduce((n, r) => n + r.connected, 0); report.roomsWithPlayers = rooms.filter(r => r.connected > 0).length;
  report.completedRooms = rooms.filter(r => r.connected === expected(r.locationId)).length;
  report.hostFreeMemoryMB = Math.round(os.freemem() / 1048576);
  report.loadGenerators = workers.map(w => ({ pid: w.pid, ...w.generatorLoad }));
  fs.writeFileSync(path.join(OUT, 'report.json'), JSON.stringify(report, null, 2));
}
function request(timeout = 5000) {
  return new Promise((resolve, reject) => {
    const started = performance.now(), startedAt = Date.now();
    const req = http.get({ hostname: '127.0.0.1', port, path: '/health', timeout }, res => {
      let body = ''; res.setEncoding('utf8'); res.on('data', b => body += b);
      res.on('end', () => { try {
        const receivedAt = Number(res.headers['x-diag-received-at']);
        const handledMs = Number(res.headers['x-diag-handler-ms']);
        const diagnostic = Number.isFinite(receivedAt) && Number.isFinite(handledMs)
          ? { requestStartedAt: startedAt, serverReceivedAt: receivedAt, serverHandlerMs: handledMs } : {};
        resolve({ ms: performance.now() - started, ...diagnostic, ...JSON.parse(body) });
      } catch(e) { reject(e); } });
    });
    req.on('timeout', () => req.destroy(new Error('/health timeout'))); req.on('error', reject);
  });
}
function writeMap(fd, entries) {
  fs.writeSync(fd, '{'); let first = true;
  for (const [key, value] of entries) { if (!first) fs.writeSync(fd, ','); first = false; fs.writeSync(fd, JSON.stringify(key) + ':' + JSON.stringify(value)); }
  fs.writeSync(fd, '}');
}
function writeDatabase(file, base, replacements) {
  const fd = fs.openSync(file, 'w');
  try {
    fs.writeSync(fd, '{'); let first = true;
    for (const key of new Set([...Object.keys(base), ...Object.keys(replacements)])) {
      if (!first) fs.writeSync(fd, ','); first = false; fs.writeSync(fd, JSON.stringify(key) + ':');
      if (replacements[key]) writeMap(fd, replacements[key]()); else fs.writeSync(fd, JSON.stringify(base[key]));
    }
    fs.writeSync(fd, '}');
  } finally { fs.closeSync(fd); }
}
async function fixture() {
  const seed = {}; await h.bootstrapCharacters(seed);
  const usersPath = path.join(h.DATA_DIR, 'users.json'), savesPath = path.join(h.DATA_DIR, 'saves.json');
  const users = JSON.parse(fs.readFileSync(usersPath)), saves = JSON.parse(fs.readFileSync(savesPath));
  const templateUser = users.users[seed.target.login], templateSave = saves.characters[templateUser.id][seed.target.characterId];
  const groups = Array.from({ length: workerCount }, () => []), all = [];
  // Admission waves touch every location before filling any one location.
  for (let seat = 0; seat < perRoom; seat++) for (let index = 0; index < profiles.length; index++) {
    if (all.length >= target) break;
    const p = profiles[index], suffix = index + '_' + seat;
    if (!fixtureLocations.has(p.locationId)) {
      const zoneFile = path.join(ROOT, 'data/zones/authored', p.locationId + '.json');
      fixtureLocations.set(p.locationId, fs.existsSync(zoneFile)
        ? JSON.parse(fs.readFileSync(zoneFile, 'utf8'))
        : authoredLocations.find(row => row.id === p.locationId) || {});
    }
    const authored = fixtureLocations.get(p.locationId);
    const nodes = (p.navigation?.nodes || []).filter(n => Number.isFinite(n.x) && Number.isFinite(n.z)
      && Math.abs(n.x) < p.width / 2 - 10 && Math.abs(n.z) < p.depth / 2 - 10
      && (authored.anomalyFields || []).every(f => Math.hypot(n.x-f.x,n.z-f.z) > Number(f.radius || 0)+4));
    const nodeIndex = process.env.WORLD_LOAD_PLACEMENT === 'dense' ? 0 : seat % Math.max(1, nodes.length);
    const at = nodes[nodeIndex] || p.hub || { x: 0, z: 0 };
    const account = { login: 'world_load_' + suffix, userId: 'u_world_load_' + suffix, characterId: 'c_world_load_' + suffix,
      token: crypto.randomBytes(32).toString('hex'), deviceId: 'world_device_' + suffix, clientInstanceId: 'world_client_' + suffix,
      locationId: p.locationId, x: Number(at.x || 0) + (seat % 5 - 2) * .08, z: Number(at.z || 0) };
    all.push(account); groups[index % workerCount].push(account);
  }
  const saved = [...all];
  for (let i = all.length; i < savedTarget; i++) saved.push({ ...all[i % all.length],
    login: 'world_offline_' + i, userId: 'u_world_offline_' + i, characterId: 'c_world_offline_' + i,
    token: crypto.randomBytes(32).toString('hex'), deviceId: 'offline_device_' + i });
  writeDatabase(usersPath, users, {
    users: function* () { yield* Object.entries(users.users); for (const a of saved) yield [a.login, { ...clone(templateUser), id: a.userId, login: a.login }]; },
    sessions: function* () { yield* Object.entries(users.sessions); for (const a of saved) yield [a.token, { userId: a.userId, login: a.login, deviceId: a.deviceId,
      deviceType: 'desktop', controlType: 'keyboard_mouse', createdAt: Date.now(), lastSeenAt: Date.now(), activeSocketId: '' }]; }
  });
  writeDatabase(savesPath, saves, { characters: function* () {
    yield* Object.entries(saves.characters);
    for (const a of saved) {
      const row = clone(templateSave); row.id = a.characterId;
      row.state.player.x = a.x; row.state.player.z = a.z;
      row.state.locationId = row.state.currentLocationId = row.state.player.locationId = a.locationId;
      delete row.state.serverLocationContext; row.state.locationContext = { locationId: a.locationId, roomId: a.locationId };
      row.state.characterProfile.serverCharacterId = a.characterId;
      row.summary = { ...(row.summary || {}), id: a.characterId, locationId: a.locationId };
      yield [a.userId, { [a.characterId]: row }];
    }
  } });
  report.fixture = { savedPlayers: savedTarget, templateSaveBytes: Buffer.byteLength(JSON.stringify(templateSave)), usersBytes: fs.statSync(usersPath).size, savesBytes: fs.statSync(savesPath).size };
  return groups.map((rows, i) => { const file = path.join(h.DATA_DIR, `world-clients-${i}.json`); fs.writeFileSync(file, JSON.stringify(rows)); return file; });
}
async function boot() {
  stage = 'server-start'; const log = fs.createWriteStream(path.join(OUT, 'server.log'));
  server = spawn(process.execPath, ['--expose-gc', '--max-old-space-size=' + serverHeapMb,
    ...(process.env.WORLD_LOAD_PRELOAD ? ['--require', path.resolve(process.env.WORLD_LOAD_PRELOAD)] : []),
    ...(process.env.WORLD_LOAD_PROFILE ? ['--prof', '--logfile=' + path.join(OUT, 'v8.log')] : []), path.join(ROOT, 'server.js')], {
    cwd: ROOT, env: { ...process.env, PORT: '0', DATA_DIR: h.DATA_DIR, CORS_ORIGINS: '', KROMKA_WEATHER: 'clear', RUNTIME_LOAD_DIAGNOSTICS: '1', KROMKA_TEST_SHIFT_EPOCH_MS: String(Date.now()) },
    stdio: ['ignore', 'pipe', 'pipe'] });
  report.serverPid = server.pid;
  server.stdout.on('data', b => { log.write(b); const m = String(b).match(/server listening on :(\d+)/); if (m) port = Number(m[1]); });
  server.stderr.on('data', b => log.write(b));
  server.on('exit', (code, signal) => { report.serverExit = { code, signal }; if (stage !== 'cleanup') abortReason ||= `Server exited: ${code}/${signal}`; log.end(); });
  const deadline = Date.now() + 120000;
  while (Date.now() < deadline && !abortReason) {
    if (port) { try { const health = await request(); if (health.ok) { report.initialHealth = health; report.port = port; return; } } catch {} }
    await delay(250);
  }
  throw new Error(abortReason || 'Server startup exceeded 120 s');
}
async function main() {
  await delay(0); global.gc?.();
  const files = await fixture(); flush(); console.log(`Prepared ${target} accounts across ${roomLimit} authored locations; saves ${Math.round(report.fixture.savesBytes / 1048576)} MB`);
  // Authored tile maps were needed only to select safe fixture positions.
  // Keeping all 197 documents here competes with the real server for RAM.
  fixtureLocations.clear();
  await delay(0); global.gc?.();
  report.generatorCoordinatorMemory = process.memoryUsage();
  await boot(); stage = 'admission'; report.admissionStartedUtc = new Date().toISOString();
  let admissionFinished = 0, fatalErrors = 0;
  for (let i = 0; i < files.length; i++) {
    const worker = fork(path.join(__dirname, 'lib/world-load-socket-worker.js'), [], { execArgv: ['--max-old-space-size=512'], stdio: ['ignore', 'ignore', 'pipe', 'ipc'] });
    workers.push(worker); worker.stderr.on('data', b => fs.appendFileSync(path.join(OUT, 'worker-errors.log'), b));
    worker.on('message', m => {
      if (m.generatorLoad) worker.generatorLoad = m.generatorLoad;
      if (stage === 'cleanup') return;
      for (const r of m.rooms || []) live.set(r.locationId, r);
      if (m.type === 'admission-finished') admissionFinished++;
      if (m.type === 'admission-error' || m.type === 'fatal') { report.errors.push(m); if (++fatalErrors >= 3 || m.type === 'fatal') abortReason ||= 'Admission errors: ' + m.error; }
      if (m.type === 'result') worker.finalResult = m;
    });
    worker.on('exit', (code, signal) => { if (stage !== 'cleanup') abortReason ||= `Client worker exited: ${code}/${signal}`; });
    const aliases = process.env.WORLD_LOAD_CLIENT_ALIASES === '1'
      || (process.env.WORLD_LOAD_CLIENT_ALIASES !== '0' && target > 12000);
    worker.send({ type: 'init', url: `http://127.0.0.1:${port}`, localAddress: aliases ? `127.0.0.${i + 2}` : undefined,
      accountsFile: files[i], concurrency: admissionConcurrency, compressionVersion, binaryVersion });
  }
  reportTimer = setInterval(() => {
    flush(); console.log(`${stage}: ${report.connected}/${target} players, ${report.roomsWithPlayers}/${roomLimit} rooms, ${report.completedRooms} full rooms; free ${report.hostFreeMemoryMB} MB`);
  }, 10000);
  let healthPending = false;
  watchdog = setInterval(async () => {
    const currentCpu = os.cpus(); let totalCpu = 0, idleCpu = 0;
    for (let i = 0; i < currentCpu.length; i++) {
      const previous = previousHostCpu[i]?.times, current = currentCpu[i].times;
      if (!previous) continue;
      for (const key of Object.keys(current)) totalCpu += current[key] - previous[key];
      idleCpu += current.idle - previous.idle;
    }
    previousHostCpu = currentCpu;
    const hostCpuBusyPercent = totalCpu > 0 ? 100 * (1 - idleCpu / totalCpu) : null;
    const free = os.freemem() / 1048576;
    lowMemorySamples = free < 512 ? lowMemorySamples + 1 : 0;
    if (lowMemorySamples >= 3) abortReason ||= 'Host free memory below 512 MB for three consecutive samples';
    if (healthPending) return; healthPending = true;
    try { const health = await request(); report.healthSamples.push({ at: Date.now(), stage, hostCpuBusyPercent, hostFreeMemoryMB: Math.round(free), ...health }); }
    catch(e) { report.healthSamples.push({ at: Date.now(), stage, error: e.message }); }
    finally { healthPending = false; }
  }, 1000);
  const deadline = Date.now() + Number(process.env.WORLD_LOAD_ADMISSION_MS || 240000);
  while (admissionFinished < workers.length && !abortReason && Date.now() < deadline) await delay(250);
  flush();
  if (abortReason) throw new Error(abortReason);
  if (admissionFinished !== workers.length) throw new Error(`Target not admitted within admission window: ${report.connected}/${target}`);
  if (report.connected !== target) throw new Error(`Admission failed: ${report.connected}/${target}; ${report.errors.map(row => row.error).join('; ')}`);
  assert(report.rooms.every(r => r.connected === expected(r.locationId)));
  report.fullAdmissionUtc = new Date().toISOString(); console.log(`ALL ${target} players are simultaneously connected in ${roomLimit} locations`);
  stage = 'settle';
  const settleStarted = performance.now();
  while (performance.now() - settleStarted < Number(process.env.WORLD_LOAD_SETTLE_MS || 15000) && !abortReason) await delay(250);
  if (abortReason) throw new Error(abortReason);
  stage = 'movement'; const before = await request(); const started = performance.now();
  for (const worker of workers) worker.send({ type: 'start' });
  while (performance.now() - started < duration * 1000 && !abortReason) await delay(250);
  for (const worker of workers) worker.send({ type: 'stop' });
  const resultDeadline = Date.now() + 10000;
  while (workers.some(w => !w.finalResult) && Date.now() < resultDeadline) await delay(100);
  if (abortReason) throw new Error(abortReason);
  assert(workers.every(w => w.finalResult), 'Missing client measurement results');
  const final = workers.flatMap(w => w.finalResult.rooms); for (const row of final) live.set(row.locationId, row);
  const elapsed = (performance.now() - started) / 1000, health = await request();
  assert(before.activeRoomAiTick?.rooms && health.activeRoomAiTick?.rooms, 'Missing real per-room AI diagnostics');
  const beforeAi = new Map(before.activeRoomAiTick.rooms.map(room => [room.roomId,room.updates]));
  const afterAi = new Map(health.activeRoomAiTick.rooms.map(room => [room.roomId,room.updates]));
  report.measurement = { elapsed, health, movementProcessed: health.realtimeNetwork.movementPackets.processed - before.realtimeNetwork.movementPackets.processed,
    movementReceived: health.realtimeNetwork.movementPackets.received - before.realtimeNetwork.movementPackets.received,
    movementRateDropped: health.realtimeNetwork.movementPackets.rateDropped - before.realtimeNetwork.movementPackets.rateDropped,
    movementStaleDropped: health.realtimeNetwork.movementPackets.staleDropped - before.realtimeNetwork.movementPackets.staleDropped,
    rooms: final.map(r => ({ ...r, ages: undefined, rtt: undefined, joinMs: undefined, movementFramesPerSecond: r.frames / elapsed,
      aiUpdatesPerSecond: ((afterAi.get(r.locationId)||0)-(beforeAi.get(r.locationId)||0))/elapsed,
      pingMs: { median: percentile(r.rtt, .5), p95: percentile(r.rtt, .95), max: r.rtt.length ? Math.max(...r.rtt) : null },
      packetAgeMs: { median: percentile(r.ages, .5), p95: percentile(r.ages, .95), max: r.ages.length ? Math.max(...r.ages) : null } })) };
  const movementHealth = report.healthSamples.filter(sample => sample.stage === 'movement');
  for (const task of ['runtimeTick', 'shiftTick', 'mobilePartyPositionTick', 'artifactStateTick', 'activeRoomAiTick'])
    assert.equal(health[task]?.failures, 0, task + ' failed during the load scenario');
  if (binaryVersion) assert(health.realtimeNetwork.playerFrames.binary.frames > 0, 'Binary movement was not actually negotiated');
  const healthTimes = movementHealth.filter(sample => Number.isFinite(sample.ms)).map(sample => sample.ms);
  report.measurement.healthLatencyMs = { median: percentile(healthTimes, .5), p95: percentile(healthTimes, .95),
    max: healthTimes.length ? Math.max(...healthTimes) : null };
  for (const r of report.measurement.rooms) {
    assert.equal(r.connected, expected(r.locationId), r.locationId + ' lost connections'); assert.equal(r.foreignRoomPackets, 0, r.locationId + ' received another room');
    assert.equal(r.errors.length, 0, r.locationId + ' client errors/death: ' + r.errors.join('; '));
    assert(r.observedActors >= expected(r.locationId) - 1, r.locationId + ' did not see its entire crowd');
    assert(r.sent / expected(r.locationId) / elapsed >= 15, r.locationId + ' load generator below 15 Hz');
    assert(r.movementFramesPerSecond >= 15, r.locationId + ' movement delivery below 15 Hz'); assert.equal(r.pingTimeouts, 0, r.locationId + ' ping timeouts');
    assert(r.pingMs.p95 !== null && r.pingMs.p95 <= 100, r.locationId + ' local game ping p95 exceeds 100 ms');
    assert(r.aiUpdatesPerSecond >= .75 * 1000 / health.activeRoomAiTick.intervalMs,
      r.locationId + ' NPC AI slowed below 75% of its authored cadence');
  }
  const sent = final.reduce((n,r) => n+r.sent, 0); assert(report.measurement.movementProcessed >= sent * .75, 'Less than 75% of actual movement input processed');
  assert(movementHealth.every(sample => !sample.error), 'Health request failed during movement');
  assert(report.measurement.healthLatencyMs.p95 !== null && report.measurement.healthLatencyMs.p95 <= 100,
    'Local /health p95 exceeds 100 ms during movement');
  report.status = 'PASS';
}
async function cleanup() {
  stage = 'cleanup'; clearInterval(reportTimer); clearInterval(watchdog);
  // Stop the owned test server before closing thousands of clients, avoiding
  // an unrelated disconnect-persistence storm during teardown.
  if (server && server.exitCode === null) { server.kill(); await Promise.race([new Promise(r => server.once('exit', r)), delay(3000)]); }
  for (const worker of workers) { if (worker.connected) worker.send({ type: 'close' }); }
  await delay(500); for (const worker of workers) if (worker.exitCode === null) worker.kill();
  await h.stopServer(); h.cleanupSync();
}
main().catch(error => { report.status = 'FAILED'; report.failedStage = stage; report.failure = error.stack; console.error(error.message); process.exitCode = 1; })
  .finally(async () => { flush(); await cleanup(); report.finishedUtc = new Date().toISOString(); flush(); console.log(JSON.stringify({ status: report.status, admitted: report.admitted, connectedAtEnd: report.connected, target, roomsWithPlayers: report.roomsWithPlayers, failure: report.failure?.split('\n')[0], report: path.join(OUT, 'report.json') })); });
