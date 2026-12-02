#!/usr/bin/env node
'use strict';

// The twelve authored resident quests use the owner base menu. No quest
// completion, loyalty or objective state is supplied by this fixture.
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./check-combat-runtime');
const quantity = require('./lib/authoritative-quantity');
const { createPersonalBase } = require('../src/server/personal-bases');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const residents = require('../data/base-residents.json').residents;
const onboarding = require('../data/kromka/onboarding.json');

const ROOT = path.resolve(__dirname, '..');
const EVIDENCE = path.resolve(process.env.RESIDENT_QA_EVIDENCE
  || path.join(ROOT, 'unity-client/Logs/game-quality-goal/quest-resident-network-node22.json'));
const FIXED_IDS = Object.freeze([
  'resident_avenir_last_generator', 'resident_platon_clean_barrel', 'resident_nina_third_label',
  'resident_zoya_patient_zero', 'resident_daria_warm_memory', 'resident_arkady_dead_air',
  'resident_lida_short_road', 'resident_veniamin_final_price', 'resident_matvey_empty_box',
  'resident_taisa_open_door', 'resident_gena_seed_fund', 'resident_senya_ownerless'
]);
const RESOURCES = Object.freeze({ electronics: 20, wood: 20, chemicals: 11, medicine: 5, metalBar: 21 });
const SPECIAL = Object.freeze({ str: 8, per: 6, end: 8, cha: 3, int: 3, agi: 8, luck: 4 });
const ACK_MS = 8000;
const copy = value => JSON.parse(JSON.stringify(value));
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const file = name => path.join(h.DATA_DIR, name);
const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
const hash = filename => crypto.createHash('sha256').update(fs.readFileSync(filename)).digest('hex');
const accounts = {};
let ownerId = '', serverRunning = false, currentRun = null;
const report = { schema: 'roa.residentQuestNetworkAcceptance.v1', status: 'PREPARING',
  startedAt: new Date().toISOString(), runtime: process.version, nodeExecutable: process.execPath,
  parentPid: process.pid, dataDir: h.DATA_DIR, ackTimeoutMs: ACK_MS,
  fixedQuestIds: FIXED_IDS, events: [], quests: [], restarts: [], serverRuns: [], memorySamples: [] };
const SOURCE_FILES = [
  'server.js', 'src/server/base-residents.js', 'src/server/personal-bases.js',
  'src/server/economic-item-flows.js', 'src/server/kromka-inventory-transactions.js',
  'src/server/item-custody-opening.js', 'src/server/monetary-custody.js',
  'data/base-residents.json', 'data/kromka/base-building.json', 'data/locations/personalBase.json',
  'data/kromka/onboarding.json', 'data/kromka/items.json', 'data/kromka/tiers.json',
  'tools/check-combat-runtime.js', 'tools/lib/authoritative-quantity.js',
  'tools/check-resident-quest-network.js', 'unity-client/Assets/Scripts/Game/RoaPersonalBaseCanvas.cs'
];
const sourceHashes = () => Object.fromEntries(SOURCE_FILES.map(name => [name, hash(path.join(ROOT, name))]));
const saveReport = () => {
  fs.mkdirSync(path.dirname(EVIDENCE), { recursive: true });
  fs.writeFileSync(EVIDENCE, JSON.stringify(report, null, 2) + '\n');
};
const event = (kind, details = {}) => {
  report.events.push({ kind, at: new Date().toISOString(), ...details }); saveReport();
};
const sampleMemory = label => {
  report.memorySamples.push({ label, at: new Date().toISOString(),
    freePhysicalKiB: Math.floor(os.freemem() / 1024), totalPhysicalKiB: Math.floor(os.totalmem() / 1024),
    harnessPid: process.pid, harnessRssBytes: process.memoryUsage().rss });
  saveReport();
};
const ok = (result, label) => {
  assert.equal(result.ok, true, `${label}: ${result.error || 'request denied'}`); return result;
};
const ack = (account, name, data = {}) => h.socketAck(account.socket, name, data, ACK_MS);
const action = (account, data) => ack(account, 'personalBaseAction', data);
const residentAction = (account, resident, verb, suffix, extra = {}) => action(account, {
  action: 'resident', residentAction: verb, residentId: resident.id,
  requestId: `resident_${verb}_${resident.id}_${suffix}`, ...extra
});
const self = async account => ok(await ack(account, 'state', { profileOnly: true }), 'authoritative self').self;
const baseState = async account => ok(await ack(account, 'requestPersonalBaseState'), 'owner base state').state;
const physical = player => Object.fromEntries((player.inventory || [])
  .filter(row => !['silver', 'fists'].includes(row.id) && row.qty > 0)
  .map(row => [row.id, row.qty]).sort(([a], [b]) => a.localeCompare(b)));

