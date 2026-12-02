'use strict';
const assert = require('node:assert/strict');
const { PlayerMovementFrames, movementFrameRow } = require('../src/server/player-movement-frames');
const fs = require('node:fs');
const vm = require('node:vm');
const frames = new PlayerMovementFrames(), emitted = [];
const actors = Array.from({ length: 200 }, (_, i) => ({ id: `p${i}`, roomId: 'room',
  movementSeq: 1, x: i, z: -2, vx: 1, vz: 0, angle: .123456, moving: true, crouching: false }));
const current = new Set(actors);
for (let i = 0; i < 40; i++) for (const p of actors) { p.movementSeq++; p.x += .01; frames.queue(p); }
assert.equal(frames.pending.get('room').size, 200, 'Ingress cannot accumulate 8000 obsolete transforms');
actors[0].roomId = 'other'; frames.queue(actors[0]);
actors[1].dead = true; current.delete(actors[2]);
actors[3].moving = false; actors[3].crouching = true; actors[3].turning = true;
frames.flush(p => current.has(p), (roomId, players) => emitted.push({ roomId, players }));
assert.deepEqual(emitted.map(row => [row.roomId, row.players.length]), [['room', 197], ['other', 1]]);
const row = emitted[0].players.find(row => row[0] === 'p3');
assert.deepEqual(row, ['p3', 41, 3.4, -2, 1, 0, .1235, 6]);
assert(!emitted[0].players.some(row => ['p0', 'p1', 'p2'].includes(row[0])), 'Left/dead/disconnected actors leaked');
assert.equal(frames.pending.size, 0);
frames.flush(() => true, () => assert.fail('An idle room emitted another frame'));
// Dropping an entire earlier frame still leaves the next absolute row usable.
actors[4].movementSeq = 99; actors[4].x = 12.5; frames.queue(actors[4]);
frames.flush(() => true, (_, players) => assert.deepEqual(players[0].slice(0, 4), ['p4', 99, 12.5, -2]));
actors[5].movementSeq=100; actors[6].movementSeq=102;
frames.queue(actors[5]); frames.queue(actors[6]);
assert.equal(frames.discardThrough('other',[['p5',100]]),0,'Reliable delivery in another room erased motion');
assert.equal(frames.discardThrough('room',[['p5',100],['p6',101]]),1);
frames.flush(()=>true,(_,rows)=>assert.deepEqual(rows.map(row=>[row[0],row[1]]),[['p6',102]],'A newer motion was erased with the delivered row'));
// Exercise the actual server transport choice, not just a payload flag.
const source = fs.readFileSync(require('node:path').join(__dirname, '../server.js'), 'utf8');
const productionFunction = name => {
  const start=source.indexOf('\nfunction '+name+'(');
  return source.slice(start+1,source.indexOf('\n}',start)+2);
};
const movementContext=vm.createContext({PLAYER_SPEED:5.5,
  clamp:(n,min,max)=>Math.max(min,Math.min(max,n))});
