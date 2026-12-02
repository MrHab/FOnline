#!/usr/bin/env node
'use strict';

// Actual authored givers and terminal proof; every account and save is isolated
// by the combat harness's temporary DATA_DIR and ephemeral localhost port.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const walk = require('./lib/zone-walk');
const qty = require('./lib/authoritative-quantity');
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');
const onboarding = require('../data/kromka/onboarding.json');
const quests = require('../data/quests.json').quests;
const accounts = {};
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const read = name => JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, name), 'utf8'));
const write = (name, value) => fs.writeFileSync(path.join(h.DATA_DIR, name), JSON.stringify(value));
const stateOf = (store, users, account) => store.characters[users.users[account.login].id][account.characterId].state;
const cases = [
  { city: 'settlement', objectId: 'irena_versta_belova', questId: 'klimSupplies' },
  { city: 'scrapTown', objectId: 'scrap_gratch', questId: 'scrapParts' },
  { city: 'relayStation', objectId: 'repairman', questId: 'relayCalibration' }
];

function beside(definition, row, centre = row.position) {
  const collision = createLocationCollision({ tile: 2 });
  const blockers = definition.objects.flatMap(object => collision.locationObjectBlockers(object));
  for (const distance of [2, 2.4]) for (let angle = 0; angle < Math.PI * 2; angle += Math.PI / 8) {
    const point = { x: centre.x + Math.cos(angle) * distance, z: centre.z + Math.sin(angle) * distance };
    if (blockers.some(blocker => circleBlockerPenalty(point.x, point.z, .6, blocker) > 0)) continue;
    const others = blockers.filter(blocker => blocker.objectId !== (row.visualObjectId || row.id));
    let visible = true;
    for (let t = .05; t < 1 && visible; t += .05) visible = !others.some(blocker => circleBlockerPenalty(
      point.x + (centre.x - point.x) * t, point.z + (centre.z - point.z) * t, .05, blocker) > 0);
    if (visible) return point;
  }
  throw new Error(`No clear approach to ${definition.id}/${row.id}`);
}

async function disconnect() {
  Object.values(accounts).forEach(h.closeSocket);
  await wait(250);
  await h.stopServer();
}

function place(state, locationId, point) {
  state.currentLocationId = locationId;
  state.serverLocationContext = { locationId };
  state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
  Object.assign(state.player, point);
}

async function giver(account, questId) {
  const actor = account.join.worldState.enemies.find(row => row.traderQuests?.includes(questId));
  assert(actor, `${questId}: actual authored giver is absent from ${account.join.locationId}`);
  assert(Math.hypot(account.join.self.x - actor.x, account.join.self.z - actor.z) <= 5.2,
    `${questId}: saved approach is outside actual giver range`);
  const focused = await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: actor.id, active: true });
  assert(focused.ok, `${questId}: actual NPC dialogue/line of sight denied: ${focused.error}`);
  return actor;
}

async function action(account, actor, questId, name, requestId) {
  return h.socketAck(account.socket, 'npcQuestAction', { enemyId: actor.id, questId, action: name, requestId });
}

async function completeOnce(account, actor, questId) {
  const before = (await h.socketAck(account.socket, 'state', { profileOnly: true })).self;
  const requestId = `legacy_complete_${questId}`;
  const completed = await action(account, actor, questId, 'complete', requestId);
  assert(completed.ok, `${questId}: ${completed.error}`);
  assert.equal(completed.self.npcQuests[questId], 'done');
  assert(completed.reward.xp > 0 && completed.reward.requestedSilver > 0, `${questId}: reward missing`);
  for (const [id, count] of Object.entries(quests[questId].requirements.items || {}))
    assert.equal(qty(completed.self, id), qty(before, id) - count, `${questId}: wrong ${id} consumption`);
  const paid = read('saves.json');
  assert.equal(paid.rewardSettlements[account.characterId][`npcQuest:${questId}`].sequence, 1);
  const balance = completed.self.account.marks;
  const replay = await action(account, actor, questId, 'complete', requestId);
  assert(replay.ok && replay.self.account.marks === balance, `${questId}: same request replay changed marks`);
  const duplicate = await action(account, actor, questId, 'complete', `${requestId}_new`);
  assert.equal(duplicate.ok, false, `${questId}: a new request completed the quest twice`);
  assert.equal(duplicate.self.account.marks, balance);
  assert.deepEqual(duplicate.self.inventory, completed.self.inventory, `${questId}: replay consumed more items`);
  console.log(`PASS ${questId}: actual giver dialogue, item/event condition, durable reward and duplicate denial`);
}