async function join(account) {
  // Existing helper owns the connection/auth protocol. This outer deadline is
  // stricter than its legacy 9s join ACK and also covers connection setup.
  let timer;
  try {
    await Promise.race([h.connectAndJoin(account), new Promise((_, reject) => {
      timer = setTimeout(() => reject(new Error(`${account.role} connect/join exceeded ${ACK_MS}ms`)), ACK_MS);
    })]);
    event('socketJoined', { role: account.role, characterId: account.characterId,
      locationId: account.join.locationId, roomId: account.join.roomId });
  } finally { clearTimeout(timer); }
}

async function startServer(label) {
  assert.equal(serverRunning, false, 'Only one isolated server may run.');
  currentRun = { label, startedAt: new Date().toISOString(), sourceSHA256: sourceHashes() };
  report.serverRuns.push(currentRun); saveReport();
  sampleMemory(`before-start:${label}`);
  // Set before awaiting startup so failures still stop/preserve the child.
  serverRunning = true;
  const health = await h.startServer();
  assert.equal(health.ok, true);
  currentRun.baseUrl = h.baseUrl(); currentRun.healthVerified = true;
  currentRun.healthyAt = new Date().toISOString(); saveReport();
  sampleMemory(`healthy:${label}`);
}

async function stopServer() {
  for (const account of Object.values(accounts)) h.closeSocket(account);
  if (!serverRunning) return;
  await delay(180); await h.stopServer(); serverRunning = false;
  currentRun.stoppedAt = new Date().toISOString();
  const logPath = EVIDENCE.replace(/\.json$/i, '') + `-server-${report.serverRuns.length}.log`;
  fs.writeFileSync(logPath, `[${currentRun.startedAt}] start\n${h.serverLogs()}\n[${currentRun.stoppedAt}] stop\n`);
  currentRun.rawLog = logPath; saveReport();
  sampleMemory(`stopped:${currentRun.label}`);
}

async function snapshot() {
  const state = await baseState(accounts.owner), player = await self(accounts.owner);
  const saves = read('saves.json'), persisted = saves.personalBases[ownerId];
  assert(persisted, 'Owner durable base missing.');
  assert.deepEqual(state.residentPopulation.states, persisted.residentStates, 'Public/durable resident state differs.');
  return { base: state, self: player, stable: {
    rights: state.rights, tier: state.tier, objects: state.objects,
    inventory: state.inventory, residents: state.residents,
    residentStates: state.residentPopulation.states, permissions: state.permissions,
    physical: physical(player), marks: quantity(player, 'silver'),
    level: player.level, xp: player.xp, xpNeeded: player.xpNeeded,
    storyQuestState: saves.characters[ownerId][accounts.owner.characterId].state.kromkaQuestState,
    rewardSettlements: saves.rewardSettlements?.[accounts.owner.characterId] || {}
  } };
}

async function assertOwnerInside() {
  const player = await self(accounts.owner), state = await baseState(accounts.owner);
  assert.equal(player.locationId, 'personalBase');
  assert.equal(player.roomId, `personalBase#${ownerId}`);
  assert.equal(state.isOwner, true); assert.equal(state.access.visit, true);
}

async function checkpoint(label, completed) {
  const before = await snapshot();
  for (const resident of residents) {
    const state = before.base.residentPopulation.states[resident.id];
    assert(state.recruited && state.personalQuestStarted);
    assert.equal(state.personalQuestCompleted, completed); assert.equal(state.loyalty, completed ? 75 : 50);
  }
  await stopServer(); await startServer(label); await join(accounts.owner); await join(accounts.guest);
  await assertOwnerInside();
  const after = await snapshot();
  assert.deepEqual(after.stable, before.stable, `${label}: restart changed resident progress or settled economy`);
  report.restarts.push({ label, at: new Date().toISOString(), questIds: FIXED_IDS,
    completed, restoredResidentCount: residents.length, economicsUnchanged: true }); saveReport();
  console.log(`RESIDENT CHECKPOINT ${label}: all 12 ${completed ? 'completed' : 'started'} quests restored`);
}

