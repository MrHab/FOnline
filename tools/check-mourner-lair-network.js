'use strict';
const fs = require('node:fs'), path = require('node:path'), assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const { placeInZone } = require('./lib/zone-walk');
const root = path.resolve(__dirname, '..');
const selectedId = process.argv.find(arg => arg.startsWith('--species='))?.slice(10) || 'mourner_flock';
assert(require('../src/server/lair-presentation').definition(selectedId), 'Unknown lair species');
const token = 'mourner-lair-disposable-check-only';
process.env.DEV_API_MODE = 'token'; process.env.DEV_ADMIN_TOKEN = token;
const read = p => JSON.parse(fs.readFileSync(p,'utf8'));
const economy = read(path.join(root,'data/kromka/economy.json'));
economy.worldModel.dangerEcology = true;
const ecology = read(path.join(root,'data/kromka/danger-ecology.json'));
const regions = require('../data/kromka/zone-graph.json').zones.map(row => row.region);
for (const species of ecology.species) {
  if (species.id === selectedId) {
    species.members.forEach((member,index)=>{member.min=member.max=index===0?5:0;});
    species.habitat = { pve: 1, pvp: 1, pvpFullDrop: 1, pvpBlack: 1 };
    species.regions = Object.fromEntries(regions.map(region => [region, 1]));
  } else species.regions = Object.fromEntries(regions.map(region => [region, 0]));
}
for (const [env,name,value] of [['KROMKA_ECONOMY_FILE','economy',economy],['KROMKA_DANGER_ECOLOGY_FILE','ecology',ecology]]) {
  const file = path.join(h.DATA_DIR,'mourner-lair-'+name+'.json'); fs.writeFileSync(file,JSON.stringify(value)); process.env[env] = file;
}
const graph = read(path.join(root,'data/kromka/zone-graph.json'));
const authored = read(path.join(root,'data/kromka/open-world-alife.json'));
const creature = ecology.species.find(row => row.id === selectedId).members[0].type;
const allowedTiers = require('../data/kromka/tiers.json').enemies.species[creature].tiers;
const zone = graph.zones.find(row => !row.city && allowedTiers.includes(row.difficulty)
  && authored.lairAnchors.some(a => a.locationId === row.id && a.speciesId === selectedId && a.enabled !== false));
assert(zone);
const anchor = authored.lairAnchors.find(row => row.locationId === zone.id && row.speciesId === selectedId && row.enabled !== false);
const accounts = {}, seen = new Map(), delay = ms => new Promise(r=>setTimeout(r,ms));
async function dev(route, body) {
  const response = await fetch(h.baseUrl()+route,{ headers:{'x-dev-token':token,'content-type':'application/json'},
    ...(body ? {method:'POST',body:JSON.stringify(body)} : {}) }); return response.json();
}
(async()=>{
 await h.bootstrapCharacters(accounts);
 placeInZone(h,accounts,'target',zone.id,{x:anchor.x+(anchor.x>0?-32:32),z:anchor.z+(anchor.z>0?-20:20)});
 await h.startServer(); assert.equal((await h.request('/health')).statusCode,200);
 await h.connectAndJoin(accounts.target);
 const end=Date.now()+42000; let group;
 while(Date.now()<end){
  const state=await h.socketAck(accounts.target.socket,'requestWorldState',{reason:'mournerEntrance'});
  assert(state.ok);
  // Human guards intentionally have no creatureTypeId; the fixed site's ID
  // identifies both humanoid and natural inhabitants without conflating sites.
  const candidates=(state.state.enemies||[]).filter(e=>e.siteId===anchor.id);
  for(const actor of candidates)if(!seen.has(actor.id))seen.set(actor.id,{time:Date.now(),x:actor.x,z:actor.z,siteId:actor.siteId});
  if(seen.size>=5)break;
  await delay(200);
 }
 if(seen.size!==5){const diagnostic=await dev(`/api/dev/danger-ecology?sx=${zone.col}&sy=${zone.row}&radius=0`);console.error('Lair spawn diagnostic '+JSON.stringify({species:selectedId,zone:zone.id,anchor,seen:[...seen.values()],groups:diagnostic.near}));}
 assert.equal(seen.size,5,'five guards must emerge through the unblocked entrance');
 const ordered=[...seen.values()].sort((a,b)=>a.time-b.time);
 for(let i=1;i<ordered.length;i++)assert(ordered[i].time-ordered[i-1].time>=600,'guards must not appear simultaneously');
 const near=(await dev(`/api/dev/danger-ecology?sx=${zone.col}&sy=${zone.row}&radius=0`)).near;
 group=near.find(g=>g.lairId===ordered[0].siteId); assert(group?.actors?.length===5);
 const clearedAt=Date.now();
 const result=await dev('/api/dev/danger-ecology/kill',{groupId:group.id,count:12,roomId:group.actors[0].roomId});
 assert(result.ok&&result.state==='destroyed');
 await delay(350);
 const world=await h.socketAck(accounts.target.socket,'requestWorldState',{reason:'clearedWetLair'});
 const site=world.state.alife.sites.find(row=>row.id===group.lairId);
 assert(site&&site.active===false,'cleared lair activity reaches the connected client');
 const saved=read(path.join(h.DATA_DIR,'danger-ecology.json')).lairs.find(row=>row.id===group.lairId);
 assert(saved.refillAt-clearedAt>=295000&&saved.refillAt-clearedAt<=305000,'five-minute recovery retained');
 console.log(selectedId+' lair network PASS: '+zone.id+', health/Socket.IO, five sequential arrivals, cleared state and five-minute recovery');
})().catch(error=>{console.error(error.stack);console.error(h.serverLogs().slice(-1500));process.exitCode=1;})
.finally(async()=>{for(const a of Object.values(accounts))h.closeSocket(a);await h.stopServer();h.cleanupSync();});