async function main() {
  try {
    assert.equal((await h.startServer()).ok, true);
    for (let index = 0; index < cases.length; index++) {
      const fixture = cases[index];
      const account = accounts[fixture.city] = await h.registerAccount(`legacy${index}`, Date.now().toString(36));
      account.name = ['Припасы', 'Пресс', 'Контур'][index];
      await h.connectAndJoin(account);
      h.closeSocket(account);
    }
    await disconnect();
    const users = read('users.json'), store = read('saves.json');
    for (const fixture of cases) {
      const account = accounts[fixture.city];
      const definition = walk.cityDefinition(fixture.city);
      const row = definition.objects.find(object => object.id === fixture.objectId);
      assert(row, `${fixture.questId}: authored NPC placement missing`);
      fixture.point = beside(definition, row);
      h.seedCharacterState(account, { locationId: fixture.city, spawnX: fixture.point.x, spawnZ: fixture.point.z,
        level: 50, special: { str: 10, per: 6, end: 6, cha: 5, int: 10, agi: 7, luck: 5 },
        skillRanks: { science: 100, repair: 100 },
        carriedItems: Object.entries(quests[fixture.questId].requirements.items).map(([id, count]) => ({ id, qty: count }))
      }, users, store);
      const state = stateOf(store, users, account);
      state.kromkaOnboarding = { phase: 'complete', tutorialCompleted: true, missionCompleted: true,
        completedTutorialSteps: onboarding.tutorial.steps.map(step => step.id),
        completedMissionSteps: onboarding.firstMission.steps.map(step => step.id) };
      state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
      users.users[account.login].kromkaTutorialCompletedAt = Date.now() - 1000;
    }
    write('users.json', users); write('saves.json', store);
    await h.startServer();
    for (const fixture of cases) {
      const account = accounts[fixture.city];
      await h.connectAndJoin(account);
      const actor = await giver(account, fixture.questId);
      if (fixture.city === 'settlement') assert(actor.kromkaQuestIds.includes('campaign_ch2_right_to_ruins'),
        'Restoring Versta legacy errands removed her story quests');
      if (fixture.city === 'relayStation') assert.equal(actor.service, 'repair', 'Relay quest replaced the existing repair service');
      assert.equal((await action(account, { id: 'not_a_giver' }, fixture.questId, 'accept', `wrong_${fixture.questId}`)).ok, false);
      assert((await action(account, actor, fixture.questId, 'accept', `accept_${fixture.questId}`)).ok);
      await completeOnce(account, actor, fixture.questId);
      if (fixture.city === 'settlement') {
        const accepted = await action(account, actor, 'klimTerminal', 'accept', 'accept_klimTerminal');
        assert(accepted.ok && accepted.self.npcQuests.klimTerminal === 'active', 'Supplies did not unlock the terminal chain');
        assert.equal((await action(account, actor, 'klimTerminal', 'complete', 'premature_terminal')).ok, false);
      }
    }
    await disconnect();
    const wasteland = require('../data/locations/wasteland.json');
    const terminalRow = wasteland.containers.find(row => row.id === 'wasteland_cache_3');
    const terminalPoint = { x: (terminalRow.tx - wasteland.map.width / 4 + .5) * 2,
      z: (terminalRow.tz - wasteland.map.depth / 4 + .5) * 2 };
    const terminalStore = read('saves.json');
    place(stateOf(terminalStore, users, accounts.settlement), 'wasteland', beside(wasteland, terminalRow, terminalPoint));
    write('saves.json', terminalStore);
    await h.startServer(); await h.connectAndJoin(accounts.settlement);
    assert.equal(accounts.settlement.join.self.npcQuests.klimTerminal, 'active', 'Restart lost active terminal quest');
    const terminal = accounts.settlement.join.worldState.containers.find(row => row.defId === terminalRow.id);
    assert(terminal?.terminalLocked, 'Actual authored quest terminal was not spawned');
    let hacked;
    for (let attempt = 0; attempt < 12; attempt++) {
      hacked = await h.socketAck(accounts.settlement.socket, 'hackTerminal', { id: terminal.id });
      if (hacked.ok && hacked.success) break;
      assert(hacked.ok || hacked.cooldown, JSON.stringify(hacked));
      await wait(Math.max(800, Number(hacked.cooldownUntil || 0) - Date.now() + 80));
    }
    assert(hacked.ok && hacked.success && hacked.self.npcQuests.klimTerminalHacked,
      `Actual terminal did not record quest proof: ${JSON.stringify(hacked)}`);
    await disconnect();
    const proofStore = read('saves.json');
    const verstaState = stateOf(proofStore, users, accounts.settlement);
    assert.equal(verstaState.npcQuests.klimTerminalHacked, true, 'Terminal proof was not saved');
    place(verstaState, 'settlement', cases[0].point); write('saves.json', proofStore);
    await h.startServer(); await h.connectAndJoin(accounts.settlement);
    assert.equal(accounts.settlement.join.self.npcQuests.klimTerminalHacked, true);
    await completeOnce(accounts.settlement, await giver(accounts.settlement, 'klimTerminal'), 'klimTerminal');
    await disconnect();
    const paidStore = read('saves.json');
    const balances = Object.fromEntries(cases.map(({ city }) => [city, paidStore.accounts[users.users[accounts[city].login].id].marks]));
    await h.startServer();
    for (const { city, questId } of cases) {
      const account = accounts[city]; await h.connectAndJoin(account);
      assert.equal(account.join.self.npcQuests[questId], 'done', `${questId}: completion lost on process restart`);
      assert.equal(account.join.self.account.marks, balances[city]);
      const actor = await giver(account, questId);
      assert.equal((await action(account, actor, questId, 'complete', `restart_${questId}`)).ok, false);
    }
    assert.equal(accounts.settlement.join.self.npcQuests.klimTerminal, 'done');
    console.log('Legacy quest network PASS: /health + Socket.IO; all4 authored quests, actual NPCs and terminal, preserved service/story quests, saved chain and once-only rewards.');
  } finally {
    await disconnect(); h.cleanupSync();
  }
}
main().catch(error => { console.error(error.stack || error); console.error(h.serverLogs().slice(-2500)); process.exitCode = 1; });