vm.runInContext(productionFunction('clampPlayerVelocity')+'\n'+productionFunction('publicPlayerMovement'),movementContext);
for(const vx of [0,-0,.0005,-.0005,1.234567,100,-100,Infinity,NaN,'4.2',null]) {
  for(const speed of [undefined,0,18]) for(let flags=0;flags<8;flags++) {
    const p={id:'parity',movementSeq:91,x:1.2345,z:-2.3455,vx,vz:vx,angle:-.12345,
      moving:!!(flags&1),crouching:!!(flags&2),turning:!!(flags&4),mountedVehicle:{speed}};
    const legacy=movementContext.publicPlayerMovement(p);
    assert.deepEqual(movementFrameRow(p,movementContext.clampPlayerVelocity),
      [legacy.id,legacy.seq,legacy.x,legacy.z,legacy.vx,legacy.vz,legacy.angle,flags],
      'Direct row changed movement rounding, flags or pedestrian/vehicle speed limits');
  }
}
const start = source.indexOf('\nfunction serverFlushPlayerMovementFrames(');
const body = source.slice(start + 1, source.indexOf('\n}', start) + 2);
const viewers = new Map(Array.from({length:200},(_,i)=>[`v${i}`,{id:`v${i}`,roomId:'room',playerFrameVersion:1}]));
const owner = Object.assign(viewers.get('v0'), {movementSeq:13,x:1,z:2,vx:0,vz:0,angle:.5,moving:false,crouching:true});
viewers.set('legacy',{roomId:'room',playerFrameVersion:0});viewers.set('elsewhere',{roomId:'other',playerFrameVersion:1});
const deliveries = [];
const runtime = vm.createContext({Date,players:viewers,rooms:new Map([['room',{sockets:new Set(viewers.keys())}]]),
  movementFrameRow,clampPlayerVelocity:movementContext.clampPlayerVelocity,
  playerMovementInterest:new (require('../src/server/player-movement-interest').PlayerMovementInterest)({enabled:false}),
  playerFrameBinary:require('../src/server/player-frame-binary'),playerFrameBinaryMetrics:{frames:0,rows:0,bytes:0,fanoutBytes:0,fallbacks:0},
  playerMovementFrames:frames,
  playerFrameCompression:new (require('../src/server/player-frame-compression').PlayerFrameCompression)(),
  socketIsLive:()=>true,publicPlayerMovement:p=>({...p,seq:p.movementSeq}),
  realtimeNetworkMetrics:{playerFrameEmits:0,playerFrameReliableEmits:0,playerFrameFanoutDeliveries:0,playerFrameRows:0,playerFrameRowsAvoided:0},
  io:{to:ids=>({emit:(event,payload)=>deliveries.push({ids:[...ids],event,payload,reliable:true}),
    volatile:{emit:(event,payload)=>deliveries.push({ids:[...ids],event,payload,reliable:false})}})} });
vm.runInContext(body,runtime);
frames.queue(owner);
for(const reliable of [true,false]){const queue=new PlayerMovementFrames();queue.queue(owner);runtime.serverFlushPlayerMovementFrames(queue,reliable);}
assert.equal(frames.pending.size,0,'The actual reliable server path left the same motion queued');
assert.equal(runtime.realtimeNetworkMetrics.playerFrameRowsAvoided,1);
assert.deepEqual(deliveries.map(row=>row.reliable),[true,false]);
for(const delivery of deliveries){assert.equal(delivery.ids.length,200);assert(!delivery.ids.includes('legacy')&&!delivery.ids.includes('elsewhere'));assert.equal(delivery.payload.players[0][7],2);}
// Both negotiated variants carry the identical frame and transport reliability.
deliveries.length=0;
const mixed=new PlayerMovementFrames();
for(let i=0;i<200;i++){
 const p=viewers.get('v'+i);
 Object.assign(p,{movementSeq:14,x:i*.123,z:-i*.234,vx:.3,vz:0,angle:.5,moving:true,crouching:false});
 if(i>=100)p.playerFrameCompressionVersion=1;
 mixed.queue(p);
}
runtime.serverFlushPlayerMovementFrames(mixed,true);
assert.equal(deliveries.length,2);assert(deliveries.every(d=>d.reliable&&d.ids.length===100));
const plain=deliveries.find(d=>d.payload.players),compressed=deliveries.find(d=>d.payload.playersGzip);
assert(plain&&compressed);assert(plain.ids.every(id=>!viewers.get(id).playerFrameCompressionVersion));
assert(compressed.ids.every(id=>viewers.get(id).playerFrameCompressionVersion===1));
assert.equal(plain.payload.t,compressed.payload.t);
assert.deepEqual(require('./lib/player-frame-decoder').playerFrameRows(compressed.payload),JSON.parse(JSON.stringify(plain.payload.players)));
const channels=require('../src/server/zone-channels');
assert.equal(channels.pickChannel({zoneId:'z',occupancy:id=>id==='z'?199:0}),'z');
assert.equal(channels.pickChannel({zoneId:'z',occupancy:id=>id==='z'?200:0}),'z#ch2');
assert.equal(channels.pickChannel({zoneId:'z',cap:2,occupancy:id=>id==='z'?2:0}),'z#ch2');
console.log('Player movement frames OK: 200 actors, coalescing, absolute recovery, flags and room/death/disconnect isolation.');
