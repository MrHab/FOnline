'use strict';
const assert = require('node:assert/strict');
const { Worker } = require('node:worker_threads');
const { SharedMovementMailbox } = require('../src/server/shared-movement-mailbox');
const state = seq => ({ seq, x: seq, z: -seq, vx: seq, vz: -seq, angle: seq,
  moving: true, crouching: false, turning: false });
const drain = mailbox => { const slots = []; let slot;
  while ((slot = mailbox.takeChangedSlot()) >= 0) { slots.push(slot); assert(slots.length <= mailbox.capacity); }
  return slots;
};
(async () => {
  const waiting = new SharedMovementMailbox(1), ready = waiting.waitForChanges(waiting.wakeVersion());
  assert(ready.async,'An empty mailbox should register an asynchronous wait');
  const signaler = new Worker(`const {parentPort,workerData}=require('node:worker_threads');
    const {SharedMovementMailbox}=require(workerData.module),m=new SharedMovementMailbox(1,workerData.buffers);
    parentPort.on('message',seq=>{m.writeValues(0,1,0,seq,seq,seq,0,0,0,0,1);parentPort.postMessage(seq);});`,
    {eval:true,workerData:{module:require.resolve('../src/server/shared-movement-mailbox'),buffers:waiting.buffers()}});
  const bounded = async promise => {let timer;try{return await Promise.race([promise,new Promise((_,reject)=>timer=setTimeout(()=>reject(new Error('Lost movement wake')),3000))]);}finally{clearTimeout(timer);}};
  signaler.postMessage(1);await bounded(ready.value);assert.equal(waiting.takeChangedSlot(),0);
  // Writes that arrive after the empty check but before registration must
  // return immediately instead of depending on a notification already sent.
  const version=waiting.wakeVersion();
  waiting.markChanged(0);const raced=waiting.waitForChanges(version);assert.equal(raced.async,false);
  assert.equal(waiting.takeChangedSlot(),0);
  for(let seq=2;seq<=100;seq++) {
    const version=waiting.wakeVersion(),wait=waiting.waitForChanges(version);
    signaler.postMessage(seq);if(wait.async)await bounded(wait.value);
    assert.equal(waiting.takeChangedSlot(),0);assert.equal(waiting.read(0,1,0).data.seq,seq);
  }
  const cancelled=waiting.waitForChanges(waiting.wakeVersion());waiting.cancelWait();await bounded(cancelled.value);
  await signaler.terminate();
  for (const capacity of [1,31,32,33,1023,1024,1025,32768,65536]) {
    const reader = new SharedMovementMailbox(capacity), writer = new SharedMovementMailbox(capacity, reader.buffers());
    assert.equal(reader.takeChangedSlot(), -1);
    const slots = [...new Set([0,Math.min(31,capacity-1),Math.min(1023,capacity-1),capacity-1])];
    for (let seq=1;seq<=10;seq++) for (const slot of slots) writer.write(slot,1,0,seq,state(seq));
    assert.deepEqual(drain(reader).sort((a,b)=>a-b),slots.sort((a,b)=>a-b),'Sparse writes must coalesce without scanning peers');
    const target = {};
    for (const slot of slots) {
      assert.equal(reader.readInto(slot,1,0,0,target),1); assert.equal(target.ordinal,10);
      const previous = target.data;
      writer.write(slot,1,0,11,state(11));
      assert.equal(reader.takeChangedSlot(),slot);
      assert.equal(reader.readInto(slot,1,0,10,target),1);
      assert.equal(previous.seq,10,'Retained event data was overwritten by a later movement');
      assert.notStrictEqual(target.data,previous);
    }
    writer.write(0,1,1,12,state(12)); reader.takeChangedSlot();
    assert.equal(reader.readInto(0,1,0,11,target),0,'Future movement overtook a reliable barrier');
    reader.markChanged(0); assert.equal(reader.takeChangedSlot(),0);
    assert.equal(reader.readInto(0,1,1,11,target),1,'Held movement was lost after the reliable barrier');
    writer.fence(0,2,0); assert.equal(reader.readInto(0,1,1,0,target),0);
    assert.equal(reader.readInto(0,2,0,0,target),0,'Reused slot leaked a previous connection');
    // Busy slot zero cannot prevent a pending last slot from being consumed.
    writer.write(capacity-1,1,0,1,state(1));
    let lastSeen = false;
    for(let i=0;i<capacity+2&&!lastSeen;i++) {
      writer.write(0,2,0,i+1,state(i+1)); lastSeen=reader.takeChangedSlot()===capacity-1;
    }
    assert(lastSeen,'An active early slot starved a later actor');
  }
  const capacity=1057,reader=new SharedMovementMailbox(capacity),seen=new Float64Array(capacity);
  const writer=new Worker(`const {parentPort,workerData}=require('node:worker_threads');
    const {SharedMovementMailbox}=require(workerData.module),m=new SharedMovementMailbox(workerData.capacity,workerData.buffers);
    for(let seq=1;seq<=150;seq++)for(let slot=0;slot<m.capacity;slot++)
      m.writeValues(slot,1,0,seq,seq,seq,-seq,seq,-seq,seq,1);
    parentPort.postMessage('done');`,{eval:true,workerData:{capacity,buffers:reader.buffers(),module:require.resolve('../src/server/shared-movement-mailbox')}});
  let finished=false;writer.once('message',()=>finished=true);let reads=0;const target={};
  const consume=()=>{for(let i=0;i<capacity;i++){
    const slot=reader.takeChangedSlot();if(slot<0)break;
    const result=reader.readInto(slot,1,0,seen[slot],target);
    if(result===-1){reader.markChanged(slot);continue;}if(result===0)continue;
    const p=target.data;assert.equal(p.x,p.seq);assert.equal(p.z,-p.seq);assert.equal(p.vx,p.seq);
    assert.equal(p.vz,-p.seq);assert.equal(p.angle,p.seq);seen[slot]=target.ordinal;reads++;
  }};
  while(!finished){consume();await new Promise(resolve=>setImmediate(resolve));}
  consume();consume();
  assert(seen.every(seq=>seq===150),'Concurrent final movements were lost');
  assert.equal(reader.takeChangedSlot(),-1);assert(reads>capacity);await writer.terminate();
  console.log(`Shared movement changes PASS: sparse/coalesced updates, 32/1024-bit boundaries, capacity 65536, fairness, barriers, slot reuse, retained data and ${reads} concurrent coherent reads.`);
})().catch(error=>{console.error(error);process.exitCode=1;});
