#!/usr/bin/env node
'use strict';

const childProcess = require('child_process');
const fs = require('fs');
const http = require('http');
const os = require('os');
const path = require('path');
const crypto = require('crypto');

const ROOT = path.resolve(__dirname, '..');
const SERVER = path.join(ROOT, 'server.js');
const JOURNEY = path.join(__dirname, 'check-kromka-live-journey.js');
const TMP_ROOT = path.resolve(process.env.KROMKA_QA_TMPDIR || os.tmpdir());
const TMP_PREFIX = 'realm-of-ashes-kromka-journey-';
const resumeFile = process.env.KROMKA_QA_RESUME_EVIDENCE;
const previousEvidence = resumeFile ? JSON.parse(fs.readFileSync(path.resolve(resumeFile), 'utf8')) : null;
const DATA_DIR = previousEvidence ? path.resolve(previousEvidence.dataDir) : fs.mkdtempSync(path.join(TMP_ROOT, TMP_PREFIX));
if (!DATA_DIR.startsWith(TMP_ROOT + path.sep) || !path.basename(DATA_DIR).startsWith(TMP_PREFIX))
  throw new Error('Story acceptance can only use its isolated temporary DATA_DIR.');
const sessionFile = path.join(DATA_DIR, 'story-acceptance-session.json');
const session = previousEvidence ? JSON.parse(fs.readFileSync(sessionFile, 'utf8')) : { suffix: `${process.pid}_${Date.now().toString(36)}` };
const { suffix } = session;
const login = `quest_qa_${suffix}`;
const password = `Quest-pass-${suffix}!`;
const deviceId = `quest_device_${suffix}`;
let port = 0;
let server = null;
let serverLog = '';
let cleaned = false;
const requestedScope = String(process.env.KROMKA_QA_SCOPE || 'all');
const witnessJourney = ['aktov_funding', 'aktov_payment'].includes(requestedScope);
const storyAcceptance = ['story_acceptance', 'quest_unlock_acceptance'].includes(requestedScope);
const unlockOverflow = requestedScope === 'quest_unlock_acceptance' && process.env.KROMKA_QA_UNLOCK_OVERFLOW === '1';
const evidenceFile = process.env.KROMKA_QA_EVIDENCE ? path.resolve(process.env.KROMKA_QA_EVIDENCE) : '';
const evidence = { schema: 'roa.storyQuestNetworkAcceptance.v1', runtime: process.version,
  startedAt: new Date().toISOString(), scope: requestedScope, dataDir: DATA_DIR, restarts: [], quests: [], events: [],
  ...(previousEvidence || {}), status: 'RUNNING', resumedAt: previousEvidence ? new Date().toISOString() : undefined };
if (previousEvidence?.error) {
  evidence.priorFailures = [...(previousEvidence.priorFailures || []), { report: path.resolve(resumeFile),
    status: previousEvidence.status, error: previousEvidence.error }];
  delete evidence.error;
}
fs.writeFileSync(sessionFile, JSON.stringify(session));
function saveEvidence() {
  if (!evidenceFile) return;
  fs.mkdirSync(path.dirname(evidenceFile), { recursive: true });
  fs.writeFileSync(evidenceFile, JSON.stringify(evidence, null, 2) + '\n');
}
function sourceHashes() {
  const files = new Set(['server.js', 'src/server/reward-market.js', 'src/server/premium-rewards.js',
    'src/server/kromka-quests.js', 'data/kromka/quests.json', 'data/kromka/npcs.json', 'data/kromka/items.json',
    'data/kromka/economy.json', 'data/kromka/tiers.json', 'data/kromka/onboarding.json', 'data/anomalies.json',
    'data/kromka/locations.json', 'data/kromka/zone-graph.json', 'tools/check-kromka-live-journey.js',
    'tools/check-kromka-live-journey-local.js', 'tools/lib/kromka-story-acceptance.js']);
  const catalog = require('../data/kromka/quests.json'), locations = new Set();
  for (const npc of require('../data/kromka/npcs.json').npcs) locations.add(npc.homeLocationId);
  for (const quest of ['campaign', 'factionQuests', 'mechanicQuests', 'personalQuests'].flatMap(key => catalog[key]))
    for (const id of quest.objectives) {
      const binding = catalog.objectiveBindings[id];
      for (const location of [binding.locationId, ...(binding.locationIds || [])].filter(Boolean)) locations.add(location);
    }
  locations.add('solarArray');
  for (const location of locations) {
    const file = `data/locations/${location}.json`; files.add(file);
    const definition = JSON.parse(fs.readFileSync(path.join(ROOT, file)));
    if (definition.site?.zone) files.add(`data/zones/authored/${definition.site.zone}.json`);
  }
  return Object.fromEntries([...files].sort().map(file =>
      [file, crypto.createHash('sha256').update(fs.readFileSync(path.join(ROOT, file))).digest('hex')]));
}

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

