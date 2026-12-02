'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const h = require('./check-combat-runtime');
const accounts = {};
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const taskId = 'reward_group_network', locationId = 'groupRewardArena';
const eventId = crypto.createHash('sha256').update(`worldTask:${taskId}`).digest('hex');

async function main() {
  try {
    await h.startServer();
    for (const [role, name] of [['first', 'Первый'], ['second', 'Второй'], ['idle', 'Зритель']]) {
      const account = accounts[role] = await h.registerAccount('group' + role, Date.now().toString(36));
      account.name = name; await h.connectAndJoin(account); h.closeSocket(account);
    }
    await wait(200); await h.stopServer();
    fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
    fs.writeFileSync(path.join(h.DATA_DIR, 'locations', locationId + '.json'), JSON.stringify({
      id: locationId, name: 'Group reward fixture', safe: true, pvpMode: 'peaceful',
      enemyCap: 0, spawnCount: 0, noRespawn: true, map: { width: 40, depth: 40, origin: 'center' },
      ground: { preset: 'dryDirt' }, spawn: { x: 0, z: 0 }, objects: [] }));
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const savePath = path.join(h.DATA_DIR, 'saves.json');
    const saves = JSON.parse(fs.readFileSync(savePath));
    const userIds = {};
    for (const [role, account] of Object.entries(accounts)) {
      userIds[role] = users.users[account.login].id;
      h.seedCharacterState(account, { locationId, spawnX: 0, spawnZ: 0,
        special: { str: 5, per: 6, end: 6, cha: 5, int: 6, agi: 7, luck: 5 } }, users, saves);
      saves.characters[userIds[role]][account.characterId].state.worldTaskAccepted = [taskId];
      saves.characters[userIds[role]][account.characterId].state.worldTaskRewardClaims = [];
      saves.accounts[userIds[role]].marks = 1000;
      saves.accounts[userIds[role]].premiumUntil = role === 'second' ? Date.now() + 3600000 : 0;
    }
    fs.writeFileSync(savePath, JSON.stringify(saves));
    const globalMap = JSON.parse(fs.readFileSync(path.resolve('data/global-map.json')));
    const sim = createWastelandSimulation({ stateFile: path.join(h.DATA_DIR, 'wasteland-sim.json'),
      getGlobalMap: () => globalMap, sharedRewardMarket: true });
    const completedAt = Date.now() - 60000;
    sim.state().worldTasks.push({ id: taskId, key: taskId, type: 'deliver_supplies', status: 'completed',
      title: 'Reward fixture', createdHour: sim.state().worldHour, expiresHour: sim.state().worldHour + 100,
      completedAt, reward: { caps: 100, xp: 90, reputation: 0 }, details: {
        rewardCharacterIds: Object.values(accounts).map(account => account.characterId),
        rewardEconomy: { version: 1, eventId, taskId, now: completedAt, tier: 1, mode: 'peaceful',
          baseMarks: 100, baseXp: 90, participants: [
            { id: accounts.first.characterId, userId: userIds.first, contribution: 2, marksMultiplier: 1.5, xpMultiplier: 1.5 },
            { id: accounts.second.characterId, userId: userIds.second, contribution: 1, marksMultiplier: 1, xpMultiplier: 1 }] } } });
    sim.save(true);
    await h.startServer(); await h.connectAndJoin(accounts.first); await h.connectAndJoin(accounts.idle);
    const fundingBefore = JSON.parse(fs.readFileSync(savePath)).blackMarket.metrics.funded;
    const request = { requestId: 'group_claim_first', action: 'claim', taskId };
    const first = await h.socketAck(accounts.first.socket, 'worldTaskAction', request);
    assert.equal(first.ok, true, first.error);
    assert.equal(first.reward.caps, 79); assert.equal(first.reward.xp, 90);
    const idle = await h.socketAck(accounts.idle.socket, 'worldTaskAction', { requestId: 'group_idle', action: 'claim', taskId });
    assert.equal(idle.ok, false, 'accepted-only participant received a share');
    const after = JSON.parse(fs.readFileSync(savePath));
    assert.equal(after.accounts[userIds.first].marks, 1079);
    assert.equal(after.accounts[userIds.idle].marks, 1000);
    assert.equal(after.blackMarket.metrics.funded - fundingBefore, 20);
    assert.equal(after.activityRewardGroups[eventId].awards[accounts.second.characterId].marks, 27);
    assert.equal(after.blackMarket.metrics.pendingIssued, 27);
    const repeated = await h.socketAck(accounts.first.socket, 'worldTaskAction', request);
    assert.equal(repeated.ok, true, repeated.error);
    Object.values(accounts).forEach(h.closeSocket); await wait(200); await h.stopServer();
    const restart = JSON.parse(fs.readFileSync(savePath));
    // A pruned client-facing claim list must not replace the persistent group ledger.
    restart.characters[userIds.first][accounts.first.characterId].state.worldTaskRewardClaims = [];
    fs.writeFileSync(savePath, JSON.stringify(restart));
    await h.startServer(); await h.connectAndJoin(accounts.second); await h.connectAndJoin(accounts.first);
    const second = await h.socketAck(accounts.second.socket, 'worldTaskAction', {
      requestId: 'group_claim_second', action: 'claim', taskId });
    assert.equal(second.ok, true, second.error);
    assert.equal(second.reward.caps, 27); assert.equal(second.reward.xp, 30);
    const denied = await h.socketAck(accounts.first.socket, 'worldTaskAction', {
      requestId: 'group_claim_first_again', action: 'claim', taskId });
    assert.equal(denied.ok, false);
    const final = JSON.parse(fs.readFileSync(savePath));
    assert.equal(final.accounts[userIds.first].marks, 1079);
    assert.equal(final.accounts[userIds.second].marks, 1027);
    assert.equal(final.blackMarket.metrics.pendingIssued, 0);
    assert.equal(final.blackMarket.metrics.funded - fundingBefore, 20);
    assert.ok(final.activityRewardGroups[eventId].awards[accounts.first.characterId].paidAt > 0);
    assert.ok(final.activityRewardGroups[eventId].awards[accounts.second.characterId].paidAt > 0);
    console.log('World task reward network OK: /health + Socket.IO, frozen mixed-premium group shares, outsider rejection, restart/offline claim and no duplicate funding/payment after claim-list pruning.');
  } finally {
    Object.values(accounts).forEach(h.closeSocket); await wait(100); await h.stopServer(); h.cleanupSync();
  }
}
main().catch(error => { console.error(error.stack); process.exitCode = 1; });
