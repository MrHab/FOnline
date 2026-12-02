#!/usr/bin/env node
'use strict';

// A persisted, unfinished owned intro recreates its authored encounter after
// process restart. All accounts and save fixtures stay in the harness DATA_DIR.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { io: createSocketClient } = require('socket.io-client');
const onboarding = require('../src/server/kromka-onboarding');
const quests = require('../src/server/kromka-quests');
const loadout = require('../src/server/starting-loadout');
const catalog = require('../data/kromka/onboarding.json');
const h = require('./check-combat-runtime');
const accounts = {};
const roles = { rown: 'Возврат', rforeign: 'Чужой', rcomplete: 'Готово',
  rclaimed: 'Выдано', rwrong: 'Ошибка', rexpired: 'Встреча', rspoof: 'Подмена', rblocked: 'Занято' };
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const file = name => path.join(h.DATA_DIR, name);
const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
const save = () => read('saves.json');
const clone = value => JSON.parse(JSON.stringify(value));
const qty = require('./lib/authoritative-quantity');
const keys = ['onboarding:completion', 'kromkaQuest:campaign_prologue_twelfth'];
const row = (book, users, account) => book.characters[users.users[account.login].id][account.characterId];
const introId = account => `randomRuinedRoad#intro_${account.characterId}`.slice(0, 96);

function assertRestored(account, expected) {
  const join = account.join, self = join.self;
  assert.equal(join.roomId, introId(account));
  assert.equal(join.locationId, catalog.firstMissionLocationId);
  assert.equal(self.kromkaOnboarding.phase, 'firstMission');
  assert.equal(self.kromkaOnboarding.stepId, 'keys');
  assert.deepEqual(self.kromkaOnboarding.completedMissionSteps, expected.completedMissionSteps);
  assert.deepEqual(self.kromkaOnboarding.evidence, expected.evidence);
  assert.deepEqual(self.kromkaOnboarding.issuedSupplies, expected.issuedSupplies);
  assert(Math.hypot(self.x, self.z - 26) < .1, `Saved coordinates were replaced by spawn: ${self.x}, ${self.z}`);
  assert.equal(qty(self, 'ore'), 7);
  assert.equal(qty(self, 'culinaryHerbs'), 2);
  assert.equal(qty(self, 'food'), 1);
  assert.equal(qty(self, 'ammo9'), 7);
  assert.equal(join.combat.loaded, 1);
  assert.equal(join.combat.condition, 77);
  assert(join.worldState.enemies.some(actor => actor.kromkaOnboardingNpcId === 'ambush_guide'),
    'The actual guide was not restored before the join snapshot');
  assert(join.worldState.enemies.filter(actor => actor.role === 'raider').length >= 3,
    `The original ambush encounter was not restored: ${JSON.stringify(join.worldState.enemies.map(actor =>
      ({ id: actor.id, role: actor.role, encounterRole: actor.encounterRole, faction: actor.faction, name: actor.name })))}`);
}

async function spoofJoin(account) {
  const socket = createSocketClient(h.baseUrl(), { transports: ['websocket'], forceNew: true, reconnection: false });
  await new Promise((resolve, reject) => {
    socket.once('connect', resolve); socket.once('connect_error', reject);
  });
  account.socket = socket;
  account.join = await h.socketAck(socket, 'join', {
    token: account.token, deviceId: account.deviceId, clientInstanceId: account.clientInstanceId,
    deviceType: 'desktop', controlType: 'keyboard_mouse', characterId: account.characterId,
    locationId: catalog.firstMissionLocationId, roomId: introId(account),
    serverLocationContext: { locationId: catalog.firstMissionLocationId, roomId: introId(account),
      encounterId: 'kromka_caravan_twelve_ambush' },
    kromkaOnboarding: { phase: 'firstMission', tutorialCompleted: true, missionCompleted: false }
  });
  assert(account.join.ok, JSON.stringify(account.join));
}