function cleanup() {
  if (cleaned) return;
  cleaned = true;
  if (server && server.exitCode === null) {
    try { server.kill('SIGTERM'); } catch (_) {}
  }
  // A failed real journey keeps only its disposable fixture so a corrected
  // harness can continue the server-produced progress without forging events.
  if (storyAcceptance && evidence.status === 'FAIL') return;
  for (const target of [DATA_DIR, ...(evidence.terminalSnapshots || []).map(row => row.dataDir)]) {
    const resolved = path.resolve(target);
    if (resolved.startsWith(`${TMP_ROOT}${path.sep}`)
        && path.basename(resolved).startsWith(TMP_PREFIX)) {
      try { fs.rmSync(resolved, { recursive: true, force: true }); } catch (_) {}
    }
  }
}

process.once('exit', cleanup);
process.once('SIGINT', () => { cleanup(); process.exit(130); });
process.once('SIGTERM', () => { cleanup(); process.exit(143); });

function request(pathname, options = {}) {
  return new Promise((resolve, reject) => {
    const body = options.json === undefined ? '' : JSON.stringify(options.json);
    const headers = { ...(options.headers || {}) };
    if (body) {
      headers['Content-Type'] = 'application/json';
      headers['Content-Length'] = Buffer.byteLength(body);
    }
    const req = http.request({
      hostname: '127.0.0.1', port, path: pathname,
      method: options.method || 'GET', headers, timeout: options.timeoutMs || 2000
    }, response => {
      let responseBody = '';
      response.setEncoding('utf8');
      response.on('data', chunk => { responseBody += chunk; });
      response.on('end', () => resolve({ status: response.statusCode, body: responseBody }));
    });
    req.once('timeout', () => req.destroy(new Error(`HTTP timeout: ${pathname}`)));
    req.once('error', reject);
    if (body) req.write(body);
    req.end();
  });
}

async function waitForServer() {
  const deadline = Date.now() + (witnessJourney ? 120000 : 30000);
  while (Date.now() < deadline) {
    if (server.exitCode !== null) throw new Error(`Server stopped during startup.\n${serverLog.slice(-5000)}`);
    if (!port) {
      const match = serverLog.match(/server listening on :(\d+)/);
      if (match) port = Number(match[1]);
    }
    if (port) {
      try {
        const health = await request('/health', { timeoutMs: 700 });
        if (health.status === 200 && JSON.parse(health.body).ok) return;
      } catch (_) {}
    }
    await delay(120);
  }
  throw new Error(`Local quest server did not become ready.\n${serverLog.slice(-5000)}`);
}

async function stopServer() {
  if (!server || server.exitCode !== null) return;
  server.kill('SIGTERM');
  await Promise.race([
    new Promise(resolve => server.once('exit', resolve)),
    delay(2500)
  ]);
  if (server.exitCode === null) server.kill('SIGKILL');
}

function snapshot(questId) {
  const users = JSON.parse(fs.readFileSync(path.join(DATA_DIR, 'users.json')));
  const saves = JSON.parse(fs.readFileSync(path.join(DATA_DIR, 'saves.json')));
  const userId = users.users[login].id, id = `quest_character_${suffix}`;
  const eventId = crypto.createHash('sha256').update(`${id}:kromkaQuest:${questId}:1`).digest('hex');
  return { state: saves.characters[userId][id].state, account: saves.accounts?.[userId],
    settlements: saves.rewardSettlements?.[id] || {}, receipt: saves.blackMarket?.receipts?.[eventId],
    fundingRemainder: saves.blackMarket?.fundingRemainder || 0,
    shelfItems: Object.values(saves.markets?.books || {}).flatMap(book => book.shelves?.[id]?.items || []),
    shelvesByHub: Object.fromEntries(Object.entries(saves.markets?.books || {})
      .map(([hub, book]) => [hub, book.shelves?.[id]?.items || []])),
    unlockStock: Object.fromEntries(['artifactDetectorMk1', 'artifactContainer'].map(itemId => [itemId,
      (saves.blackMarket?.stock?.[itemId] || []).reduce((sum, row) => sum + Number(row.qty || 0), 0)])),
    personalBase: saves.personalBases?.[userId] || saves.kromkaPersonalBases?.[userId] };
}

