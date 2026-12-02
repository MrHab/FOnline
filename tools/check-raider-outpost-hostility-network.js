#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const { placeInZone } = require('./lib/zone-walk');

const accounts = {};
const outposts = [
  { account: 'target', locationId: 'z_06_10', siteId: 'alife_scrap_outpost', x: 55, z: 50, usualOwner: 'free_artels' },
  { account: 'persistence', locationId: 'z_13_10', siteId: 'alife_relay_outpost', x: 0, z: 122, usualOwner: 'contour' }
];
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

function seedOwners(savesFile, owners) {
  const saves = JSON.parse(fs.readFileSync(savesFile, 'utf8'));
  saves.openWorldAlife = { version: 1, revision: 2, outposts: outposts.map((row, index) => ({
    id: row.siteId, ownerFaction: owners[index], bossAlive: true, garrisonGeneration: 2,
    garrisonDeadSlots: []
  })) };
  fs.writeFileSync(savesFile, JSON.stringify(saves));
}

async function checkOutpost(account, row, expectedOwner, hostile) {
  const { join, socket } = await h.connectAndJoin(account);
  assert.equal(join.self.territoryFaction.factionId, '');
  const site = join.worldState?.alife?.sites?.find(candidate => candidate.id === row.siteId);
  assert.equal(site?.ownerFaction, expectedOwner, `${row.siteId} has the seeded owner`);
  let enemies = join.worldState?.enemies || [];
  socket.on('enemySnapshot', payload => { enemies = payload?.enemies || enemies; });
  for (let i = 0; i < 30 && !enemies.some(candidate => candidate.siteId === row.siteId); i += 1) await delay(200);
  let defenders = enemies.filter(candidate => candidate.siteId === row.siteId);
  assert(defenders.some(candidate => candidate.role === 'boss') && defenders.length >= 2,
    `${row.siteId} materializes its boss and guards`);
  assert(defenders.every(candidate => candidate.hostileToPlayer === hostile),
    `${row.siteId} owner ${expectedOwner} has correct hostility toward a neutral player`);
  if (hostile) {
    for (let i = 0; i < 30 && !defenders.some(candidate => ['chase', 'attack'].includes(candidate.aiState)); i += 1) {
      await delay(200);
      defenders = enemies.filter(candidate => candidate.siteId === row.siteId);
    }
    assert(defenders.some(candidate => ['chase', 'attack'].includes(candidate.aiState)),
      `${row.siteId} raider defenders actively target a nearby neutral player: ${JSON.stringify(defenders.map(candidate => [candidate.name, candidate.aiState]))}`);
  }
}

(async () => {
  const authored = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'data', 'kromka', 'open-world-alife.json'), 'utf8'));
  assert.deepEqual(new Set(outposts.map(row => row.siteId)),
    new Set((authored.outposts || []).map(row => row.id)), 'network scenario covers every authored open-world outpost');
  await h.bootstrapCharacters(accounts);
  for (const row of outposts) placeInZone(h, accounts, row.account, row.locationId, { x: row.x, z: row.z });
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json'), 'utf8'));
  const savesFile = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesFile, 'utf8'));
  const player = saves.characters[users.users[accounts.target.login].id][accounts.target.characterId].state;
  player.territoryFaction = { version: 1, factionId: '', history: [] };
  const neutral = saves.characters[users.users[accounts.persistence.login].id][accounts.persistence.characterId].state;
  neutral.territoryFaction = { version: 1, factionId: '', history: [] };
  fs.writeFileSync(savesFile, JSON.stringify(saves));
  seedOwners(savesFile, ['raiders', 'ash_raiders']);

  try {
    await h.startServer();
    assert.equal((await (await fetch(`${h.baseUrl()}/health`)).json()).ok, true);
    for (const [index, row] of outposts.entries())
      await checkOutpost(accounts[row.account], row, index === 0 ? 'raiders' : 'ash_raiders', true);
    for (const row of outposts) h.closeSocket(accounts[row.account]);
    await h.stopServer();

    seedOwners(savesFile, outposts.map(row => row.usualOwner));
    await h.startServer();
    assert.equal((await (await fetch(`${h.baseUrl()}/health`)).json()).ok, true);
    for (const row of outposts) await checkOutpost(accounts[row.account], row, row.usualOwner, false);
    console.log('PASS raider-held boss and guards are hostile at every authored outpost; non-raider owners remain neutral');
  } finally {
    h.closeSocket(accounts.target);
    h.closeSocket(accounts.persistence);
    await h.stopServer();
    h.cleanupSync();
  }
})().catch(async error => {
  console.error(error);
  console.error(h.serverLogs().slice(-2500));
  await h.stopServer();
  h.cleanupSync();
  process.exitCode = 1;
});