async function main() {
  try {
    assert.equal((await h.startServer()).ok, true);
    const suffix = Date.now().toString(36);
    for (const [role, name] of Object.entries(roles)) {
      const account = accounts[role] = await h.registerAccount(role, suffix);
      account.name = name; await h.connectAndJoin(account); h.closeSocket(account);
    }
    await delay(250); await h.stopServer();
    const users = read('users.json'), seeded = save();
    for (const [role, account] of Object.entries(accounts)) {
      h.seedCharacterState(account, {
        locationId: catalog.firstMissionLocationId, spawnX: 0, spawnZ: 26,
        special: { str: 5, per: 6, end: 6, cha: 5, int: 6, agi: 7, luck: 5 },
        weapon: 'pistol', weaponRuntimeId: 'ui_pistol_resume_1', ammoType: 'ammo9', loaded: 1, reserveAmmo: 7,
        carriedItems: [{ id: 'ore', qty: 7 }, { id: 'culinaryHerbs', qty: 2 }, { id: 'food', qty: 1 }]
      }, users, seeded);
      const state = row(seeded, users, account).state;
      state.itemRuntime.ui_pistol_resume_1.condition = 77;
      state.player.itemConditions.pistol = 77;
      state.kromkaOnboarding = onboarding.initialKromkaOnboarding(catalog, { accountCompleted: true });
      Object.assign(state.kromkaOnboarding, { phase: 'firstMission', tutorialCompleted: true,
        completedTutorialSteps: catalog.tutorial.steps.map(step => step.id),
        completedMissionSteps: catalog.firstMission.steps.slice(0, -1).map(step => step.id), stepId: 'keys',
        evidence: { ...state.kromkaOnboarding.evidence, targetHit: 1, npcHealed: 1, oreGathered: 2, woodGathered: 2 },
        issuedSupplies: Object.fromEntries(loadout.buildTutorialSupplies().map(item => [item.id, item.qty])), supplyGrantVersion: 1 });
      state.kromkaQuestState = quests.initialQuestState();
      state.serverLocationContext = { locationId: catalog.firstMissionLocationId, roomId: introId(account),
        encounterId: 'kromka_caravan_twelve_ambush', pvpMode: 'peaceful' };
      if (role === 'rforeign') state.serverLocationContext.roomId = introId(accounts.rown);
      if (role === 'rcomplete') Object.assign(state.kromkaOnboarding, {
        phase: 'complete', missionCompleted: true, completedMissionSteps: catalog.firstMission.steps.map(step => step.id), stepId: '' });
      if (role === 'rclaimed') {
        seeded.rewardSettlements ||= {};
        seeded.rewardSettlements[account.characterId] = Object.fromEntries(keys.map(key => [key, { sequence: 1, at: Date.now() - 1 }]));
      }
      if (role === 'rwrong') state.serverLocationContext.encounterId = 'ghoul_pack';
      if (role === 'rblocked') state.player.z = 28;
      if (role === 'rexpired') Object.assign(state.serverLocationContext, {
        roomId: `randomRuinedRoad#ordinary_${account.characterId}`.slice(0, 96),
        encounterId: 'ghoul_pack', worldZoneId: 'expired_fixture_zone' });
      if (role === 'rspoof') {
        state.currentLocationId = 'settlement'; state.serverLocationContext = { locationId: 'settlement' };
        Object.assign(state.kromkaOnboarding, { phase: 'complete', missionCompleted: true });
      }
      users.users[account.login].kromkaTutorialCompletedAt = Date.now() - 1000;
      const userId = users.users[account.login].id;
      seeded.accounts ||= {}; seeded.accounts[userId] = { ...(seeded.accounts[userId] || {}), marks: 100, premiumUntil: 0 };
    }
    const expected = clone(row(seeded, users, accounts.rown).state.kromkaOnboarding);
    const beforeIssued = seeded.blackMarket.metrics.issued;
    fs.writeFileSync(file('users.json'), JSON.stringify(users), 'utf8');
    fs.writeFileSync(file('saves.json'), JSON.stringify(seeded), 'utf8');

    assert.equal((await h.startServer()).ok, true);
    await h.connectAndJoin(accounts.rown);
    assertRestored(accounts.rown, expected);
    assert.equal((await h.socketAck(accounts.rown.socket, 'kromkaOnboardingAction', {
      action: 'finish_cinematic', cinematicId: 'caravan_departure_ambush' })).ok, false,
    'Resume restarted or held the departure cinematic');
    assert.equal(save().blackMarket.metrics.issued, beforeIssued, 'Restoring an intro paid a reward');
    assert.equal(save().accounts[users.users[accounts.rown.login].id].marks, 100, 'Restoring an intro issued another initial kit');
    for (const role of ['rforeign', 'rcomplete', 'rclaimed', 'rwrong', 'rexpired']) {
      await h.connectAndJoin(accounts[role]);
      assert.equal(accounts[role].join.locationId, 'settlement', `${role}: forbidden context recreated an intro`);
      assert.notEqual(accounts[role].join.roomId, introId(accounts.rown));
      h.closeSocket(accounts[role]);
    }
    await spoofJoin(accounts.rspoof);
    assert.equal(accounts.rspoof.join.locationId, 'settlement', 'Join payload created authority to resume a private intro');
    h.closeSocket(accounts.rspoof);
    await h.connectAndJoin(accounts.rblocked);
    assert.equal(accounts.rblocked.join.locationId, catalog.firstMissionLocationId);
    const blockedSelf = accounts.rblocked.join.self;
    const blockedGuide = accounts.rblocked.join.worldState.enemies.find(actor => actor.kromkaOnboardingNpcId === 'ambush_guide');
    assert(blockedGuide);
    assert(Math.hypot(blockedSelf.x - blockedGuide.x, blockedSelf.z - blockedGuide.z) >= 1.35,
      'Exact-coordinate restore placed a player inside the restored NPC');
    assert(Math.hypot(blockedSelf.x, blockedSelf.z - 28) <= 4,
      'A blocked saved point was replaced by the distant initial spawn');
    h.closeSocket(accounts.rblocked);
    console.log('PASS /health + Socket.IO, owned scene/progress/items/coordinates, no kit/reward/cinematic replay, foreign/complete/claimed/wrong/expired contexts and client spoof denial');

    h.closeSocket(accounts.rown); await delay(250); await h.stopServer();
    const incompleteSave = save(), unfinished = row(incompleteSave, users, accounts.rown).state;
    assert.equal(unfinished.currentLocationId, catalog.firstMissionLocationId);
    assert.equal(unfinished.serverLocationContext.roomId, introId(accounts.rown));
    assert.equal(unfinished.serverLocationContext.encounterId, 'kromka_caravan_twelve_ambush');
    assert.equal(unfinished.kromkaOnboarding.phase, 'firstMission');
    assert.equal(incompleteSave.rewardSettlements[accounts.rown.characterId], undefined);
    await h.startServer(); await h.connectAndJoin(accounts.rown);
    assertRestored(accounts.rown, expected);
    assert.equal(save().blackMarket.metrics.issued, beforeIssued);
    const guide = accounts.rown.join.worldState.enemies.find(actor => actor.kromkaOnboardingNpcId === 'ambush_guide');
    assert.equal((await h.socketAck(accounts.rown.socket, 'npcDialogueFocus', { enemyId: guide.id, active: true })).ok, true);
    const completed = await h.socketAck(accounts.rown.socket, 'kromkaOnboardingAction', { action: 'reach_keys', enemyId: guide.id });
    assert(completed.ok, JSON.stringify(completed));
    assert.equal(completed.self.locationId, 'settlement');
    assert.equal(completed.self.kromkaOnboarding.phase, 'complete');
    const paid = save(), characterId = accounts.rown.characterId;
    for (const key of keys) assert.equal(paid.rewardSettlements[characterId][key].sequence, 1);
    assert.equal(paid.blackMarket.metrics.activities, incompleteSave.blackMarket.metrics.activities + 2);
    assert.equal(paid.accounts[users.users[accounts.rown.login].id].marks, 200);
    const herbsReward = catalog.completionReward.items.find(item => item.id === 'culinaryHerbs');
    assert(herbsReward?.qty > 0, 'The onboarding completion keeps its authored provision reward');
    assert.equal(qty(completed.self, 'culinaryHerbs'), 2 + herbsReward.qty);
    assert.equal((await h.socketAck(accounts.rown.socket, 'kromkaOnboardingAction', { action: 'reach_keys', enemyId: guide.id })).ok, false);
    assert.equal(save().blackMarket.metrics.issued, paid.blackMarket.metrics.issued);
    h.closeSocket(accounts.rown); await delay(250); await h.stopServer();
    await h.startServer(); await h.connectAndJoin(accounts.rown);
    assert.equal(accounts.rown.join.locationId, 'settlement');
    assert.equal(accounts.rown.join.self.kromkaOnboarding.phase, 'complete');
    assert.equal(save().accounts[users.users[accounts.rown.login].id].marks, 200);
    assert.equal(save().blackMarket.metrics.issued, paid.blackMarket.metrics.issued);
    console.log('Onboarding resume network checks passed: repeated unfinished restart reconstructs the owned ambush without replay; real guide completion pays once and persists Keys; completed restart cannot recreate the intro or repay rewards.');
  } finally {
    Object.values(accounts).forEach(h.closeSocket);
    await delay(100); await h.stopServer(); h.cleanupSync();
  }
}
main().catch(error => { console.error(error.stack || error); console.error(h.serverLogs().slice(-3000)); process.exitCode = 1; });