function snapshotFixture(questId) {
  const walk = directory => fs.readdirSync(directory, { withFileTypes: true }).flatMap(row => row.isDirectory()
    ? walk(path.join(directory, row.name)) : [path.join(directory, row.name)]);
  const hash = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
  for (let attempt = 0; attempt < 3; attempt++) {
    const files = walk(DATA_DIR), hashes = Object.fromEntries(files.map(file => [path.relative(DATA_DIR, file), hash(file)]));
    const branch = fs.mkdtempSync(path.join(TMP_ROOT, TMP_PREFIX + 'checkpoint-'));
    for (const file of files) {
      const target = path.join(branch, path.relative(DATA_DIR, file));
      fs.mkdirSync(path.dirname(target), { recursive: true }); fs.copyFileSync(file, target);
    }
    const consistent = files.every(file => hash(file) === hashes[path.relative(DATA_DIR, file)]
      && hash(path.join(branch, path.relative(DATA_DIR, file))) === hashes[path.relative(DATA_DIR, file)]);
    const entry = { questId, dataDir: branch, consistent, sourceSHA256: hashes, at: new Date().toISOString() };
    evidence.terminalSnapshots ||= []; evidence.terminalSnapshots.push(entry); saveEvidence();
    if (consistent) return entry;
  }
  throw new Error(`${questId}: the isolated fixture kept changing during its pre-resolution snapshot`);
}

function runJourney(scope = requestedScope) {
  return new Promise((resolve, reject) => {
    const child = childProcess.spawn(process.execPath, [JOURNEY], {
      cwd: ROOT,
      env: {
        ...process.env,
        KROMKA_QA_SCOPE: scope,
        KROMKA_QA_PORT: String(port),
        KROMKA_QA_LOGIN: login,
        KROMKA_QA_PASSWORD: password,
        KROMKA_QA_DEVICE: deviceId,
        KROMKA_QA_CLIENT: `quest_client_${suffix}`,
        KROMKA_QA_CHARACTER: `quest_character_${suffix}`,
        KROMKA_QA_NAME: 'Путник'
      },
      stdio: ['ignore', 'pipe', 'pipe', 'ipc']
    });
    child.stdout.on('data', chunk => process.stdout.write(chunk));
    child.stderr.on('data', chunk => process.stderr.write(chunk));
    child.on('message', async message => {
      const reply = result => child.connected && child.send({ id: message.id, result });
      try {
        if (message.operation === 'snapshot') return reply(snapshot(message.questId));
        if (message.operation === 'snapshotFixture') return reply(snapshotFixture(message.questId));
        if (message.operation === 'resumeEvidence') return reply({ quests: evidence.quests, events: evidence.events, restarts: evidence.restarts });
        if (message.operation === 'restart') {
          await stopServer(); await startServer();
          evidence.restarts.push({ label: message.label, at: new Date().toISOString(), port }); saveEvidence();
          return reply({ port });
        }
        if (message.operation === 'evidence') {
          if (message.quest) evidence.quests.push(message.quest);
          if (message.event) evidence.events.push(message.event);
          if (message.summary) Object.assign(evidence, message.summary);
          saveEvidence(); return reply({ ok: true });
        }
        throw new Error(`Unknown story IPC operation ${message.operation}`);
      } catch (error) { if (child.connected) child.send({ id: message.id, error: error.stack || String(error) }); }
    });
    child.once('error', reject);
    child.once('exit', code => code === 0 ? resolve() : reject(new Error(`Live journey exited with code ${code}.`)));
  });
}

