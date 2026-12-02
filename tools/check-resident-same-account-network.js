#!/usr/bin/env node
'use strict';
// Account-owned resident progress crosses a real character switch and process restart.
// Only initial rights/onboarding/wallet are fixtures; no resident state is seeded.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./check-combat-runtime');
const { createPersonalBase } = require('../src/server/personal-bases');
const quantity = require('./lib/authoritative-quantity');
const resident = require('../data/base-residents.json').residents.find(row => row.personalQuestId === 'resident_veniamin_final_price');
const onboarding = require('../data/kromka/onboarding.json');
const ROOT = path.resolve(__dirname, '..');
const OUTPUT = path.resolve(process.env.RESIDENT_SAME_ACCOUNT_EVIDENCE || path.join(ROOT,
  'unity-client/Logs/CisternPrewarm/resident-same-account-network.json'));
const file = name => path.join(h.DATA_DIR, name);
const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
const copy = value => JSON.parse(JSON.stringify(value));
const hash = name => crypto.createHash('sha256').update(fs.readFileSync(name)).digest('hex');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const accounts = {};
const SOURCES = ['server.js', 'src/server/base-residents.js', 'src/server/personal-bases.js',
  'src/server/account-sin.js', 'data/base-residents.json', 'data/kromka/base-building.json',
  'tools/check-combat-runtime.js', 'tools/check-resident-same-account-network.js'];
const hashes = () => Object.fromEntries(SOURCES.map(name => [name, hash(path.join(ROOT, name))]));
let running = false, run = null, ownerId = '';
const report = { schema: 'kromka.residentSameAccountNetwork.v1', status: 'PREPARING',
  startedAt: new Date().toISOString(), node: process.version, executable: process.execPath,
  dataDir: h.DATA_DIR, serverRuns: [], events: [], boundaries: [
    'Single canonical resident quest, sequential character switches; no simultaneous same-account sessions.',
    'Initial base rights, prior onboarding and wallet are declared offline fixtures on truly created characters.',
    'No Unity/WebGL input, physical route, full resident catalogue or performance acceptance.'
  ] };
const write = () => { fs.mkdirSync(path.dirname(OUTPUT), { recursive: true }); fs.writeFileSync(OUTPUT, JSON.stringify(report, null, 2) + '\n'); };
const event = (kind, details = {}) => { report.events.push({ kind, at: new Date().toISOString(), ...details }); write(); };
const ok = (value, label) => { assert.equal(value.ok, true, `${label}: ${JSON.stringify(value)}`); return value; };
const ack = (account, name, data = {}) => h.socketAck(account.socket, name, data, 8000);
const action = (account, data) => ack(account, 'personalBaseAction', data);
const quest = (account, verb, requestId) => action(account, { action: 'resident', residentAction: verb,
  residentId: resident.id, requestId });
