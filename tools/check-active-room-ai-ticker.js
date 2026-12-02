'use strict';
const assert=require('node:assert/strict');
const {createActiveRoomAiTicker}=require('../src/server/active-room-ai-ticker');
(async()=>{
  let now=100000,scheduled,closed=false,yields=0;
  const rooms=new Map(Array.from({length:197},(_,i)=>['zone'+i,{id:'zone'+i,sockets:new Set(['p'+i]),distance:0}]));
  const live=new Set(Array.from({length:197},(_,i)=>'p'+i)),counts=new Map();
  const ai=createActiveRoomAiTicker({rooms,isLive:id=>live.has(id),clock:()=>now,
    run:(room,dt)=>{counts.set(room.id,(counts.get(room.id)||0)+1);room.distance+=dt*2;},
    tickerOptions:{schedule:fn=>{scheduled=fn;return 1;},cancel:()=>closed=true,now:()=>now,
      defer:fn=>{yields++;setImmediate(fn);}}});
  assert.equal(typeof scheduled,'function');
  for(let step=0;step<201;step++){await ai.tick();now+=50;}
  assert.equal(counts.size,197,'Some occupied rooms never received AI');
  for(const room of rooms.values()) {
    assert(counts.get(room.id)>=49,'A global room cap slowed AI: '+room.id);
    assert(room.distance>=19.5&&room.distance<=20.5,'NPC movement speed changed with room population');
  }
  const stats=ai.metrics();assert.equal(stats.activeRooms,197);assert(stats.minUpdates>=49);
  assert(stats.maxLastIntervalMs<=200);assert(stats.oldestUpdateAgeMs<=200);assert.equal(stats.failures,0);
  const oldRoom=rooms.get('zone0'),oldDistance=oldRoom.distance,before=counts.get('zone0');live.delete('p0');
  for(let i=0;i<10;i++){now+=50;await ai.tick();}
  assert.equal(counts.get('zone0'),before,'Empty/disconnected room still received active AI');
  rooms.set('zone0',{id:'zone0',sockets:new Set(['new']),distance:0});live.add('new');
  for(let i=0;i<6;i++){now+=50;await ai.tick();}
  assert(counts.get('zone0')>before);assert.equal(oldRoom.distance,oldDistance);
  ai.close();assert(closed);
  const stopped=counts.get('zone0');await ai.tick();assert.equal(counts.get('zone0'),stopped);
  // A heavy callback must yield between whole rooms, and a later room must
  // remain current/live after that yield. No partial room mutation is exposed.
  const slowRooms=new Map(Array.from({length:10},(_,i)=>['r'+i,{id:'r'+i,sockets:new Set(['s'])}]));
  let passes=0,removed=false;const lastRoom=slowRooms.get('r9'),visited=new Set();
  const slow=createActiveRoomAiTicker({rooms:slowRooms,isLive:()=>true,clock:()=>now,
    run:room=>{now+=4;passes++;visited.add(room);},tickerOptions:{schedule:()=>1,cancel(){},now:()=>now,
      defer:fn=>{yields++;if(!removed){slowRooms.delete('r9');removed=true;}setImmediate(fn);}}});
  await slow.tick();now+=250;await slow.tick();assert(passes>1);assert(yields>0);
  assert(!visited.has(lastRoom),'A removed room was updated after a cooperative yield');
  slow.close();
  console.log('Active room AI PASS: all 197 occupied rooms retain 5 Hz and NPC speed, independent phases, disconnect/replacement, cooperative yields and close.');
})().catch(e=>{console.error(e);process.exitCode=1;});