async function startServer() {
  port = 0; serverLog = '';
  const runNumber = (evidence.serverRuns || []).length + 1;
  const rawLog = evidenceFile ? evidenceFile.replace(/\.json$/i, '') + `-server-${runNumber}.log` : '';
  server = childProcess.spawn(process.execPath, [SERVER], {
    cwd: ROOT,
    env: {
      ...process.env,
      // Живая погода меняет скорость и меткость; проверки идут в ясную, если не просят иной.
      KROMKA_WEATHER: process.env.KROMKA_WEATHER || 'clear',
      NODE_ENV: 'test',
      PORT: '0',
      DATA_DIR,
      SESSION_LOCK_MS: '250',
      WASTELAND_SIM_SAVE_INTERVAL_MS: '3000',
      KROMKA_TEST_TRAVEL: witnessJourney ? '0' : '1'
    },
    stdio: ['ignore', 'pipe', 'pipe']
  });
  const run = { pid: server.pid, startedAt: new Date().toISOString(), rawLog };
  evidence.serverRuns ||= []; evidence.serverRuns.push(run);
  const record = (stream, chunk) => {
    serverLog += String(chunk);
    if (rawLog) fs.appendFileSync(rawLog, `[${new Date().toISOString()}] [${stream}] ${String(chunk)}`);
  };
  server.stdout.on('data', chunk => record('stdout', chunk));
  server.stderr.on('data', chunk => record('stderr', chunk));
  server.once('exit', (code, signal) => {
    Object.assign(run, { exitedAt: new Date().toISOString(), code, signal }); saveEvidence();
  });
  await waitForServer();
  run.port = port; run.healthVerified = true; saveEvidence();
}

function seedPriorPrologue() {
  const usersFile = path.join(DATA_DIR, 'users.json'), savesFile = path.join(DATA_DIR, 'saves.json');
  const users = JSON.parse(fs.readFileSync(usersFile)), saves = JSON.parse(fs.readFileSync(savesFile));
  const userId = users.users[login].id, row = saves.characters[userId][`quest_character_${suffix}`], state = row.state;
  const onboarding = require('../data/kromka/onboarding.json');
  state.currentLocationId = 'settlement'; state.serverLocationContext = { locationId: 'settlement' };
  state.lastVisitedSettlementId = 'settlement'; state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
  state.kromkaOnboarding = { phase: 'complete', tutorialCompleted: true, missionCompleted: true,
    completedTutorialSteps: onboarding.tutorial.steps.map(step => step.id),
    completedMissionSteps: onboarding.firstMission.steps.map(step => step.id) };
  state.kromkaQuestState = require('../src/server/kromka-quests').initialQuestState();
  state.kromkaQuestState.completed.campaign_prologue_twelfth = { completedAt: 1, outcomeId: '' };
  state.kromkaQuestState.rewardClaims = ['quest:campaign_prologue_twelfth'];
  users.users[login].kromkaTutorialCompletedAt = 1;
  state.characterProfile.special = { str: 8, per: 6, end: 8, cha: 3, int: 3, agi: 8, luck: 4 };
  let xpNeeded = 100; for (let level = 1; level < 20; level++) xpNeeded = Math.floor(xpNeeded * 1.45);
  Object.assign(state.player, { x: 0, z: -22, hp: 355, maxHp: 355, ap: 9, maxAp: 9, level: 20, xp: 0, xpNeeded, injuries: {} });
  state.inventory = { combatArmorT5: 1, helmetT5: 1, boots: 1, backpack: 1, food: 6, medkit: 6 };
  if (unlockOverflow) Object.assign(state.inventory, { ore: 46, ammo9: 1 });
  state.equipment = { weapon: 'fists', armor: 'combatArmorT5', helmet: 'helmetT5', boots: 'boots', backpack: 'backpack' };
  state.itemRuntime = {}; state.player.itemConditions = Object.fromEntries(Object.keys(state.inventory).map(id => [id, 100]));
  const premiumUntil = process.env.KROMKA_QA_PREMIUM === '1' ? Date.now() + 3600000 : 0;
  saves.accounts ||= {}; saves.accounts[userId] = { ...(saves.accounts[userId] || {}), marks: 500, premiumUntil };
  row.summary = { ...row.summary, level: 20, xp: 0, locationId: 'settlement' };
  fs.writeFileSync(usersFile, JSON.stringify(users)); fs.writeFileSync(savesFile, JSON.stringify(saves));
  evidence.bootstrap = { priorCompletedOnly: ['tutorialCaravanYard', 'campaign_prologue_twelfth'],
    level: 20, special: state.characterProfile.special, inventory: state.inventory, equipment: state.equipment,
    marks: 500, premiumUntil, locationId: 'settlement', position: { x: 0, z: -22 },
    ...(unlockOverflow ? { overflowSeed: { ore: 46, ammo9: 1, expectedWeightKg: 113.225,
      expectedCapacityKg: 114, note: 'Valid canonical cargo below capacity; both guaranteed reward units exceed the remaining 0.775kg.' } } : {}),
    note: 'Disposable canonical bounded loadout; no story35 quest progress seeded. qaTravel bypasses interlocation routes; local approaches use real movement and server proximity/LOS.' };
  evidence.sourceSHA256 = sourceHashes();
  saveEvidence();
}