const self = async account => ok(await ack(account, 'state', { profileOnly: true }), 'authoritative self').self;
const base = async account => ok(await ack(account, 'requestPersonalBaseState'), 'base state').state;
async function start(label) {
  assert(!running); running = true;
  run = { label, startedAt: new Date().toISOString() }; report.serverRuns.push(run); write();
  ok(await h.startServer(), 'health'); run.baseUrl = h.baseUrl(); run.healthVerified = true;
  run.readyAt = new Date().toISOString(); write();
}
async function disconnect() { Object.values(accounts).forEach(h.closeSocket); await delay(250); }
async function stop() {
  await disconnect(); if (!running) return;
  await h.stopServer(); running = false; run.stoppedAt = new Date().toISOString();
  const log = OUTPUT.replace(/\.json$/i, '') + `-server-${report.serverRuns.length}.log`;
  fs.writeFileSync(log, h.serverLogs()); run.log = log; run.logSHA256 = hash(log); write();
}
async function join(account) {
  await disconnect(); await h.connectAndJoin(account);
  assert.equal(account.join.self.characterId, account.characterId);
  event('joined', { role: account.role, characterId: account.characterId, roomId: account.join.roomId });
}
async function enter(account) {
  await join(account);
  if (account.join.self.locationId !== 'personalBase') ok(await action(account, { action: 'enter' }), 'base enter');
  const state = await base(account), player = await self(account);
  assert.equal(state.isOwner, true); assert.equal(state.ownerAccountId, ownerId);
  assert.equal(player.roomId, `personalBase#${ownerId}`);
}
function seed() {
  assert(!running); const users = read('users.json'), saves = read('saves.json');
  ownerId = users.users[accounts.a.login].id;
  assert.equal(users.users[accounts.b.login].id, ownerId);
  assert.notEqual(accounts.a.characterId, accounts.b.characterId);
  for (const account of Object.values(accounts)) {
    assert(saves.characters[ownerId][account.characterId], 'Character must be created by real admission first');
    h.seedCharacterState(account, { locationId: 'settlement', spawnX: 0, spawnZ: -22, level: 1,
      special: { str: 5, per: 6, end: 6, cha: 5, int: 6, agi: 7, luck: 5 } }, users, saves);
    const state = saves.characters[ownerId][account.characterId].state;
    state.inventory = {}; state.equipment = { weapon: 'fists' }; state.itemRuntime = {};
    state.player.itemConditions = {}; state.talentRanks = {}; state.skillRanks = {};
    state.artifactSlots = []; state.artifactRecords = []; state.foodBuff = null; state.artifactRuntime = {};
    state.radiation = 0; state.lastServerDamageAt = 0; state.lastCombatActionAt = 0;
    state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
    state.kromkaOnboarding = { phase: 'complete', tutorialCompleted: true, missionCompleted: true,
      completedTutorialSteps: onboarding.tutorial.steps.map(row => row.id),
      completedMissionSteps: onboarding.firstMission.steps.map(row => row.id) };
  }
  users.users[accounts.a.login].kromkaTutorialCompletedAt = Date.now();
  saves.accounts ||= {}; saves.accounts[ownerId] = { marks: resident.questRequirement.qty, sin: 0, premiumUntil: 0 };
  const opening = createPersonalBase(ownerId);
  opening.rights = { granted: true, outcomeId: 'official', questId: 'personal_aktov_air_rights', grantedAt: Date.now() };
  assert.deepEqual(opening.residentStates, {});
  saves.personalBases = { ...(saves.personalBases || {}), [ownerId]: opening };
  // Declared disposable initial economy, before first economic observation of this fixture.
  delete saves.monetaryLedger; delete saves.itemCustodyOpening; delete saves.economyObservation;
  fs.writeFileSync(file('users.json'), JSON.stringify(users)); fs.writeFileSync(file('saves.json'), JSON.stringify(saves));
  report.fixture = { ownerId, characters: [accounts.a.characterId, accounts.b.characterId],
    marks: resident.questRequirement.qty, residentStates: {}, rights: opening.rights,
    noResidentProgressSeeded: true, actualCharacterCreation: true };
  write();
}
async function snapshot(account) {
  const state = await base(account), player = await self(account), saves = read('saves.json');
  assert.deepEqual(state.residentPopulation.states, saves.personalBases[ownerId].residentStates);
  assert.equal(quantity(player, 'silver'), saves.accounts[ownerId].marks);
  const characters = Object.fromEntries(Object.values(accounts).map(({ characterId }) => {
    const saved = saves.characters[ownerId][characterId].state;
    return [characterId, { story: saved.kromkaQuestState, rewards: saves.rewardSettlements?.[characterId] || {},
      inventory: Object.fromEntries(Object.entries(saved.inventory || {}).filter(([id, count]) => id !== 'fists' && count > 0)),
      level: saved.player.level, xp: saved.player.xp }];
  }));
  return { residents: copy(state.residentPopulation.states), baseInventory: copy(state.inventory),
    marks: quantity(player, 'silver'), characters };
}
async function duplicates(account, expected) {
  for (const verb of ['startQuest', 'completeQuest']) {
    for (const requestId of [verb === 'startQuest' ? 'same-account-start' : 'same-account-complete',
      `fresh-${account.role}-${verb}`]) {
      const refused = await quest(account, verb, requestId);
      assert.equal(refused.ok, false, `${account.role} ${verb} unexpectedly succeeded`);
      assert.equal(refused.error, verb === 'startQuest' ? 'Личное дело уже начато или недоступно.'
        : 'Сначала откройте незавершённое личное дело.');
      assert.deepEqual(await snapshot(account), expected, 'Duplicate altered durable progress or economy');
      event('duplicateDenied', { role: account.role, verb, requestId });
    }
  }
}
async function main() {
  assert.equal(process.versions.node.split('.')[0], '22'); assert.equal(Number(process.env.COMBAT_RUNTIME_PORT || 0), 0);
  assert.equal(resident.questRequirement.itemId, 'silver'); assert(resident.questRequirement.qty > 0);
  report.sourceSHA256 = hashes(); write();
  await start('real-account-and-two-character-admissions');
  const suffix = Date.now().toString(36);
  accounts.a = await h.registerAccount('samebase', suffix); accounts.a.name = 'Первый';
  await join(accounts.a);
  accounts.b = { ...accounts.a, socket: null, join: null, role: 'samebase-alt', characterId: `c_samebase_alt_${suffix}`, name: 'Второй' };
  await join(accounts.b);
  const listed = await h.request('/api/characters', { headers: { Authorization: `Bearer ${accounts.a.token}`,
    'X-Device-Id': accounts.a.deviceId, 'X-Client-Instance-Id': accounts.a.clientInstanceId } });
  assert.equal(listed.statusCode, 200);
  assert.deepEqual(JSON.parse(listed.body).characters.map(row => row.id).sort(), [accounts.a.characterId, accounts.b.characterId].sort());
  event('realCharactersListed', { ids: JSON.parse(listed.body).characters.map(row => row.id) });
  await stop(); seed(); await start('account-shared-resident-progress');
  await enter(accounts.a);
  ok(await quest(accounts.a, 'recruit', 'same-account-recruit'), 'A recruit');
  ok(await quest(accounts.a, 'startQuest', 'same-account-start'), 'A start');
  const started = await snapshot(accounts.a);
  assert.equal(started.residents[resident.id].loyalty, 50);
  assert.equal(started.residents[resident.id].personalQuestStarted, true);
  assert.equal(started.residents[resident.id].personalQuestCompleted, false);
  await enter(accounts.b);
  assert.deepEqual(await snapshot(accounts.b), started, 'Alternate character lost account-owned progress');
  const result = ok(await quest(accounts.b, 'completeQuest', 'same-account-complete'), 'B completes A progress');
  assert.equal(result.self.characterId, accounts.b.characterId);
  const completed = await snapshot(accounts.b), done = completed.residents[resident.id];
  assert.equal(done.personalQuestCompleted, true); assert.equal(done.loyalty, 75); assert(done.personalQuestCompletedAt > 0);
  assert.equal(completed.marks, started.marks - resident.questRequirement.qty);
  assert.deepEqual(completed.characters, started.characters, 'Resident completion altered character quests/items/XP');
  assert.deepEqual(completed.baseInventory, started.baseInventory);
  report.completion = { residentId: resident.id, questId: resident.personalQuestId, startedBy: accounts.a.characterId,
    completedBy: accounts.b.characterId, cost: resident.questRequirement, loyalty: done.loyalty,
    completedAt: done.personalQuestCompletedAt, marksBefore: started.marks, marksAfter: completed.marks };
  await duplicates(accounts.b, completed);
  await stop(); await start('real-process-restart-after-completion');
  for (const account of [accounts.a, accounts.b]) {
    await enter(account); assert.deepEqual(await snapshot(account), completed, 'Restart/switch changed shared completion or economy');
    await duplicates(account, completed);
  }
  assert.deepEqual(hashes(), report.sourceSHA256, 'Sources changed during the verification');
  await stop(); report.status = 'PASS'; report.finishedAt = new Date().toISOString();
  report.summary = { actualHealthReadyServers: 3, actualCharactersSameAccount: 2, canonicalQuestCompletions: 1,
    duplicateDenials: 12, restartCheckedBothCharacters: true, sourceHashesUnchanged: true };
  write(); console.log('Same-account resident quest PASS: real two-character creation, A start/B completion, exact account cost, loyalty once, process restart and 12 same/fresh request denials.');
}
main().catch(async error => {
  report.status = 'FAIL'; report.error = error.stack; console.error(error.stack); process.exitCode = 1;
  try { await stop(); const source = path.resolve(h.DATA_DIR), temp = path.resolve(os.tmpdir());
    assert(source.startsWith(temp + path.sep) && path.basename(source).startsWith('realm-of-ashes-combat-runtime-'));
    const backup = fs.mkdtempSync(path.join(temp, 'roa-resident-same-account-failure-'));
    fs.cpSync(source, backup, { recursive: true }); report.failureFixture = backup;
  } catch (cleanupError) { report.cleanupError = cleanupError.stack; }
  report.finishedAt = new Date().toISOString(); write();
}).finally(() => { h.cleanupSync(); report.tempDataRemoved = !fs.existsSync(h.DATA_DIR); write(); });
