'use strict';
const {parentPort,workerData}=require('node:worker_threads');
const {performance}=require('node:perf_hooks');
const {SharedMovementMailbox}=require('./shared-movement-mailbox');
const {MovementGeometryState}=require('./movement-geometry-state');
const {roomGeometry,geometryMask,FULL_STEP_ONLY}=require('./movement-geometry-kernel');
let terrain,warmup=null;
function loadTerrain(){
  if(terrain)return;
  const began=performance.now();
  const runtime=workerData.terrainModule ? {terrain:require(workerData.terrainModule),storage:null}
    : require('./sector-catalog').loadRuntimeTerrain();
  terrain=runtime.terrain;
  const storage=runtime.storage;
  // Custom terrain fixtures may omit this optional production-only provider.
  const savedGround=workerData.terrainModule?terrain.prepareSavedGroundSupport?.():terrain.prepareSavedGroundSupport();
  const before=process.memoryUsage().heapUsed;
  let gcRan=false,gcMs=0;
  // Exact packed views replace the parsed vertex objects. Release those
  // temporary objects once at startup when the host explicitly exposes GC.
  // The movement pump never forces collection.
  if(storage&&typeof global.gc==='function'){
    const gcBegan=performance.now();global.gc();gcMs=performance.now()-gcBegan;gcRan=true;
  }
  warmup={durationMs:performance.now()-began,gcRan,gcMs,
    heapBeforeGcMiB:before/1048576,heapAfterGcMiB:process.memoryUsage().heapUsed/1048576,storage,savedGround};
  parentPort.postMessage({op:'terrainReady',warmup});
}
const capacity=workerData.capacity,mailbox=new SharedMovementMailbox(capacity,workerData.observer),
  context=new MovementGeometryState(capacity,workerData.context),output=new MovementGeometryState(capacity,workerData.output);
const rooms=new Map(),pendingRooms=new Map(),pendingTokens=new Int32Array(capacity),snapshot={};let closed=false,scheduled=false,queries=0,partialQueries=0,failures=0;
function clearPending(slot){
  const token=pendingTokens[slot];if(!token)return;
  const slots=pendingRooms.get(token);slots?.delete(slot);if(slots?.size===0)pendingRooms.delete(token);
  pendingTokens[slot]=0;
}
function schedule(){if(!closed&&!scheduled){scheduled=true;setImmediate(pump);}}
function pump(){
  scheduled=false;if(closed)return;const version=mailbox.wakeVersion(),started=performance.now();let slot;
  while((slot=mailbox.takeChangedSlot())>=0){
    const row=context.read(slot),at=slot*4;
    clearPending(slot);
    if(row?.generation>0&&row.token>0){
      const barrier=Atomics.load(mailbox.controls,at+2);
      const room=rooms.get(row.token);
      if(!room){
        if(pendingRooms.size>=4096&&!pendingRooms.has(row.token))pendingRooms.delete(pendingRooms.keys().next().value);
        if(!pendingRooms.has(row.token))pendingRooms.set(row.token,new Set());
        pendingRooms.get(row.token).add(slot);pendingTokens[slot]=row.token;
      }
      const data=workerData.demand?{seq:row.g,x:row.e,z:row.f}
        :mailbox.readInto(slot,row.generation,barrier,0,snapshot)===1?snapshot.data:null;
      if(room&&data&&data.seq>row.d){
        try{
          const toX=row.a+(data.x-row.a),toZ=row.b+(data.z-row.b),
            mask=geometryMask(terrain,room,row.a,row.b,toX,toZ,row.c,true);
          output.write(slot,row.generation,row.token,row.a,row.b,toX,toZ,row.c,data.seq,mask);queries++;
          if(mask===FULL_STEP_ONLY)partialQueries++;
        }catch{failures++;}
      }
    }
    if(performance.now()-started>=4){schedule();return;}
  }
  const wait=mailbox.waitForChanges(version);
  if(!wait)setTimeout(schedule,5).unref();
  else if(!wait.async)schedule();else wait.value.then(schedule);
}
parentPort.on('message',message=>{
  if(message.op==='prepare')loadTerrain();
  else if(message.op==='room'){
    loadTerrain();
    if(message.previous)rooms.delete(message.previous);
    if(rooms.size>=4096)rooms.delete(rooms.keys().next().value);
    rooms.set(message.token,roomGeometry(message.locationId,message.blockers));
    for(const slot of pendingRooms.get(message.token)||[]){mailbox.markChanged(slot);pendingTokens[slot]=0;}
    pendingRooms.delete(message.token);
    schedule();
  }else if(message.op==='close'){closed=true;mailbox.cancelWait();parentPort.close();}
});
setInterval(()=>parentPort.postMessage({op:'metrics',queries,partialQueries,failures,rooms:rooms.size,heapMiB:process.memoryUsage().heapUsed/1048576,warmup}),1000).unref();
parentPort.postMessage({op:'ready'});schedule();
