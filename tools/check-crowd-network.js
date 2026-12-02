#!/usr/bin/env node
'use strict';

// Real sockets, isolated saves and an ephemeral port. Never uses the live server.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const os = require('node:os');
const { fork } = require('node:child_process');
const { performance } = require('node:perf_hooks');
const h = require('./check-combat-runtime');
const count = Number(process.env.CROWD_PLAYERS || 200);
const seconds = Number(process.env.CROWD_SECONDS || 20);
const version = process.env.CROWD_LEGACY === '1' ? 0 : 1;
const snapshotVersion = process.env.CROWD_SNAPSHOT_LEGACY === '1' ? 0 : 1;
const compressionVersion = process.env.CROWD_PLAYER_FRAME_COMPRESSION === '1' ? 1 : 0;
const binaryVersion = process.env.CROWD_PLAYER_FRAME_BINARY === '1' ? 1 : 0;
if (binaryVersion) process.env.PLAYER_FRAME_BINARY = '1';
const locationId = process.env.CROWD_LOCATION || 'combatRuntimeArena';
const accounts = {};
const workers = [];
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const clone = value => JSON.parse(JSON.stringify(value));
const percentile = (rows, p) => [...rows].sort((a, b) => a - b)[Math.min(rows.length - 1, Math.floor(rows.length * p))] || 0;

