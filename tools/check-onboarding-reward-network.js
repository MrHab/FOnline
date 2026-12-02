#!/usr/bin/env node
'use strict';

// Real /health, Socket.IO dialogue and the final authored onboarding transition.
// Preceding mission progress is a save fixture in the isolated DATA_DIR. A real
// tutorial skip creates the temporary intro room; its fixture spawn is beside
// the actual guide. This does not replay the preceding full practical journey.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const onboarding = require('../src/server/kromka-onboarding');
const quests = require('../src/server/kromka-quests');
const catalog = require('../data/kromka/onboarding.json');
const questCatalog = require('../data/kromka/quests.json');
const h = require('./check-combat-runtime');
const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const file = name => path.join(h.DATA_DIR, name);
const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
const save = () => read('saves.json');
const qty = require('./lib/authoritative-quantity');
const keys = ['onboarding:completion', 'kromkaQuest:campaign_prologue_twelfth'];
const row = (book, users, account) => book.characters[users.users[account.login].id][account.characterId];
function advanceExperience(self, gained) {
  let xp = self.xp + gained, level = self.level, xpNeeded = self.xpNeeded;
  while (xp >= xpNeeded && level < 200) { xp -= xpNeeded; level++; xpNeeded = Math.floor(xpNeeded * 1.45); }
  return { xp, level, xpNeeded };
}
async function main() {
  try {
    assert.equal((await h.startServer()).ok, true);
    const suffix = Date.now().toString(36);
    for (const role of ['ostd', 'oprem', 'oleg']) {
      const account = accounts[role] = await h.registerAccount(role, suffix);
      account.name = { ostd: 'Пролог', oprem: 'Премиум', oleg: 'Бывалый' }[role];
      await h.connectAndJoin(account);
      assert.equal(qty(account.join.self, 'pistol'), 0, 'Initial character was not empty-handed');
      h.closeSocket(account);
    }
    await delay(250); await h.stopServer();
    const users = read('users.json'), seeded = save();
    const introDefinition = require('../data/locations/randomRuinedRoad.json');
    const nearbyIntro = structuredClone(introDefinition);
    nearbyIntro.spawn = { ...nearbyIntro.spawn, tx: 19, tz: 32, x: 0, z: 26 };
    fs.mkdirSync(file('locations'), { recursive: true });
    fs.writeFileSync(path.join(file('locations'), `${nearbyIntro.id}.json`), JSON.stringify(nearbyIntro), 'utf8');
    for (const [role, account] of Object.entries(accounts)) {
      h.seedCharacterState(account, {
        locationId: catalog.tutorialLocationId, spawnX: 0, spawnZ: -20,
        special: { str: 5, per: 6, end: 6, cha: 5, int: 6, agi: 7, luck: 5 }
      }, users, seeded);
      const state = row(seeded, users, account).state;
      const userId = users.users[account.login].id;
      state.serverLocationContext = { locationId: catalog.tutorialLocationId };
      state.inventory = {}; state.itemRuntime = {};
      state.kromkaOnboarding = onboarding.initialKromkaOnboarding(catalog, { accountCompleted: true });
      Object.assign(state.kromkaOnboarding, {
        phase: 'tutorial', tutorialCompleted: false,
        completedTutorialSteps: [],
        completedMissionSteps: catalog.firstMission.steps.slice(0, -1).map(step => step.id), stepId: 'keys'
      });
      state.kromkaQuestState = quests.initialQuestState();
      if (role === 'oleg') {
        state.kromkaQuestState.completed.campaign_prologue_twelfth = { completedAt: Date.now() - 1000, outcomeId: '' };
        state.kromkaQuestState.rewardClaims.push('quest:campaign_prologue_twelfth');
      }
      users.users[account.login].kromkaTutorialCompletedAt = Date.now() - 1000;
      seeded.accounts ||= {};
      seeded.accounts[userId] = { ...(seeded.accounts[userId] || {}), marks: 100,
        premiumUntil: role === 'oprem' ? Date.now() + 3600000 : 0 };
    }
    fs.writeFileSync(file('users.json'), JSON.stringify(users), 'utf8');
    fs.writeFileSync(file('saves.json'), JSON.stringify(seeded), 'utf8');
    assert.equal((await h.startServer()).ok, true);
    const settled = {};
    for (const [role, account] of Object.entries(accounts)) {
      await h.connectAndJoin(account);
      assert.equal(account.join.locationId, catalog.tutorialLocationId);
      const skipped = await h.socketAck(account.socket, 'kromkaOnboardingAction', { action: 'skip_tutorial' });
      assert(skipped.ok, `${role}: real skip did not create an intro: ${JSON.stringify(skipped)}`);
      account.join = await h.socketAck(account.socket, 'join', {
        token: account.token, deviceId: account.deviceId, clientInstanceId: account.clientInstanceId,
        characterId: account.characterId, deviceType: 'desktop', controlType: 'keyboard_mouse'
      });
      assert.equal(account.join.alreadyJoined, true);
      assert.equal(account.join.locationId, catalog.firstMissionLocationId);
      assert.equal(account.join.self.kromkaOnboarding.stepId, 'keys');
      const actor = account.join.worldState.enemies.find(enemy => enemy.kromkaOnboardingNpcId === 'ambush_guide');
      assert(actor, `${role}: actual guide is missing`);
      const denied = await h.socketAck(account.socket, 'kromkaOnboardingAction', {
        action: 'reach_keys', enemyId: actor.id, premium: true, tier: 5, reward: { silver: 99999 }
      });
      assert.equal(denied.ok, false, 'Completion was accepted before starting a real dialogue');
      const dialogue = await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: actor.id, active: true });
      assert(dialogue.ok, JSON.stringify(dialogue));
      const before = dialogue.self || account.join.self;
      const beforeSave = save(), userId = users.users[account.login].id;
      const notices = []; account.socket.on('systemNotice', notice => notices.push(notice));
      const completion = await h.socketAck(account.socket, 'kromkaOnboardingAction', {
        action: 'reach_keys', enemyId: actor.id, tier: 5, marksMultiplier: 9999,
        items: [{ id: 'rifle', qty: 999 }] });
      assert(completion.ok, `${role}: ${JSON.stringify(completion)}`);
      assert.equal(completion.self.kromkaOnboarding.phase, 'complete');
      assert.equal(completion.self.locationId, 'settlement', 'The live final transition did not enter Keys');
      const persisted = save(), character = row(persisted, users, account).state;
      assert.equal(character.currentLocationId, 'settlement', 'Paid completion persisted the old location');
      assert.equal(character.serverLocationContext.locationId, 'settlement');
      assert.equal(character.kromkaOnboarding.phase, 'complete');
      assert(character.kromkaQuestState.completed.campaign_prologue_twelfth);
      assert(character.kromkaQuestState.rewardClaims.includes('quest:campaign_prologue_twelfth'));
      assert(character.kromkaQuestState.knownSecrets.includes('caravan_module_targeted'));
      for (const key of keys) assert.equal(persisted.rewardSettlements[account.characterId][key].sequence, 1);
      let expectedMarks = 0, expectedXp = 0;
      if (role !== 'oleg') {
        const receipts = keys.map(key => persisted.blackMarket.receipts[
          persisted.rewardSettlements[account.characterId][key].eventId]);
        const multiplier = role === 'oprem' ? 1.5 : 1;
        const budgets = [catalog.completionReward.marks, questCatalog.campaign.find(quest => quest.id === 'campaign_prologue_twelfth').reward.silver];
        const xp = [catalog.completionReward.xp, questCatalog.campaign.find(quest => quest.id === 'campaign_prologue_twelfth').reward.xp];
        for (let i = 0; i < receipts.length; i++) {
          assert.equal(receipts[i].budget, budgets[i], 'Client fields changed authoritative tier/danger');
          assert.equal(receipts[i].awards[0].xp, Math.floor(xp[i] * multiplier));
          expectedMarks += receipts[i].awards[0].marks;
          expectedXp += receipts[i].awards[0].xp;
        }
        assert.equal(qty(completion.self, 'water'), qty(before, 'water') + 1);
        assert(completion.rewardDelivery?.completion && completion.rewardDelivery.prologue);
      } else {
        assert.equal(persisted.blackMarket.metrics.issued, beforeSave.blackMarket.metrics.issued,
          'Legacy prologue completion retroactively paid another reward');
        assert.equal(qty(completion.self, 'water'), qty(before, 'water'));
      }
      assert.equal(persisted.accounts[userId].marks, beforeSave.accounts[userId].marks + expectedMarks);
      const progression = advanceExperience(before, expectedXp);
      assert.equal(completion.self.xp, progression.xp);
      assert.equal(completion.self.level, progression.level);
      assert.equal(qty(completion.self, 'rifle'), 0, 'Client injected a manufactured reward');
      const replay = await h.socketAck(account.socket, 'kromkaOnboardingAction', { action: 'reach_keys', enemyId: actor.id });
      assert.equal(replay.ok, false);
      assert.equal(save().accounts[userId].marks, persisted.accounts[userId].marks);
      settled[role] = { marks: persisted.accounts[userId].marks, xp: progression.xp,
        level: progression.level, water: qty(completion.self, 'water'), claims: persisted.rewardSettlements[account.characterId] };
    }
    console.log('PASS /health + real Socket.IO dialogue, standard/premium author rewards, atomic Keys arrival, spoof rejection, and strict legacy proof');
    Object.values(accounts).forEach(h.closeSocket); await delay(250); await h.stopServer();
    const evicted = save();
    evicted.blackMarket.receipts = {};
    for (const account of Object.values(accounts)) evicted.accounts[users.users[account.login].id].premiumUntil = 0;
    fs.writeFileSync(file('saves.json'), JSON.stringify(evicted), 'utf8');
    const issued = evicted.blackMarket.metrics.issued;
    await h.startServer();
    for (const [role, account] of Object.entries(accounts)) {
      await h.connectAndJoin(account);
      assert.equal(account.join.locationId, 'settlement');
      assert.equal(account.join.self.kromkaOnboarding.phase, 'complete');
      assert.equal(account.join.self.xp, settled[role].xp);
      assert.equal(account.join.self.level, settled[role].level);
      assert.equal(qty(account.join.self, 'water'), settled[role].water);
      const replay = await h.socketAck(account.socket, 'kromkaOnboardingAction', { action: 'reach_keys' });
      assert.equal(replay.ok, false);
      const persisted = save(), userId = users.users[account.login].id;
      assert.equal(persisted.accounts[userId].marks, settled[role].marks);
      assert.deepEqual(persisted.rewardSettlements[account.characterId], settled[role].claims);
      assert.equal(persisted.blackMarket.metrics.issued, issued, 'Restart/receipt eviction paid onboarding again');
    }
    console.log('Onboarding reward network checks passed: real authored final step and dialogue, atomic transition/rewards, premium frozen once, persistent claims beyond receipt eviction, legacy migration and restart without repayout. Preceding lessons were not replayed; write failures are covered by the focused VM scenario.');
  } finally {
    Object.values(accounts).forEach(h.closeSocket);
    await delay(100); await h.stopServer(); h.cleanupSync();
  }
}
main().catch(error => { console.error(error.stack || error); console.error(h.serverLogs().slice(-2500)); process.exitCode = 1; });
