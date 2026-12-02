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
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const residents = require('../data/base-residents.json').residents.filter(row => row.personalQuestId !== 'resident_veniamin_final_price');
const RESOURCES = residents.reduce((result, row) => {
  const { itemId, qty } = row.questRequirement;
  assert.notEqual(itemId, 'silver'); assert(Number.isInteger(qty) && qty > 0);
  result[itemId] = (result[itemId] || 0) + qty; return result;
}, {});
const INITIAL_MARKS = 37;
const SPECIAL = { str: 8, per: 6, end: 8, cha: 3, int: 3, agi: 8, luck: 4 };
const onboarding = require('../data/kromka/onboarding.json');
const ROOT = path.resolve(__dirname, '..');
const OUTPUT = path.resolve(process.env.RESIDENT_SAME_ACCOUNT_RESOURCES_EVIDENCE || path.join(ROOT,
  'unity-client/Logs/CisternPrewarm/resident-same-account-resources-network.json'));
const file = name => path.join(h.DATA_DIR, name);
const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
const copy = value => JSON.parse(JSON.stringify(value));
const hash = name => crypto.createHash('sha256').update(fs.readFileSync(name)).digest('hex');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const accounts = {};
const SOURCES = ['server.js', 'src/server/base-residents.js', 'src/server/personal-bases.js',
  'src/server/account-sin.js', 'data/base-residents.json', 'data/kromka/base-building.json',
  'tools/check-combat-runtime.js', 'tools/check-resident-same-account-resources-network.js',
  'src/server/kromka-tiers.js', 'data/kromka/items.json', 'data/kromka/tiers.json'];
const hashes = () => Object.fromEntries(SOURCES.map(name => [name, hash(path.join(ROOT, name))]));
let running = false, run = null, ownerId = '';
const report = { schema: 'kromka.residentSameAccountResourcesNetwork.v1', status: 'PREPARING',
  startedAt: new Date().toISOString(), node: process.version, executable: process.execPath,
  dataDir: h.DATA_DIR, serverRuns: [], events: [], boundaries: [
    'Remaining eleven canonical resident quests, sequential character switches; no simultaneous same-account sessions.',
    'Initial base rights, prior onboarding, wallet and B resource endowment are declared offline fixtures on truly created characters.',
    'No Unity/WebGL input, physical route, resource acquisition, assignment bonus or performance acceptance; prior Veniamin coverage is not rerun.'
  ] };