function seedFixture() {
  assert.equal(serverRunning, false);
  const users = read('users.json'), saves = read('saves.json');
  ownerId = users.users[accounts.owner.login].id;
  for (const [role, account] of Object.entries(accounts)) {
    const userId = users.users[account.login].id;
    h.seedCharacterState(account, { locationId: 'settlement', spawnX: 0, spawnZ: -22,
      special: SPECIAL, level: 1 }, users, saves);
    const state = saves.characters[userId][account.characterId].state;
    state.inventory = role === 'owner' ? { ...RESOURCES } : {};
    state.equipment = { weapon: 'fists' }; state.itemRuntime = {};
    state.player.itemConditions = {}; state.talentRanks = {}; state.skillRanks = {};
    state.artifactSlots = []; state.artifactRecords = []; state.foodBuff = null;
    state.artifactRuntime = {}; state.radiation = 0;
    state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
    state.lastServerDamageAt = 0; state.lastCombatActionAt = 0;
    state.kromkaOnboarding = { phase: 'complete', tutorialCompleted: true, missionCompleted: true,
      completedTutorialSteps: onboarding.tutorial.steps.map(row => row.id),
      completedMissionSteps: onboarding.firstMission.steps.map(row => row.id) };
    users.users[account.login].kromkaTutorialCompletedAt = Date.now();
    saves.accounts ||= {}; saves.accounts[userId] = { marks: role === 'owner' ? 120 : 0, sin: 0, premiumUntil: 0 };
  }
  const base = createPersonalBase(ownerId);
  base.rights = { granted: true, outcomeId: 'official', questId: 'personal_aktov_air_rights', grantedAt: Date.now() };
  assert.deepEqual(base.residentStates, {}); assert.deepEqual(base.inventory, {});
  saves.personalBases = { ...(saves.personalBases || {}), [ownerId]: base };
  // These two disposable newborn accounts precede the fixture's initial
  // economic observation, as in the existing focused building network test.
  delete saves.monetaryLedger; delete saves.itemCustodyOpening; delete saves.economyObservation;
  fs.writeFileSync(file('users.json'), JSON.stringify(users)); fs.writeFileSync(file('saves.json'), JSON.stringify(saves));
  report.fixture = { ownerId, ownerCharacterId: accounts.owner.characterId, guestCharacterId: accounts.guest.characterId,
    base: { tier: 1, rights: base.rights, objects: [], residentStates: {}, residents: [], inventory: {} },
    owner: { level: 1, special: SPECIAL, inventory: RESOURCES, equipment: { weapon: 'fists' },
      marks: 120, premiumUntil: 0, expectedWeightKg: 76.3, expectedCapacityKg: 94 },
    guest: { inventory: {}, marks: 0, premiumUntil: 0 },
    note: 'Prior onboarding eligibility/base rights and initial resources only. No resident recruited/start/completed/loyalty or additional story-completion flags seeded.' };
  report.fixtureSHA256 = { 'users.json': hash(file('users.json')), 'saves.json': hash(file('saves.json')) };
  saveReport();
}

function preserveFailure() {
  const tempRoot = path.resolve(process.env.COMBAT_RUNTIME_TMPDIR || os.tmpdir()), source = path.resolve(h.DATA_DIR);
  assert(source.startsWith(tempRoot + path.sep) && path.basename(source).startsWith('realm-of-ashes-combat-runtime-'));
  const target = fs.mkdtempSync(path.join(tempRoot, 'realm-of-ashes-resident-quest-failure-'));
  assert(path.resolve(target).startsWith(tempRoot + path.sep));
  fs.cpSync(source, target, { recursive: true });
  const walk = directory => fs.readdirSync(directory, { withFileTypes: true }).flatMap(row => row.isDirectory()
    ? walk(path.join(directory, row.name)) : [path.join(directory, row.name)]);
  const hashes = {};
  for (const sourceFile of walk(source)) {
    const relative = path.relative(source, sourceFile), expected = hash(sourceFile);
    assert.equal(hash(path.join(target, relative)), expected); hashes[relative] = expected;
  }
  report.failureFixture = { dataDir: target, completeCopySHA256: hashes, capturedAfterServerStop: true };
}

