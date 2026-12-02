'use strict';
const assert=require('node:assert/strict'),{once}=require('node:events');
const {SharedMovementMailbox}=require('../src/server/shared-movement-mailbox');
const {MovementGeometryState}=require('../src/server/movement-geometry-state');
const {MovementGeometrySpeculator}=require('../src/server/movement-geometry-speculator');
const {roomGeometry,geometryMask}=require('../src/server/movement-geometry-kernel');
const terrain=require('./lib/movement-geometry-test-terrain');
const delay=ms=>new Promise(resolve=>setTimeout(resolve,ms));
async function until(predicate){for(let i=0;i<500;i++){if(predicate())return;await delay(10);}throw Error('Geometry worker deadline exceeded');}
async function check(){
 const mailbox=new SharedMovementMailbox(64,undefined,{observe:true});
 const observer=new SharedMovementMailbox(64,mailbox.buffers().observer);
 for(const slot of [0,31,32,63])mailbox.write(slot,1,0,1,{seq:1,x:2,z:3,vx:0,vz:0,angle:0});
 const drain=m=>{const slots=[];let s;while((s=m.takeChangedSlot())>=0)slots.push(s);return slots.sort((a,b)=>a-b);};
 assert.deepEqual(drain(mailbox),[0,31,32,63]);assert.deepEqual(drain(observer),[0,31,32,63]);
 mailbox.write(31,2,4,9,{seq:9,x:4,z:5,vx:0,vz:0,angle:0});
 assert.deepEqual(drain(observer),[31]);assert.deepEqual(drain(mailbox),[31]);
 assert.equal(observer.read(31,1,4),null);assert.equal(observer.read(31,2,3),null);
 assert.equal(observer.read(31,2,4).data.x,4);
 const state=new MovementGeometryState(2);
 state.write(0,7,9,1,2,3,4,5,6,7);
 assert.deepEqual(state.read(0),{generation:7,token:9,a:1,b:2,c:3,d:4,e:5,f:6,g:7});
 Atomics.add(state.control,0,1);assert.equal(state.read(0),null,'Incomplete writer was accepted');Atomics.add(state.control,0,1);
 assert.throws(()=>new MovementGeometryState(0),RangeError);
 const peer={id:'p',slot:3,generation:7},room={},source={room,locationId:'fixture',blockers:[],x:0,z:0,radius:.48,seq:0};
 const workerBox=new SharedMovementMailbox(16,undefined,{observe:true});
 const spec=new MovementGeometrySpeculator(workerBox,id=>id==='p'?peer:null,{terrainModule:require.resolve('./lib/movement-geometry-test-terrain')});
 try{
  spec.setProvider(()=>source);
  workerBox.write(3,7,0,1,{seq:1,x:12,z:4,vx:1,vz:0,angle:0});spec.refresh(peer);
  const expected=geometryMask(terrain,roomGeometry('fixture',[]),0,0,12,4,.48);
  let result;
  await until(()=>{result=spec.lookup('p',room,source.blockers,0,0,12,4,.48);return result!==null;});
  assert.equal(result,expected);assert(result&1);assert(result&4);
  for(const args of [[.01,0,12,4,.48],[0,0,12.01,4,.48],[0,0,12,4,.5]])
   assert.equal(spec.lookup('p',room,source.blockers,...args),null,'A different geometry query hit the cache');
  assert.equal(spec.lookup('p',room,[],0,0,12,4,.48),null,'A different blocker source hit the cache');
  peer.generation=8;assert.equal(spec.lookup('p',room,source.blockers,0,0,12,4,.48),null,'Reused slot accepted old result');
  workerBox.write(3,8,0,2,{seq:2,x:1,z:0,vx:1,vz:0,angle:0});spec.refresh(peer);
  await until(()=>spec.lookup('p',room,source.blockers,0,0,1,0,.48)!==null);
  source.blockers=[{x:1,z:0,halfX:1,halfZ:1,rotationY:0}];spec.refresh(peer);
  assert.equal(spec.lookup('p',room,source.blockers,0,0,1,0,.48),null,'New geometry accepted old result');
  await until(()=>spec.lookup('p',room,source.blockers,0,0,1,0,.48)!==null);
  assert(spec.lookup('p',room,source.blockers,0,0,1,0,.48)&8);
  const exit=once(spec.worker,'exit');await spec.worker.terminate();await exit;
  assert.equal(spec.lookup('p',room,source.blockers,0,0,1,0,.48),null,'Failed worker retained trusted results');
  const demandBox=new SharedMovementMailbox(16,undefined,{observe:true,observerOnWrite:false}),
    demandPeer={id:'p',slot:3,generation:8},demandSource={...source,blockers:[]};
  const demand=new MovementGeometrySpeculator(demandBox,()=>demandPeer,{terrainModule:require.resolve('./lib/movement-geometry-test-terrain')});
  try{
    demand.setProvider(()=>demandSource);
    const selected={seq:10,x:1,z:0,vx:1,vz:0,angle:0};
    demandBox.write(3,8,0,10,selected);
    assert.deepEqual(drain(demandBox.observer),[],'Undispatched ingress woke demand worker');
    const mark=demandBox.observer.markChanged.bind(demandBox.observer);let notifications=0;
    demandBox.observer.markChanged=slot=>{notifications++;return mark(slot);};
    demand.request(demandPeer,{ordinal:10,data:selected});
    assert.equal(notifications,1,'One selected request published an intermediate context/wakeup');
    const selectedContext=demand.context.read(demandPeer.slot);
    assert.equal(selectedContext.a,demandSource.x);assert.equal(selectedContext.b,demandSource.z);
    assert.equal(selectedContext.e,selected.x);assert.equal(selectedContext.f,selected.z);
    assert.equal(selectedContext.g,selected.seq);
    demandBox.write(3,8,0,11,{...selected,seq:11,x:12});
    await until(()=>demand.lookup('p',room,demandSource.blockers,0,0,1,0,.48)!==null);
    assert.equal(demand.lookup('p',room,demandSource.blockers,0,0,12,0,.48),null,'A newer ingress replaced the selected job');
    demandSource.x=1;demandSource.z=.25;demandSource.seq=10;
    const next={...selected,seq:12,x:1.5,z:.5};
    demand.request(demandPeer,{ordinal:12,data:next});
    assert.equal(notifications,2,'A changed authoritative origin published twice');
    const nextContext=demand.context.read(demandPeer.slot);
    assert.equal(nextContext.a,1);assert.equal(nextContext.b,.25);assert.equal(nextContext.d,10);
    assert.equal(nextContext.e,1.5);assert.equal(nextContext.f,.5);assert.equal(nextContext.g,12);
    await until(()=>demand.lookup('p',room,demandSource.blockers,1,.25,1.5,.5,.48)!==null);
    const token=demandPeer.geometryContext.token;
    for(const value of [-1,1.5,4097]){
      demand.output.write(3,8,token,1,.25,1.5,.5,.48,12,value);
      assert.equal(demand.lookup('p',room,demandSource.blockers,1,.25,1.5,.5,.48),null,'Invalid geometry encoding was trusted');
    }
    demand.output.write(3,8,token,1,.25,1.5,.5,.48,12,4096);
    assert.equal(demand.lookup('p',room,demandSource.blockers,1,.25,1.5,.5,.48),4096);
  }finally{demand.close();}
  const closingBox=new SharedMovementMailbox(4,undefined,{observe:true,observerOnWrite:false});
  const closing=new MovementGeometrySpeculator(closingBox,()=>null,{terrainModule:require.resolve('./lib/movement-geometry-test-terrain')});
  closing.worker.ref();
  closing.setProvider(()=>null);
  const closed=once(closing.worker,'exit');closing.close();await closed;
  assert.equal(closing.stats.ready,false);assert.equal(closing.stats.terrainReady,false,
    'A late startup message reopened readiness after close');
  console.log('Movement geometry speculation PASS: independent consumers, seqlocks, real worker, startup ordering, exact keys, source revisions, slot reuse and worker failure fallback.');
 }finally{spec.close();}
}
check().catch(error=>{console.error(error);process.exitCode=1;});