const write = () => { fs.mkdirSync(path.dirname(OUTPUT), { recursive: true }); fs.writeFileSync(OUTPUT, JSON.stringify(report, null, 2) + '\n'); };
const event = (kind, details = {}) => { report.events.push({ kind, at: new Date().toISOString(), ...details }); write(); };
const ok = (value, label) => { assert.equal(value.ok, true, `${label}: ${JSON.stringify(value)}`); return value; };
const ack = (account, name, data = {}) => h.socketAck(account.socket, name, data, 8000);
const action = (account, data) => ack(account, 'personalBaseAction', data);
const quest = (account, resident, verb, requestId) => action(account, { action: 'resident', residentAction: verb,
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
      special: SPECIAL }, users, saves);
    const state = saves.characters[ownerId][account.characterId].state;
    state.inventory = account === accounts.b ? { ...RESOURCES } : {}; state.equipment = { weapon: 'fists' }; state.itemRuntime = {};
    state.player.itemConditions = {}; state.talentRanks = {}; state.skillRanks = {};
    state.artifactSlots = []; state.artifactRecords = []; state.foodBuff = null; state.artifactRuntime = {};
    state.radiation = 0; state.lastServerDamageAt = 0; state.lastCombatActionAt = 0;
    state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
    state.kromkaOnboarding = { phase: 'complete', tutorialCompleted: true, missionCompleted: true,
      completedTutorialSteps: onboarding.tutorial.steps.map(row => row.id),
      completedMissionSteps: onboarding.firstMission.steps.map(row => row.id) };
  }
  users.users[accounts.a.login].kromkaTutorialCompletedAt = Date.now();
  saves.accounts ||= {}; saves.accounts[ownerId] = { marks: INITIAL_MARKS, sin: 0, premiumUntil: 0 };
  const opening = createPersonalBase(ownerId);
  opening.rights = { granted: true, outcomeId: 'official', questId: 'personal_aktov_air_rights', grantedAt: Date.now() };
  assert.deepEqual(opening.residentStates, {});
  saves.personalBases = { ...(saves.personalBases || {}), [ownerId]: opening };
  // Declared disposable initial economy, before first economic observation of this fixture.
  delete saves.monetaryLedger; delete saves.itemCustodyOpening; delete saves.economyObservation;
  fs.writeFileSync(file('users.json'), JSON.stringify(users)); fs.writeFileSync(file('saves.json'), JSON.stringify(saves));
  report.fixture = { ownerId, characters: [accounts.a.characterId, accounts.b.characterId],
    marks: INITIAL_MARKS, resourcesOnB: RESOURCES, residentStates: {}, rights: opening.rights,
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
async function duplicates(account, resident, expected) {
  for (const verb of ['startQuest', 'completeQuest']) {
    for (const requestId of [`same-account-${resident.id}-${verb}`,
      `fresh-${account.role}-${resident.id}-${verb}`]) {
      const refused = await quest(account, resident, verb, requestId);
      assert.equal(refused.ok, false, `${account.role} ${verb} unexpectedly succeeded`);
      assert.equal(refused.error, verb === 'startQuest' ? 'Личное дело уже начато или недоступно.'
        : 'Сначала откройте незавершённое личное дело.');
      assert.deepEqual(await snapshot(account), expected, 'Duplicate altered durable progress or economy');
      event('duplicateDenied', { role: account.role, residentId: resident.id, verb, requestId });
    }
  }
}
async function main() {
  assert.equal(process.versions.node.split('.')[0], '22'); assert.equal(Number(process.env.COMBAT_RUNTIME_PORT || 0), 0);
  assert.equal(residents.length, 11);
  assert.equal(new Set(residents.map(row => row.personalQuestId)).size, 11);
  assert.deepEqual(RESOURCES, { electronics: 20, wood: 20, chemicals: 11, medicine: 5, metalBar: 21 });
  const items = new Map(readTieredCatalogs(path.join(ROOT, 'data')).itemCatalog.items.map(row => [row.id, row]));
  const weight = Object.entries(RESOURCES).reduce((sum, [id, qty]) => {
    assert(items.has(id)); assert(qty <= items.get(id).stackLimit);
    return sum + Number(items.get(id).weight || 0) * qty;
  }, 0);
  assert.equal(Number(weight.toFixed(3)), 76.3); assert(weight < 30 + SPECIAL.str * 8);
  report.canonicalResources = RESOURCES; report.quests = [];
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
  for (const resident of residents) {
    ok(await quest(accounts.a, resident, 'recruit', `same-account-${resident.id}-recruit`), 'A recruit');
    ok(await quest(accounts.a, resident, 'startQuest', `same-account-${resident.id}-startQuest`), 'A start');
  }
  const started = await snapshot(accounts.a);
  for (const resident of residents) {
    const state = started.residents[resident.id];
    assert.equal(state.loyalty, 50); assert.equal(state.personalQuestStarted, true);
    assert.equal(state.personalQuestCompleted, false);
  }
  assert.deepEqual(started.characters[accounts.a.characterId].inventory, {});
  assert.deepEqual(started.characters[accounts.b.characterId].inventory, RESOURCES);
  assert.equal(started.marks, INITIAL_MARKS);
  await enter(accounts.b);
  assert.deepEqual(await snapshot(accounts.b), started, 'Alternate character lost account-owned progress');
  assert.deepEqual((await self(accounts.b)).special, SPECIAL);
  for (const resident of residents) {
    const before = await snapshot(accounts.b), requestedAt = Date.now();
    const result = ok(await quest(accounts.b, resident, 'completeQuest', `same-account-${resident.id}-completeQuest`), 'B completes A progress');
    assert.equal(result.self.characterId, accounts.b.characterId);
    const after = await snapshot(accounts.b), done = after.residents[resident.id];
    const { itemId, qty } = resident.questRequirement;
    assert.equal(done.personalQuestCompleted, true); assert.equal(done.loyalty, 75);
    assert(done.personalQuestCompletedAt >= requestedAt && done.personalQuestCompletedAt <= Date.now());
    assert.equal(after.marks, before.marks, 'Resource quest changed shared wallet');
    const expectedCharacters = copy(before.characters), inventory = expectedCharacters[accounts.b.characterId].inventory;
    assert(inventory[itemId] >= qty); inventory[itemId] -= qty;
    if (!inventory[itemId]) delete inventory[itemId];
    assert.deepEqual(after.characters, expectedCharacters, 'Unexpected character resource/quest/XP effect');
    assert.equal(quantity(result.self, itemId), inventory[itemId] || 0);
    assert.deepEqual(after.baseInventory, before.baseInventory);
    const expectedResidents = copy(before.residents);
    expectedResidents[resident.id] = { ...expectedResidents[resident.id], personalQuestCompleted: true,
      personalQuestCompletedAt: done.personalQuestCompletedAt, loyalty: 75 };
    assert.deepEqual(after.residents, expectedResidents, 'Completion changed another resident or pre-existing fields');
    await duplicates(accounts.b, resident, after);
    report.quests.push({ residentId: resident.id, questId: resident.personalQuestId, cost: resident.questRequirement,
      startedBy: accounts.a.characterId, completedBy: accounts.b.characterId, completedAt: done.personalQuestCompletedAt,
      loyaltyBefore: 50, loyaltyAfter: 75, exactResourceDebitOnB: true, ownerAUnchanged: true,
      marksBefore: before.marks, marksAfter: after.marks, status: 'PASS' });
    write(); console.log(`SAME ACCOUNT ${report.quests.length}/11 PASS ${resident.personalQuestId}`);
  }
  const completed = await snapshot(accounts.b);
  assert.deepEqual(completed.characters[accounts.b.characterId].inventory, {});
  await stop(); await start('real-process-restart-after-completion');
  for (const account of [accounts.a, accounts.b]) {
    await enter(account); assert.deepEqual(await snapshot(account), completed, 'Restart/switch changed shared completion or economy');
    for (const resident of residents) await duplicates(account, resident, completed);
  }
  assert.deepEqual(hashes(), report.sourceSHA256, 'Sources changed during the verification');
  await stop(); report.status = 'PASS'; report.finishedAt = new Date().toISOString();
  report.summary = { actualHealthReadyServers: 3, actualCharactersSameAccount: 2, canonicalQuestCompletions: 11,
    duplicateDenials: 132, restartCheckedBothCharacters: true, sourceHashesUnchanged: true };
  write(); console.log('Same-account remaining eleven resident quests PASS: real two-character creation, A start/B completion, exact B resource costs, wallet unchanged, loyalty once, process restart and 132 same/fresh request denials.');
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