async function main() {
  assert.equal(process.versions.node.split('.')[0], '22', 'Use the explicit Node22 runtime.');
  assert.equal(Number(process.env.COMBAT_RUNTIME_PORT || 0), 0, 'Resident QA must use port0.');
  assert.deepEqual(residents.map(row => row.personalQuestId).sort(), [...FIXED_IDS].sort());
  const totals = residents.reduce((out, row) => {
    const { itemId, qty } = row.questRequirement; out[itemId] = (out[itemId] || 0) + qty; return out;
  }, {});
  assert.deepEqual(totals, { electronics: 20, wood: 20, chemicals: 11, medicine: 5, metalBar: 21, silver: 120 });
  const items = new Map(readTieredCatalogs(path.join(ROOT, 'data')).itemCatalog.items.map(row => [row.id, row]));
  const weight = Object.entries(RESOURCES).reduce((sum, [id, qty]) => {
    assert(qty <= items.get(id).stackLimit); return sum + Number(items.get(id).weight || 0) * qty;
  }, 0);
  assert.equal(Number(weight.toFixed(3)), 76.3); assert(weight <= 30 + SPECIAL.str * 8);
  report.sourceSHA256 = sourceHashes(); report.status = 'RUNNING'; saveReport();
  await startServer('newborn-bootstrap');
  const suffix = crypto.randomBytes(4).toString('hex');
  accounts.owner = await h.registerAccount('residentowner', suffix); accounts.owner.name = 'Владелец';
  accounts.guest = await h.registerAccount('residentguest', suffix); accounts.guest.name = 'Гость';
  await join(accounts.owner); await join(accounts.guest); await stopServer(); seedFixture();
  await startServer('declared-canonical-fixture'); await join(accounts.owner); await join(accounts.guest);
  const remote = await residentAction(accounts.owner, residents[0], 'recruit', 'remote');
  assert.equal(remote.ok, false); assert.equal(remote.error, 'У вас больше нет доступа к этому убежищу.');
  ok(await action(accounts.owner, { action: 'enter' }), 'owner enter'); await assertOwnerInside();
  const initial = await snapshot();
  assert.equal(initial.self.level, 1); assert.equal(initial.self.xp, 0); assert.equal(initial.self.xpNeeded, 100);
  assert.deepEqual(initial.self.special, SPECIAL);
  assert.equal(initial.self.equipment.weapon, 'fists');
  assert(Object.values(initial.self.equipment).every(id => !id || id === 'fists'), 'Unexpected starter equipment changes capacity.');
  assert.deepEqual(initial.base.residentPopulation.candidates.map(row => row.personalQuestId).sort(), [...FIXED_IDS].sort());
  assert.deepEqual(physical(initial.self), Object.fromEntries(Object.entries(RESOURCES).sort(([a], [b]) => a.localeCompare(b))));
  assert.equal(quantity(initial.self, 'silver'), 120);
  for (const resident of residents) {
    const before = await snapshot();
    const unstarted = await residentAction(accounts.owner, resident, 'completeQuest', 'before_recruit');
    assert.equal(unstarted.ok, false); assert.equal(unstarted.error, 'Сначала откройте незавершённое личное дело.');
    assert.deepEqual((await snapshot()).stable, before.stable);
    ok(await residentAction(accounts.owner, resident, 'recruit', 'initial'), `recruit ${resident.id}`);
    const recruited = (await baseState(accounts.owner)).residentPopulation.states[resident.id];
    assert(recruited.recruited && !recruited.assigned && !recruited.personalQuestStarted && !recruited.personalQuestCompleted);
    assert.equal(recruited.loyalty, 50);
    const duplicate = await residentAction(accounts.owner, resident, 'recruit', 'initial');
    assert.equal(duplicate.ok, false); assert.equal(duplicate.error, 'Специалист уже принят.');
    const beforeStart = await residentAction(accounts.owner, resident, 'completeQuest', 'before_start');
    assert.equal(beforeStart.ok, false); assert.equal(beforeStart.error, 'Сначала откройте незавершённое личное дело.');
    ok(await residentAction(accounts.owner, resident, 'startQuest', 'initial'), `start ${resident.id}`);
    const duplicateStart = await residentAction(accounts.owner, resident, 'startQuest', 'initial');
    assert.equal(duplicateStart.ok, false); assert.equal(duplicateStart.error, 'Личное дело уже начато или недоступно.');
    event('residentStarted', { residentId: resident.id, questId: resident.personalQuestId,
      canonicalRequirement: resident.questRequirement, recruitedByRealAction: true, assigned: false });
  }
  ok(await action(accounts.owner, { action: 'setPermission', characterId: accounts.guest.characterId,
    visit: true, build: true, storage: true, stations: true, requestId: 'resident_guest_all_permissions' }), 'grant guest permissions');
  ok(await action(accounts.guest, { action: 'enterGuest', ownerCharacterId: accounts.owner.characterId }), 'guest enter actual owner base');
  const guestBase = await baseState(accounts.guest);
  assert.equal(guestBase.isOwner, false); assert.deepEqual(guestBase.access,
    { isOwner: false, visit: true, build: true, storage: true, stations: true });
  for (const resident of residents) for (const verb of ['recruit', 'startQuest', 'completeQuest']) {
    const before = await snapshot();
    const result = await residentAction(accounts.guest, resident, verb, `guest_new_${verb}`);
    assert.equal(result.ok, false); assert.equal(result.error, 'Жителей назначает только владелец.');
    assert.deepEqual((await snapshot()).stable, before.stable, `${resident.id}: guest changed owner quest/economy`);
  }
  event('guestOwnerOnly', { deniedResidents: 12, actionsPerResident: 3, allFourPermissionsGranted: true });
  ok(await action(accounts.guest, { action: 'leave' }), 'guest leave before restart');
  for (const [itemId, qty] of Object.entries(RESOURCES)) {
    const before = await snapshot();
    const deposited = ok(await action(accounts.owner, { action: 'deposit', itemId, qty }), `deposit ${itemId}`);
    assert.equal(quantity(deposited.self, itemId), 0);
    assert.equal(deposited.state.inventory[itemId], qty);
    assert.equal(quantity(deposited.self, 'silver'), before.stable.marks);
  }
  const stocked = await snapshot(); assert.deepEqual(stocked.stable.physical, {});
  assert.deepEqual(stocked.base.inventory, RESOURCES);
  event('realInitialDeposits', { resources: RESOURCES, ownerBagEmpty: true });
  await checkpoint('all-12-started', false);
  for (const resident of residents) {
    const { itemId, qty } = resident.questRequirement;
    if (itemId !== 'silver') {
      const before = await snapshot(); assert.equal(quantity(before.self, itemId), 0);
      assert(before.base.inventory[itemId] >= qty);
      const spoof = resident === residents[0] ? { inventory: { [itemId]: 999 }, questRequirement: { itemId: 'silver', qty: 0 },
        qty: 0, loyalty: 100, personalQuestCompleted: true, reward: { xp: 999999, silver: 999999 } } : {};
      const missing = await residentAction(accounts.owner, resident, 'completeQuest', 'missing_bag', spoof);
      assert.equal(missing.ok, false); assert.equal(missing.error, `Для личного дела нужно принести ${itemId} ×${qty}.`);
      assert.deepEqual((await snapshot()).stable, before.stable, `${resident.id}: missing/spoofed items changed state`);
      const withdrawal = ok(await action(accounts.owner, { action: 'withdraw', itemId, qty }), `withdraw ${resident.id}`);
      assert.equal(quantity(withdrawal.self, itemId), qty);
      assert.equal(Number(withdrawal.state.inventory[itemId] || 0), before.base.inventory[itemId] - qty);
      event('residentMaterialDelivery', { residentId: resident.id, itemId, qty,
        missingBagDenied: true, ...(resident === residents[0] ? { clientRequirementAndCompletionSpoofDenied: true } : {}) });
    }
    const before = await snapshot(), requestedAt = Date.now();
    const extra = resident === residents[0] ? { questRequirement: { itemId: 'silver', qty: 0 },
      qty: 0, loyalty: 100, personalQuestCompleted: true, reward: { xp: 999999, silver: 999999 } } : {};
    const result = ok(await residentAction(accounts.owner, resident, 'completeQuest', 'initial', extra), `complete ${resident.id}`);
    const after = await snapshot(), state = after.base.residentPopulation.states[resident.id];
    assert(state.recruited && state.personalQuestStarted && state.personalQuestCompleted && !state.assigned);
    assert.equal(state.loyalty, 75); assert(state.personalQuestCompletedAt >= requestedAt && state.personalQuestCompletedAt <= Date.now());
    assert.equal(state.recruitedAt, before.base.residentPopulation.states[resident.id].recruitedAt);
    assert.equal(quantity(after.self, itemId), quantity(before.self, itemId) - qty, `${resident.id}: exact required cost`);
    const expectedPhysical = { ...before.stable.physical };
    if (itemId !== 'silver') delete expectedPhysical[itemId];
    assert.deepEqual(after.stable.physical, expectedPhysical, `${resident.id}: unexpected item grant/consumption`);
    assert.equal(after.stable.marks, before.stable.marks - (itemId === 'silver' ? qty : 0));
    assert.equal(after.self.level, before.self.level); assert.equal(after.self.xp, before.self.xp);
    assert.equal(after.self.xpNeeded, before.self.xpNeeded);
    assert.deepEqual(after.base.inventory, before.base.inventory);
    assert.deepEqual(after.stable.storyQuestState, before.stable.storyQuestState);
    assert.deepEqual(after.stable.rewardSettlements, before.stable.rewardSettlements);
    for (const suffix of ['initial', 'fresh_duplicate']) {
      const duplicate = await residentAction(accounts.owner, resident, 'completeQuest', suffix, extra);
      assert.equal(duplicate.ok, false); assert.equal(duplicate.error, 'Сначала откройте незавершённое личное дело.');
      assert.deepEqual((await snapshot()).stable, after.stable, `${resident.id}: duplicate consumed or rewarded twice`);
    }
    report.quests.push({ questId: resident.personalQuestId, residentId: resident.id, status: 'PASS',
      requirement: resident.questRequirement, loyaltyBefore: 50, loyaltyAfter: 75,
      completedAt: state.personalQuestCompletedAt, sameRequestDenied: true, freshRequestDenied: true,
      noCashXpItemReward: true, ...(resident === residents[0] ? { acceptedTurninIgnoredClientRewardAndRequirementFields: true } : {}) });
    saveReport(); console.log(`RESIDENT ${report.quests.length}/12 PASS ${resident.personalQuestId}: exact ${itemId} x${qty}, loyalty50->75, once`);
  }
  await checkpoint('all-12-completed', true);
  for (const resident of residents) for (const [verb, suffix] of [
    ['startQuest', 'initial'], ['startQuest', 'post_restart_new'],
    ['completeQuest', 'initial'], ['completeQuest', 'post_restart_new']
  ]) {
    const before = await snapshot();
    const duplicate = await residentAction(accounts.owner, resident, verb, suffix);
    assert.equal(duplicate.ok, false); assert.equal(duplicate.error, verb === 'startQuest'
      ? 'Личное дело уже начато или недоступно.' : 'Сначала откройте незавершённое личное дело.');
    assert.deepEqual((await snapshot()).stable, before.stable, `${resident.id}: post-restart duplicate changed state`);
  }
  const final = await snapshot();
  assert.equal(report.quests.length, 12); assert.deepEqual(report.quests.map(row => row.questId).sort(), [...FIXED_IDS].sort());
  assert.deepEqual(Object.keys(final.base.residentPopulation.states).sort(), residents.map(row => row.id).sort());
  assert.deepEqual(final.base.inventory, {}); assert.deepEqual(final.stable.physical, {}); assert.equal(final.stable.marks, 0);
  assert.deepEqual(final.base.residents, []);
  assert.deepEqual(sourceHashes(), report.sourceSHA256, 'Source changed during the actual resident run.');
  report.summary = { completedQuests: 12, intermediateRestartQuestCount: 12, completedRestartQuestCount: 12,
    processCheckpoints: 2, realRecruitStartCompleteAll12: true, realDepositWithdrawMaterialDelivery: true,
    materialBagOnlyInsufficientCases: 11, exactWalletCost: 120, currentOwnerContextDuplicateGuardsAfterRestart: true,
    guestAllPermissionsDenied: true, clientRequirementCompletionRewardSpoofDenied: true,
    fixedQuestIds: FIXED_IDS, finalResidentStates: final.base.residentPopulation.states,
    limitations: ['Initial base rights, prior onboarding eligibility and canonical materials/wallet are disposable fixture endowments.',
      'All12 are recruited unassigned candidates, as supported by owner UI; simultaneous assignments/bonuses and material acquisition are separate.',
      'No cash/XP/item reward or rewardSettlements receipt exists for these quests; reward is loyalty+25.',
      'Currency shortage and same-account alternate-character once cases are not claimed.',
      'Actual Unity desktop/mobile resident rendering and button/input acceptance remain pending.'] };
  await stopServer(); report.status = 'PASS'; report.finishedAt = new Date().toISOString(); saveReport();
  console.log('RESIDENT QUEST NETWORK PASS: exact12, actual owner UI API, canonical costs/loyalty, two process checkpoints and duplicate guards.');
}

main().catch(async error => {
  report.status = 'FAIL'; report.error = error.stack || String(error);
  try { await stopServer(); preserveFailure(); } catch (preserveError) { report.preservationError = preserveError.stack || String(preserveError); }
  report.finishedAt = new Date().toISOString(); saveReport();
  console.error(error.stack || error); process.exitCode = 1;
}).finally(() => h.cleanupSync());
