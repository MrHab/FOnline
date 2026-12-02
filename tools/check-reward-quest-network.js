'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const zoneWalk = require('./lib/zone-walk');
const accounts = {};
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const sum = require('./lib/authoritative-quantity');
const questId = 'rewardFixture', locationId = 'rewardQuestArena';
async function main() {
  try {
    await h.startServer();
    const a = accounts.quest = await h.registerAccount('rewardquest', Date.now().toString(36));
    a.name = 'Квестор'; await h.connectAndJoin(a); h.closeSocket(a);
    await wait(250); await h.stopServer();
    fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
    fs.writeFileSync(path.join(h.DATA_DIR, 'locations', locationId + '.json'), JSON.stringify({
      id: locationId, name: 'Reward quest fixture', safe: true, pvpMode: 'peaceful', enemyCap: 0, spawnCount: 0,
      noRespawn: true, map: { width: 40, depth: 40, origin: 'center' }, ground: { preset: 'dryDirt' },
      spawn: { x: 1, z: 0 }, objects: [{ id: 'reward_giver', model: 'traderNpc', name: 'Заказчик',
        position: { x: 0, y: 0, z: 0 }, entity: { kind: 'npc', role: 'civilian', faction: 'tract_league',
          hostileToPlayer: false, stationary: true, canDialogue: true, quests: [questId],
          equipment: { weapon: 'fists', armor: 'leather' } } }] }));
    fs.writeFileSync(path.join(h.DATA_DIR, 'quests.json'), JSON.stringify({ schema: 'realm.quests.v1', version: 1,
      quests: { [questId]: { id: questId, initialState: 'available', requirements: { items: { ore: 2 } },
        reward: { silver: 100, xp: 100, items: [{ id: 'rifle', qty: 1 }, { id: 'medkit', qty: 2 }] }, unlocks: [] } } }));
    const savesPath = path.join(h.DATA_DIR, 'saves.json');
    const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
    const saves = JSON.parse(fs.readFileSync(savesPath)), userId = users.users[a.login].id;
    h.seedCharacterState(a, { locationId, spawnX: 1, spawnZ: 0,
      special: { str: 5, per: 6, end: 6, cha: 5, int: 6, agi: 7, luck: 5 },
      carriedItems: [{ id: 'ore', qty: 200 }] }, users, saves);
    saves.accounts ||= {}; saves.accounts[userId] = { ...(saves.accounts[userId] || {}),
      marks: 1000, premiumUntil: Date.now() + 3600000 };
    const record = { id: 'ui_rifle_questnetwork_1', baseId: 'rifle', condition: 100,
      loaded: 0, weaponMods: { scope: 'scope_reflex' }, createdAt: Date.now() };
    saves.blackMarket.stock.rifle = [{ c: 100, qty: 1, t: Date.now(), source: 'player', record }];
    fs.writeFileSync(savesPath, JSON.stringify(saves));
    await h.startServer(); await h.connectAndJoin(a);
    const giver = a.join.worldState.enemies.find(row => row.traderQuests?.includes(questId));
    assert.ok(giver, 'authored quest giver was removed with ordinary traders');
    const accepted = await h.socketAck(a.socket, 'npcQuestAction', { requestId: 'quest_accept',
      enemyId: giver.id, action: 'accept', questId });
    assert.ok(accepted.ok, accepted.error);
    const beforeSave = JSON.parse(fs.readFileSync(savesPath));
    const marksBefore = beforeSave.accounts[userId].marks;
    const before = accepted.self;
    const notices = []; a.socket.on('systemNotice', payload => notices.push(payload));
    const request = { requestId: 'quest_complete', enemyId: giver.id, action: 'complete', questId };
    const completed = await h.socketAck(a.socket, 'npcQuestAction', request);
    assert.ok(completed.ok, completed.error);
    const budget = completed.reward.requestedSilver;
    assert.ok(budget >= 100 && budget <= 150, 'existing speech reward bonus became unbounded');
    const funding = Math.floor(budget * .2 + (beforeSave.blackMarket.fundingRemainder || 0) + 1e-9);
    const expectedMarks = Math.floor((budget - funding) * 1.5), expectedGain = Math.floor(budget * 1.5);
    assert.equal(completed.reward.silver, expectedMarks, 'premium payout did not preserve funding share');
    assert.equal(completed.reward.xp, expectedGain, 'premium XP applied more than once');
    let expectedXp = before.xp + expectedGain, expectedLevel = before.level, needed = before.xpNeeded;
    while (expectedXp >= needed && expectedLevel < 200) { expectedXp -= needed; expectedLevel++; needed = Math.floor(needed * 1.45); }
    assert.equal(completed.self.xp, expectedXp); assert.equal(completed.self.level, expectedLevel);
    assert.equal(sum(completed.self, 'ore'), sum(before, 'ore') - 2);
    assert.ok(completed.reward.shelved.some(row => row.id === 'rifle'), 'overloaded quest silently discarded equipment');
    assert.ok(notices.some(row => row.text.includes('полке аукциона')));
    a.socket.emit('systemNotice', { text: 'forged_notice' }); await wait(100);
    assert.ok(!notices.some(row => row.text === 'forged_notice'), 'client injected a system notice');
    const after = JSON.parse(fs.readFileSync(savesPath));
    assert.equal(after.accounts[userId].marks, marksBefore + expectedMarks);
    assert.equal(after.blackMarket.stock.rifle, undefined);
    assert.equal(after.rewardSettlements[a.characterId]['npcQuest:' + questId].sequence, 1);
    const shelf = after.markets.books.settlement.shelves[a.characterId];
    assert.equal(shelf.items.find(row => row.itemId === 'rifle').records[0].id, record.id);
    assert.equal(shelf.items.find(row => row.itemId === 'rifle').records[0].weaponMods.scope, 'scope_reflex');
    const replay = await h.socketAck(a.socket, 'npcQuestAction', request);
    assert.ok(replay.ok, replay.error);
    assert.equal(JSON.parse(fs.readFileSync(savesPath)).accounts[userId].marks, marksBefore + expectedMarks);
    h.closeSocket(a); await wait(250); await h.stopServer();
    const restart = JSON.parse(fs.readFileSync(savesPath));
    const auction = zoneWalk.cityDefinition('settlement').objects.find(row => row.entity?.service === 'auction');
    assert.ok(auction?.position, 'Keys auction placement missing');
    const character = restart.characters[userId][a.characterId].state;
    character.currentLocationId = 'settlement'; character.serverLocationContext = { locationId: 'settlement' };
    character.player.x = auction.position.x + 1; character.player.z = auction.position.z;
    character.inventory.ore = 0; // Release fixture cargo, not a production inventory.
    restart.accounts[userId].premiumUntil = 0;
    fs.writeFileSync(savesPath, JSON.stringify(restart));
    await h.startServer(); await h.connectAndJoin(a);
    const reconnectReplay = await h.socketAck(a.socket, 'npcQuestAction', request);
    assert.ok(reconnectReplay.ok, reconnectReplay.error);
    const claimed = await h.socketAck(a.socket, 'auctionAction', { requestId: 'claim_quest_shelf', action: 'claim' });
    assert.ok(claimed.ok, claimed.error);
    const final = JSON.parse(fs.readFileSync(savesPath));
    assert.equal(final.accounts[userId].marks, marksBefore + expectedMarks, 'reconnect/claim reapplied current premium');
    assert.equal(final.blackMarket.stock.rifle, undefined);
    const runtime = final.characters[userId][a.characterId].state.itemRuntime[record.id];
    assert.ok(runtime && runtime.weaponMods.scope === 'scope_reflex', 'shelf claim lost original weapon modifications');
    console.log('Quest reward network OK: /health + Socket.IO, authoritative completion, premium frozen once, durable marked payout, overflow notice, exact weapon shelf/claim, spoof rejection and restart/replay without another payout.');
  } finally {
    Object.values(accounts).forEach(h.closeSocket); await wait(100); await h.stopServer(); h.cleanupSync();
  }
}
main().catch(error => { console.error(error.stack); console.error(h.serverLogs().slice(-1800)); process.exitCode = 1; });
