#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const token = 'named-place-lairs-check-0123456789abcdef';
process.env.DEV_API_MODE = 'token';
process.env.DEV_ADMIN_TOKEN = token;
const h = require('./check-combat-runtime');
const { placeInZone } = require('./lib/zone-walk');

const economy = require('../data/kromka/economy.json');
economy.worldModel.dangerEcology = true;
const economyFile = path.join(h.DATA_DIR, 'named-lairs-economy.json');
fs.writeFileSync(economyFile, JSON.stringify(economy));
process.env.KROMKA_ECONOMY_FILE = economyFile;

const cases = [
  { role: 'target', locationId: 'geckoCanyon', speciesId: 'listener_pack', zoneId: 'z_16_04', sx: 16, sy: 4 },
  { role: 'persistence', locationId: 'radscorpionNest', speciesId: 'rykhlyak_herd', zoneId: 'z_14_01', sx: 14, sy: 1 }
];
const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

(async () => {
  await h.bootstrapCharacters(accounts);
  const users=JSON.parse(fs.readFileSync(path.join(h.DATA_DIR,'users.json')));
  const saves=JSON.parse(fs.readFileSync(path.join(h.DATA_DIR,'saves.json')));
  for(const row of cases)h.seedCharacterState(accounts[row.role],{
    level:50,special:{str:5,per:5,end:10,cha:5,int:5,agi:5,luck:5},
    locationId:row.locationId,spawnX:-18,spawnZ:-28
  },users,saves);
  fs.writeFileSync(path.join(h.DATA_DIR,'saves.json'),JSON.stringify(saves));
  for (const row of cases) placeInZone(h, accounts, row.role, row.locationId, { x: -18, z: -28 });
  await h.startServer();
  try {
    assert.equal((await (await fetch(`${h.baseUrl()}/health`)).json()).ok, true);
    for (const row of cases) {
      const { join } = await h.connectAndJoin(accounts[row.role]);
      assert.equal(join.worldState?.locationId, row.locationId);
      const definition=(await (await fetch(`${h.baseUrl()}/api/locations/${row.locationId}`)).json()).location;
      const authored=require('../data/kromka/open-world-alife.json').lairAnchors.find(a=>a.locationId===row.locationId);
      const visible=definition.alifeLairs.find(a=>a.id===authored.id);
      assert.deepEqual([visible.tx,visible.tz,visible.speciesId],[authored.tx,authored.tz,row.speciesId], 'named scenes receive the native lair definition');
      let group = null;
      let nearby = [];
      const allGuardsPresent = candidate => candidate?.actors?.length >= 2 && candidate.actors.length === candidate.members.length;
      // These lairs place guards one at a time through the authored entrance.
      const emergenceDeadline = Date.now() + 60000;
      while (Date.now() < emergenceDeadline) {
        const response = await fetch(`${h.baseUrl()}/api/dev/danger-ecology?sx=${row.sx}&sy=${row.sy}&radius=0`,
          { headers: { 'x-dev-token': token } });
        const state = await response.json();
        nearby = state.near;
        group = state.near.find(item => item.lairId === `lair_${row.locationId}_0`);
        if (allGuardsPresent(group)) break;
        await delay(500);
      }
      if(!(allGuardsPresent(group) && group.speciesId === row.speciesId)){
        const current=await h.socketAck(accounts[row.role].socket,'requestWorldState',{reason:'named-lair-diagnostic'});
        console.error('Named lair diagnostic '+JSON.stringify({case:row,group,nearby,initialRoom:join.worldState?.roomId,current:current.state?.players?.map(p=>({id:p.id,hp:p.hp,dead:p.dead,x:p.x,z:p.z})),enemies:current.state?.enemies?.map(p=>({id:p.id,hp:p.hp,dead:p.dead,x:p.x,z:p.z,aiState:p.aiState,name:p.name,faction:p.faction,creatureTypeId:p.creatureTypeId,siteId:p.siteId}))}));
      }
      assert(allGuardsPresent(group) && group.speciesId === row.speciesId,
        `${row.locationId}: all members of the correct guard group appear in the named place`);
      assert(group.actors.every(actor => actor.roomId.includes(row.locationId)
        && Math.hypot(actor.x - 1, actor.z - 9) <= 15),
      `${row.locationId}: guards stay near their visible nest`);
      const snapshot=await h.socketAck(accounts[row.role].socket,'requestWorldState',{reason:'named-lair-residents'});
      const residents=(snapshot.state.enemies||[]).filter(enemy=>enemy.hp>0&&!enemy.dead);
      const species=require('../data/kromka/danger-ecology.json').species.find(s=>s.id===row.speciesId);
      assert(residents.length>group.actors.length, 'the elder and its escort coexist with the fixed guards');
      assert(residents.every(enemy=>enemy.creatureTypeId===species.members[0].type&&enemy.faction===species.faction),
        `${row.locationId}: elder, escort and fixed guards share the native species and faction`);
      assert(nearby.filter(item => item.actors.some(actor => actor.roomId.includes(row.locationId)))
        .every(item => item.lairId === group.lairId),
      `${row.locationId}: sector groups do not materialize in a closed place`);
      const site = join.worldState?.alife?.sites?.find(item => item.id === group.lairId);
      assert(site && site.speciesId === row.speciesId,
        `${row.locationId}: its own lair is visible in the local map payload`);
      const world = await (await fetch(`${h.baseUrl()}/api/world-map`)).json();
      const marker = world.map?.zones?.find(zone => zone.id === row.zoneId)?.alifeSites
        ?.find(item => item.id === group.lairId);
      assert(marker && marker.kind === 'lair' && marker.speciesId === row.speciesId,
        `${row.locationId}: the den icon appears at its named place on the world map`);
      const clearedAt = Date.now();
      const kill = await (await fetch(`${h.baseUrl()}/api/dev/danger-ecology/kill`, {
        method: 'POST', headers: { 'content-type': 'application/json', 'x-dev-token': token },
        body: JSON.stringify({ groupId: group.id, count: 12, roomId: group.actors[0].roomId })
      })).json();
      assert(kill.ok && kill.state === 'destroyed', `${row.locationId}: clearing the guards destroys their lair ${JSON.stringify(kill)}`);
      let cleared = null;
      for (let attempt = 0; attempt < 30; attempt += 1) {
        const saved = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'danger-ecology.json'), 'utf8'));
        cleared = saved.lairs.find(item => item.id === group.lairId);
        if (cleared?.destroyedAt) break;
        await delay(300);
      }
      assert(cleared && cleared.refillAt - clearedAt >= 4 * 60 * 1000
        && cleared.refillAt - clearedAt <= 6 * 60 * 1000 && cleared.loot.length,
      `${row.locationId}: destruction creates a searchable reward and five-minute cooldown ${JSON.stringify(cleared)}`);
    }
    console.log('PASS named listener and rykhlyak dens spawn locally and appear on both maps');
  } finally {
    for (const row of cases) h.closeSocket(accounts[row.role]);
    await h.stopServer();
    h.cleanupSync();
  }
})().catch(async error => {
  console.error(error);
  console.error(h.serverLogs().slice(-3000));
  await h.stopServer();
  h.cleanupSync();
  process.exitCode = 1;
});
