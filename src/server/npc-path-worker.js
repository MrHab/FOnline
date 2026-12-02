'use strict';
const {parentPort,workerData}=require('node:worker_threads');
const {preparePathRoom,pathForSnapshot}=require('./npc-path-worker-kernel');
const rooms=new Map(),jobs=new Map();let terrain,scheduled=false;
function prepare(){
  if(terrain)return;
  terrain=workerData.terrainModule ? require(workerData.terrainModule) : require('./sector-catalog').loadRuntimeTerrain().terrain;
  if(!workerData.terrainModule){
    if(typeof global.gc==='function')global.gc();
  }
  parentPort.postMessage({op:'ready'});
}
function schedule(){if(!scheduled){scheduled=true;setImmediate(pump);}}
function pump(){
  scheduled=false;const key=jobs.keys().next().value;if(key===undefined)return;
  const job=jobs.get(key);jobs.delete(key);const room=rooms.get(job.token);
  try{parentPort.postMessage({op:'path',id:job.id,token:job.token,
    path:room&&Date.now()<=job.expiresAt?pathForSnapshot(terrain,room,job.request):null});}
  catch(error){parentPort.postMessage({op:'failure',id:job.id,error:error.message});}
  if(jobs.size)schedule();
}
parentPort.on('message',m=>{
  if(m.op==='prepare')prepare();
  else if(m.op==='room'){
    prepare();if(m.previous)rooms.delete(m.previous);
    if(rooms.size>=1024)rooms.delete(rooms.keys().next().value);
    rooms.set(m.token,preparePathRoom(m.snapshot));
  }else if(m.op==='path'){jobs.set(m.actor,m);schedule();}
  else if(m.op==='close'){jobs.clear();parentPort.close();}
});
