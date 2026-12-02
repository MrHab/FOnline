'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const {PlayerStatusFrames}=require('../src/server/player-status-frames');
const clone=v=>JSON.parse(JSON.stringify(v));
const players=Array.from({length:200},(_,i)=>({id:'p'+i,x:i,z:0,angle:0,moving:false,crouching:false,
 hp:100,maxHp:100,ap:50,maxAp:100,dead:false,downed:false,invisible:false,downedUntil:0,gathering:'',
 name:'Player '+i,weapon:'pistol',equipment:{armor:'leather',helmet:'helmet'},appearance:{sex:'male'},
 weaponVisuals:{weapon:{weaponMods:{}}},injuries:{},combatProtection:{ballistic:{protection:.1}},roomId:'room'}));
const cache=new PlayerStatusFrames();assert.equal(cache.build(players).changed.length,200);
players.forEach((p,i)=>{p.x++;p.angle++;p.moving=true;p.crouching=true;p.ap=i*.1;});
let frame=cache.build(players);assert.equal(frame.changed.length,0);assert.equal(frame.rows.length,200);
assert.equal(frame.rows[199][3],19.900000000000002);
players[0].hp=25;players[0].downed=true;players[0].invisible=true;players[0].downedUntil=123;players[0].gathering='wood';
frame=cache.build(players);assert.equal(frame.changed.length,0);assert.deepEqual(frame.rows[0],['p0',25,100,0,100,6,123,'wood']);
for(const mutate of [p=>p.equipment.armor='combatArmor',p=>p.appearance.sex='female',p=>p.injuries.arm=true,
 p=>p.weaponVisuals.weapon.weaponMods.scope=1,p=>p.combatProtection.ballistic.protection=.2,p=>p.futurePublicField='new']){
 mutate(players[0]);assert.deepEqual(cache.build(players).changed.map(p=>p.id),['p0']);assert.equal(cache.build(players).changed.length,0);
}
cache.build(players.slice(1));assert.equal(cache.signatures.size,199);assert.equal(cache.build(players).changed.length,1);
const source=fs.readFileSync(require.resolve('../server'),'utf8');const start=source.indexOf('function serverPublishPlayerSnapshots(');
const end=source.indexOf('\nfunction ',start+1);const sent=[];let encoded=0;
const modern={id:'modern',roomId:'room',playerSnapshotVersion:1},legacy={id:'legacy',roomId:'room'},outside={id:'outside',roomId:'elsewhere',playerSnapshotVersion:1};
const live=new Set(['modern','legacy','outside']);const members=new Set(live);
const runtime=vm.createContext({PlayerStatusFrames,players:new Map([modern,legacy,outside].map(p=>[p.id,p])),
 socketIsLive:id=>live.has(id),publicPlayer:p=>{encoded++;return p;},
 io:{sockets:{adapter:{rooms:new Map([['room',members]])}},to:ids=>({emit:(event,payload)=>sent.push({ids:[...ids],event,payload,reliable:true}),
 volatile:{emit:(event,payload)=>sent.push({ids:[...ids],event,payload,reliable:false})}})}});
vm.runInContext(source.slice(start,end),runtime);const room={locationId:'zone'};
runtime.serverPublishPlayerSnapshots('room',room,players,1);
assert.deepEqual(sent.map(p=>[p.ids[0],p.event,p.reliable,p.payload.players.length]),[
 ['legacy','snapshot',false,200],['modern','snapshot',true,200],['modern','playerVitals',false,200]]);
sent.length=0;runtime.serverPublishPlayerSnapshots('room',room,players,2);
assert.deepEqual(sent.map(p=>[p.ids[0],p.event]),[['legacy','snapshot'],['modern','playerVitals']]);
assert(!sent.some(p=>p.ids.includes('outside')));members.clear();encoded=0;sent.length=0;
runtime.serverPublishPlayerSnapshots('room',room,players,3);assert.equal(sent.length,0);assert.equal(encoded,0);
console.log('Player status frames OK: 200 absolute vitals, presentation changes, mutable nested loadouts, rejoin, reliable delivery, legacy and room isolation.');