async function main() {
  await h.bootstrapCharacters(accounts);
  const usersFile = path.join(h.DATA_DIR, 'users.json');
  const savesFile = path.join(h.DATA_DIR, 'saves.json');
  const users = JSON.parse(fs.readFileSync(usersFile));
  const saves = JSON.parse(fs.readFileSync(savesFile));
  const template = accounts.target;
  const templateUser = users.users[template.login];
  const templateSave = saves.characters[templateUser.id][template.characterId];
  for (const key of Object.keys(accounts)) delete accounts[key];
  for (let i = 0; i < count + (process.env.CROWD_SERVE_UNITY ? 1 : 0); i++) {
    const role = `crowd${i}`, login = `crowd_load_${i}`, userId = `u_crowd_${i}`, characterId = `c_crowd_${i}`;
    const token = crypto.randomBytes(32).toString('hex');
    const deviceId = `crowd_device_${i}`, clientInstanceId = `crowd_client_${i}`;
    users.users[login] = { ...clone(templateUser), id: userId, login };
    users.sessions[token] = { userId, login, deviceId, deviceType: 'desktop', controlType: 'keyboard_mouse',
      createdAt: Date.now(), lastSeenAt: Date.now(), activeSocketId: '' };
    const row = clone(templateSave);
    row.id = characterId;
    // Small legal oscillations exercise the actual collision and movement path.
    row.state.player.x = locationId === 'z_06_10' ? 55 + (i % 20) * .1 : (i % 20 - 9.5) * Number(process.env.CROWD_SPACING || .1);
    row.state.player.z = locationId === 'z_06_10' ? 47 + Math.floor(i / 20) * .1 : -22 + (Math.floor(i / 20) - 4.5) * Number(process.env.CROWD_SPACING || .1);
    row.state.locationId = locationId;
    row.state.currentLocationId = locationId;
    delete row.state.serverLocationContext;
    row.state.player.locationId = locationId;
    row.state.locationContext = { locationId, roomId: locationId };
    row.summary = { ...(row.summary || {}), locationId };
    saves.characters[userId] = { [characterId]: row };
    accounts[role] = { role, login, userId, characterId, token, deviceId, clientInstanceId, name: role };
  }
  fs.writeFileSync(usersFile, JSON.stringify(users));
  fs.writeFileSync(savesFile, JSON.stringify(saves));
  const oldNodeOptions = process.env.NODE_OPTIONS;
  if (process.env.CROWD_PROFILE_DIR) {
    const dir = path.resolve(process.env.CROWD_PROFILE_DIR); fs.mkdirSync(dir, { recursive: true });
    const sampler = path.join(dir, 'sampler.cjs');
    const profileDelay = Math.max(0, Number(process.env.CROWD_PROFILE_DELAY_MS || 12000));
    const profileDuration = Math.max(1000, Number(process.env.CROWD_PROFILE_DURATION_MS || 10000));
    fs.writeFileSync(sampler, `const s=new(require('node:inspector').Session)();s.connect();
      setTimeout(()=>s.post('Profiler.enable',()=>s.post('Profiler.start',()=>setTimeout(()=>
        s.post('Profiler.stop',(e,r)=>{if(!e)require('node:fs').writeFileSync(${JSON.stringify(path.join(dir, 'server.cpuprofile'))},JSON.stringify(r.profile));s.disconnect();}),${profileDuration}))),${profileDelay}).unref();`);
    process.env.NODE_OPTIONS = `--require=${sampler}`;
  }
  if (process.env.CROWD_SERVER_PRELOAD)
    process.env.NODE_OPTIONS = `${process.env.NODE_OPTIONS || ''} --require=${path.resolve(process.env.CROWD_SERVER_PRELOAD)}`.trim();
  await h.startServer();
  if (oldNodeOptions === undefined) delete process.env.NODE_OPTIONS; else process.env.NODE_OPTIONS = oldNodeOptions;
  const entries = Object.values(accounts).slice(0, count);
  const connectStarted = performance.now();
  function workerReply(worker, type) {
    return new Promise((resolve, reject) => {
      const timeout = setTimeout(() => { worker.off('message', receive); reject(new Error(`Worker ${type} timeout`)); }, 90000);
      function receive(message) {
        if (message.type !== type && message.type !== 'error') return;
        clearTimeout(timeout); worker.off('message', receive);
        if (message.type === 'error') reject(new Error(message.error)); else resolve(message);
      }
      worker.on('message', receive);
    });
  }
  const joining = [];
  for (let i = 0; i < entries.length; i += 50) {
    const worker = fork(path.join(__dirname, 'lib/crowd-socket-worker.js'), [], { stdio: ['ignore', 'inherit', 'inherit', 'ipc'] });
    workers.push(worker); joining.push(workerReply(worker, 'joined'));
    worker.send({ type: 'init', url: h.baseUrl(), roomId: locationId, version, snapshotVersion, compressionVersion, binaryVersion, toggleMs: Number(process.env.CROWD_TOGGLE_MS || 0), decodeAll: process.env.CROWD_DECODE_ALL === '1', accounts: entries.slice(i, i + 50) });
  }
  await Promise.all(joining);
  console.log(`Joined ${count} actual sockets in ${Math.round(performance.now() - connectStarted)}ms`);
  await delay(2000); // Report steady movement separately from durable join transactions.
  const pingMs = [];
  const before = JSON.parse((await h.request('/health')).body);
  if (process.env.COMBAT_RUNTIME_EXPOSE_GC === '1')
    assert(before.startupWarmup?.ready && before.startupWarmup.manualGcAvailable, 'The production startup warmup/GC did not finish before accepting connections');
  const started = performance.now();
  for (const worker of workers) worker.send({ type: 'start' });
  const healthSamples = [];
  try {
    while (performance.now() - started < seconds * 1000) {
      await delay(500);
      const t = performance.now();
      const health = JSON.parse((await h.request('/health')).body);
      pingMs.push(performance.now() - t); healthSamples.push({ ...health, measuredAt: Date.now(), requestMs: pingMs.at(-1) });
    }
  } finally { for (const worker of workers) worker.send({ type: 'stop' }); }
  const results = await Promise.all(workers.map(worker => workerReply(worker, 'result')));
  const packets = results.reduce((n, row) => n + row.packets, 0);
  const bytesPerClient = results.reduce((n, row) => n + (binaryVersion ? row.eventBytes.playerFrame || 0 : row.bytes), 0) / results.length;
  const ages = results.flatMap(row => row.ages);
  const roundTrips = results.flatMap(row => row.roundTrips);
  const elapsed = (performance.now() - started) / 1000;
  const after = healthSamples.at(-1);
  assert(after.kromka.persistence.serializedCommits > 0
    && after.kromka.persistence.serializedCommits === after.kromka.persistence.commits,
    'Load test did not exercise the production immutable-byte persistence path');
  assert.equal(after.players, count);
  if (binaryVersion) assert(after.realtimeNetwork.playerFrames.binary.frames > 0, 'Binary movement was not actually negotiated');
  assert(results.every(row => row.connected === row.count));
  assert(results.every(row=>row.observedActors>=count-1), 'Each decoded observer must receive the entire crowd, rather than just stay connected');
  if(locationId==='z_06_10') assert(results.every(row=>row.npcActors>0),'The NPC-sector load test ran with no actual server actors');
  const diff = (key, subkey) => after.realtimeNetwork[key][subkey] - before.realtimeNetwork[key][subkey];
  const report = { players: count, locationId, version, snapshotVersion, compressionVersion, binaryVersion, elapsed, toggleMs: Number(process.env.CROWD_TOGGLE_MS || 0), decodedObservers: workers.length,
    decodeAll: process.env.CROWD_DECODE_ALL === '1', sentTicksPerWorker: results.map(row => row.seq),
    observedActorsPerWorker: results.map(row => row.observedActors),
    npcActorsPerWorker: results.map(row=>row.npcActors),
    deliveries: packets, sampledActorUpdates: results.reduce((n,row)=>n+row.sampledRows,0), deliveriesPerSecond: packets / elapsed,
    receivedMovementFramesPerSecondPerClient: packets/count/elapsed,
    receivedActorRowsPerSecondPerObserver: results.reduce((n,row)=>n+row.sampledRows,0)/results.length/elapsed,
    bytesPerSecondPerClient: bytesPerClient / elapsed,
    totalRealtimeBytesPerSecondPerClient: results.reduce((n,row)=>n+row.receivedBytes,0)/results.length/elapsed,
    realtimeBytesByEventPerSecondPerClient: Object.fromEntries([...new Set(results.flatMap(row=>Object.keys(row.eventBytes)))].map(key=>
      [key,results.reduce((n,row)=>n+(row.eventBytes[key]||0),0)/results.length/elapsed])),
    packetAgeMs: { p50: percentile(ages, .5), p95: percentile(ages, .95), max: Math.max(...ages) },
    healthLatencyMs: { p50: percentile(pingMs, .5), p95: percentile(pingMs, .95), max: Math.max(...pingMs) },
    slowHealthSamples: healthSamples.filter(row => row.requestMs > 40),
    slowSocketSamples: results.flatMap(row => row.slowRoundTrips || []),
    socketRoundTripMs: { samples: roundTrips.length, p50: percentile(roundTrips, .5), p95: percentile(roundTrips, .95),
      max: Math.max(...roundTrips), timeouts: results.reduce((n, row) => n + row.pingTimeouts, 0) },
    processed: diff('movementPackets', 'processed'), accepted: diff('movementPackets', 'accepted'),
    movementProposalMs: after.realtimeNetwork.movementProposalMs,
    eventLoopLagMs: after.eventLoopLagMs, wastelandTickMs: after.wastelandTickMs,
    startupWarmup: before.startupWarmup, lastHealth: after };
  if (process.env.CROWD_REPORT) fs.writeFileSync(process.env.CROWD_REPORT, JSON.stringify(report, null, 2));
  if (version === 1) assert(report.processed >= results.reduce((n,row)=>n+row.seq*row.count,0)*.75,
    'Server processed less than 75% of the actual 200-player movement stream');
  if(version===1) assert(report.receivedMovementFramesPerSecondPerClient>=15,
    'Latency improved by withholding motion: observers receive less than 15 movement frames/s');
  console.log(JSON.stringify({ ...report, lastHealth: undefined }, null, 2));
  if (process.env.CROWD_SERVE_UNITY) {
    const work = path.resolve(process.env.CROWD_SERVE_UNITY); fs.mkdirSync(work, { recursive: true });
    const definition=await h.request(`/api/locations/${encodeURIComponent(locationId)}`);
    assert.equal(definition.statusCode,200);
    const fixture = { ...Object.values(accounts)[count], baseUrl: h.baseUrl(), botCount: count,
      locationDefinition:JSON.parse(definition.body).location };
    fs.writeFileSync(path.join(work, 'unity-fixture.json'), JSON.stringify(fixture));
    const stop = path.join(work, 'unity-stop');
    if (fs.existsSync(stop)) fs.unlinkSync(stop);
    for (const worker of workers) worker.send({ type: 'start' });
    console.log('READY isolated 200-player Unity fixture');
    const runs=Number(process.env.CROWD_UNITY_RUNS||1);
    assert(Number.isInteger(runs)&&runs>=1&&runs<=4,'CROWD_UNITY_RUNS must be 1..4');
    for(let run=1;run<=runs;run++) {
      if(fs.existsSync(stop))fs.unlinkSync(stop);
      fs.writeFileSync(path.join(work,`unity-ready-${run}`),String(Date.now()));
      const deadline=Date.now()+600000;
      const samples=[];let previousCpu=os.cpus();
      while(!fs.existsSync(stop)&&Date.now()<deadline) {
        await delay(1000);
        const current=os.cpus();let total=0,idle=0;
        for(let i=0;i<current.length;i++)for(const key of Object.keys(current[i].times)) {
          const delta=current[i].times[key]-previousCpu[i].times[key];total+=delta;if(key==='idle')idle+=delta;
        }
        previousCpu=current;const started=performance.now();
        try {
          const response=await h.request('/health');const health=JSON.parse(response.body);
          samples.push({at:Date.now(),healthMs:performance.now()-started,
            hostBusyPercent:total?100*(1-idle/total):null,hostFreeMB:Math.round(os.freemem()/1048576),
            players:health.players,processLoad:health.processLoad});
        }catch(error){samples.push({at:Date.now(),error:error.message});}
      }
      assert(fs.existsSync(stop),`Unity run ${run} did not finish`);
      fs.writeFileSync(path.join(work,`unity-host-${run}.json`),JSON.stringify(samples,null,2));
      fs.copyFileSync(stop,path.join(work,`unity-result-${run}`));
      console.log(`Unity fixture run ${run}/${runs} finished: ${fs.readFileSync(stop,'utf8')}`);
    }
  }
}

main().catch(error => { console.error(error); console.error(h.serverLogs().slice(-4000)); process.exitCode = 1; })
  .finally(async () => { for (const account of Object.values(accounts)) h.closeSocket(account);
    for (const worker of workers) { if (worker.connected) worker.send({ type: 'close' }); }
    await h.stopServer(); h.cleanupSync(); });
