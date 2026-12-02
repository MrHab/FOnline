'use strict';
const assert=require('node:assert/strict');const h=require('./check-combat-runtime');const accounts={};
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function main(){
 await h.bootstrapCharacters(accounts);await h.startServer();
 const modern=accounts.target,other=accounts.cadence,legacy=accounts.strictAp,outside=accounts.trade;
 for(const [a,version]of [[modern,1],[other,1],[legacy,0],[outside,1]])await h.connectAndJoin(a,{enemyFrameVersion:1,playerFrameVersion:1,playerSnapshotVersion:version});
 assert.equal(modern.join.roomId,legacy.join.roomId);assert.notEqual(modern.join.roomId,outside.join.roomId);
 const events=new Map();for(const a of [modern,legacy,outside]){const e={vitals:[],snapshots:[]};events.set(a,e);
 a.socket.on('playerVitals',p=>e.vitals.push(p));a.socket.on('snapshot',p=>e.snapshots.push(p));}
 await delay(1300);for(const e of events.values()){e.vitals.length=0;e.snapshots.length=0;}
 await delay(2300);
 const m=events.get(modern),l=events.get(legacy),o=events.get(outside);
 assert(m.vitals.length>=2,'Missing compact periodic vitals');assert(l.snapshots.length>=2,'Legacy snapshots disappeared');assert.equal(l.vitals.length,0);
 assert(m.vitals.every(f=>f.players.some(r=>r[0]===modern.socket.id)&&f.players.some(r=>r[0]===other.socket.id)));
 assert(!m.snapshots.some(f=>f.players.some(p=>p.id===other.socket.id)),'Unchanged appearance re-sent every second');
 assert(!o.vitals.some(f=>f.players.some(r=>r[0]===modern.socket.id)),'Cross-room status leak');
 const before=l.snapshots.at(-1).players.find(p=>p.id===modern.socket.id),row=m.vitals.at(-1).players.find(p=>p[0]===modern.socket.id);
 assert.deepEqual(row.slice(0,3),[before.id,before.hp,before.maxHp]);assert.equal(row[4],before.maxAp);
 const changed=await h.socketAck(other.socket,'equipmentAction',{requestId:'status-presentation-change',
   expectedRevision:other.equipmentRevision||0,slot:'weapon',itemRuntimeId:''});
 assert(changed.ok,changed.error);
 await delay(1300);
 assert(m.snapshots.some(f=>f.players.some(p=>p.id===other.socket.id&&p.weapon==='fists')),'Authoritative equipment change did not reach the modern client');
 assert(l.snapshots.some(f=>f.players.some(p=>p.id===other.socket.id&&p.weapon==='fists')),'Legacy equipment change disappeared');
 const health=JSON.parse((await h.request('/health')).body);assert(health.ok);
 console.log('Player status network OK: actual Socket.IO and /health, absolute self/remote vitals, unchanged model suppression, legacy and room isolation.');
}
main().catch(e=>{console.error(e);console.error(h.serverLogs().slice(-2500));process.exitCode=1;})
 .finally(async()=>{for(const a of Object.values(accounts))h.closeSocket(a);await h.stopServer();h.cleanupSync();});
