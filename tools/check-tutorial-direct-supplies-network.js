#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const onboarding = require('../src/server/kromka-onboarding');
const catalog = require('../data/kromka/onboarding.json');
const h = require('./check-combat-runtime');
const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const qty = require('./lib/authoritative-quantity');
const file = name => path.join(h.DATA_DIR, name);
const saved = () => JSON.parse(fs.readFileSync(file('saves.json'), 'utf8'));
const users = () => JSON.parse(fs.readFileSync(file('users.json'), 'utf8'));
const row = (book, account) => book.characters[users().users[account.login].id][account.characterId];
const ok = (result, what) => { assert(result.ok, `${what}: ${JSON.stringify(result)}`); return result; };

async function main() {
  try {
    await h.startServer();
    for (const role of ['gkit', 'gfar']) {
      accounts[role] = await h.registerAccount(role);
      await h.connectAndJoin(accounts[role]);
      assert.equal(qty(accounts[role].join.self, 'pistol'), 0, 'Character was not empty-handed');
      h.closeSocket(accounts[role]);
    }
    await delay(250); await h.stopServer();
    const fixture = saved();
    for (const [role, account] of Object.entries(accounts)) {
      const state = row(fixture, account).state;
      state.currentLocationId = 'tutorialCaravanYard';
      state.serverLocationContext = { locationId: 'tutorialCaravanYard' };
      state.player = { ...state.player, x: -12, z: role === 'gkit' ? 0 : -20, hp: 100, maxHp: 100, ap: 10, maxAp: 10 };
      state.kromkaOnboarding = onboarding.initialKromkaOnboarding(catalog);
      state.kromkaOnboarding.completedTutorialSteps = ['contract', 'inspection'];
      state.kromkaOnboarding.stepId = 'equipment';
      state.inventory = {};
      state.itemRuntime = {};
    }
    fs.writeFileSync(file('saves.json'), JSON.stringify(fixture), 'utf8');
    await h.startServer();
    await h.connectAndJoin(accounts.gfar);
    const farGleb = accounts.gfar.join.worldState.enemies.find(actor => actor.kromkaOnboardingNpcId === 'yard_quartermaster');
    assert(farGleb);
    const far = await h.socketAck(accounts.gfar.socket, 'npcDialogueFocus', { enemyId: farGleb.id, active: true });
    assert.equal(far.ok, false, 'Remote Gleb request issued a kit');
    assert.equal(qty(accounts.gfar.join.self, 'pistol'), 0);
    h.closeSocket(accounts.gfar);

    await h.connectAndJoin(accounts.gkit);
    const account = accounts.gkit, actor = account.join.worldState.enemies
      .find(candidate => candidate.kromkaOnboardingNpcId === 'yard_quartermaster');
    assert(actor);
    assert.equal(account.join.worldState.containers.length, 0, 'Tutorial spawned a loot crate');
    assert.equal((await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: 'fake_npc', active: true })).ok, false);
    const issue = ok(await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: actor.id, active: true }), 'Gleb issue');
    let self = issue.self;
    assert.equal(qty(self, 'pistol'), 1); assert.equal(qty(self, 'ammo9'), 24); assert.equal(qty(self, 'medkit'), 2);
    assert.equal(qty(self, 'silver'), 6); assert.equal(self.equipment.weapon, 'fists', 'NPC equipped the character automatically');
    assert.equal(self.kromkaOnboarding.evidence.suppliesTaken, 1);
    const repeat = ok(await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: actor.id, active: true }), 'repeat dialogue');
    assert.equal(qty(repeat.self, 'pistol'), 1); assert.equal(qty(repeat.self, 'silver'), 6);
    for (const itemId of ['ammo9', 'medkit']) {
      const drop = await h.socketAck(account.socket, 'dropItem', { requestId: `practice_drop_${itemId}`, itemId, qty: 1 });
      assert.equal(drop.ok, false, `Tutorial exported ${itemId}`);
      assert.match(drop.error, /Учебные/);
    }
    const equipped = await h.sendEquipmentAction(account, 'pistol');
    ok(equipped.ack, 'manual pistol equipment');
    await delay(2500);
    const reload = ok(await h.socketAck(account.socket, 'reloadWeapon', { weapon: 'pistol' }), 'real reload');
    assert(reload.take > 0);
    await delay(3500);
    const shot = ok(await h.socketAck(account.socket, 'combatAttack', {
      weapon: 'pistol', mode: 'single', attackToken: 'practice_real_counter_1'
    }), 'accepted practice shot');
    assert.equal(shot.self.kromkaOnboarding.practiceSpent.ammo9, 1);
    const replayShot = await h.socketAck(account.socket, 'combatAttack', {
      weapon: 'pistol', mode: 'single', attackToken: 'practice_real_counter_1'
    });
    if (replayShot.self) assert.equal(replayShot.self.kromkaOnboarding.practiceSpent.ammo9, 1, 'Rejected/replayed shot doubled consumption');
    h.closeSocket(account); await delay(250); await h.stopServer();
    const durable = row(saved(), account).state;
    assert.equal(durable.kromkaOnboarding.issuedSupplies.ammo9, 24);
    assert.equal(durable.kromkaOnboarding.practiceSpent.ammo9, 1);
    await h.startServer(); await h.connectAndJoin(account);
    const afterActor = account.join.worldState.enemies.find(candidate => candidate.kromkaOnboardingNpcId === 'yard_quartermaster');
    const reopened = ok(await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: afterActor.id, active: true }), 'Gleb after restart');
    assert.equal(qty(reopened.self, 'pistol') + (reopened.self.equipment.weapon !== 'fists' ? 1 : 0), 1);
    assert.equal(qty(reopened.self, 'silver'), 6);
    assert.equal(reopened.self.kromkaOnboarding.issuedSupplies.ammo9, 24);
    assert.equal(reopened.self.kromkaOnboarding.practiceSpent.ammo9, 1);
    assert.equal(account.join.worldState.containers.length, 0);
    console.log('Direct tutorial network OK: /health and Socket.IO, no crate, actual NPC distance/identity/dialogue issue, manual equipment, export guard, accepted-shot versus replay consumption, durable kit and restart without duplication. Full twelve-step journey is separate.');
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer(); h.cleanupSync();
  }
}
main().catch(error => { console.error(error.stack || error); process.exitCode = 1; });