(async () => {
  evidence.attempts ||= [];
  evidence.attempts.push({ startedAt: new Date().toISOString(), resumed: !!previousEvidence, sourceSHA256: sourceHashes() });
  saveEvidence();
  await startServer();

  const registration = previousEvidence ? { status: 200, body: '{"ok":true}' } : await request('/api/auth/register', {
    method: 'POST',
    json: {
      login, email: `${login}@example.test`, password, deviceId,
      deviceType: 'desktop', controlType: 'keyboard_mouse'
    }
  });
  if (registration.status !== 200 || JSON.parse(registration.body).ok !== true) {
    throw new Error(`Could not register isolated quest character: ${registration.status} ${registration.body}`);
  }

  if (storyAcceptance && !previousEvidence) {
    await runJourney('story_bootstrap'); await stopServer(); seedPriorPrologue(); await startServer();
  }
  await runJourney();
  await stopServer();
  if (witnessJourney) {
    const assert = require('node:assert/strict');
    const saves = JSON.parse(fs.readFileSync(path.join(DATA_DIR, 'saves.json'), 'utf8'));
    const users = JSON.parse(fs.readFileSync(path.join(DATA_DIR, 'users.json'), 'utf8'));
    const owner = users.users[login].id, character = 'quest_character_' + suffix;
    const state = saves.characters[owner][character].state;
    assert.equal(state.kromkaOnboarding.phase, 'complete');
    if (requestedScope === 'aktov_payment') {
      evidence.payment.closed = require('./lib/aktov-witness-journey').checkClosed(saves, owner, state, evidence.payment);
    } else {
      assert(!state.kromkaQuestState.completed.personal_aktov_air_rights);
      assert(!saves.personalBases?.[owner]?.rights?.granted);
    }
    const receipts = ['onboarding:completion', 'kromkaQuest:campaign_prologue_twelfth'].map(key => {
      const claim = saves.rewardSettlements[character][key];
      const eventId = crypto.createHash('sha256').update(character + ':' + key + ':1').digest('hex');
      assert.equal(claim.sequence, 1);
      assert.equal(claim.eventId, eventId);
      const receipt = saves.blackMarket.receipts[eventId];
      assert.equal(receipt.awards.length, 1);
      return { key, eventId, awardMarks: receipt.awards[0].marks };
    });
    const balances = evidence.fundingSteps;
    const marksBefore = balances.at(-2).marks, marksAfter = balances.at(-1).marks;
    assert.equal(balances.at(-1).step, 'keys');
    assert.equal(marksAfter, evidence.payment ? evidence.payment.before.marks : saves.accounts[owner].marks);
    assert.equal(marksAfter - marksBefore, receipts.reduce((n, r) => n + r.awardMarks, 0));
    evidence.funding = { marksBefore, marksAfter, receipts, freshRightsGranted: false };
  }
  evidence.status = 'PASS'; evidence.finishedAt = new Date().toISOString(); saveEvidence();
  console.log('LOCAL CHARACTER JOURNEY PASSED: isolated account, real Socket.IO character and authoritative world actions.');
})().catch(async error => {
  evidence.status = 'FAIL'; evidence.error = error.stack || String(error); saveEvidence();
  console.error(error.stack || error);
  console.error(serverLog.slice(-5000));
  await stopServer();
  process.exitCode = 1;
}).finally(cleanup);
