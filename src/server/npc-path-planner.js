'use strict';
const path=require('node:path'),{Worker}=require('node:worker_threads');
class NpcPathPlanner {
  constructor({enabled=true,terrainModule,clock=Date.now,maxPending=4096}={}){
    this.enabled=enabled;this.terrainModule=terrainModule;this.clock=clock;this.maxPending=maxPending;
    this.rooms=new WeakMap();this.actors=new WeakMap();this.actorKeys=new WeakMap();this.pending=new Map();this.serial=0;this.roomSerial=0;this.actorSerial=0;
    this.stats={ready:false,requested:0,completed:0,stale:0,errors:0,fallback:0,accepted:0,validationFallbacks:0};this.closed=false;
  }
  start(){
    if(!this.enabled||this.closed||this.worker)return;
    this.worker=new Worker(path.join(__dirname,'npc-path-worker.js'),{execArgv:[],resourceLimits:{maxOldGenerationSizeMb:1024},workerData:{terrainModule:this.terrainModule}});
    this.worker.on('message',m=>{
      if(m.op==='ready')this.stats.ready=true;
      else if(m.op==='path'||m.op==='failure'){
        const row=this.pending.get(m.id);this.pending.delete(m.id);
        if(!row||this.actors.get(row.actor)!==row){this.stats.stale++;return;}
        row.done=true;row.path=m.path;row.failed=m.op==='failure';this.stats.completed++;
        if(row.failed)this.stats.errors++;
      }
    });
    const failed=()=>{this.closed=true;this.stats.ready=false;this.stats.errors++;this.pending.clear();};
    this.worker.on('error',failed);this.worker.on('exit',()=>{if(!this.closed)failed();});
    this.worker.unref();this.worker.postMessage({op:'prepare'});
  }
  invalidate(actor){const row=this.actors.get(actor);if(row)this.pending.delete(row.id);this.actors.delete(actor);}
  plan(actor,room,descriptor,request,makeSnapshot){
    this.start();
    if(!this.stats.ready||this.closed){this.stats.fallback++;return {status:'fallback'};}
    const keys=['map','blockers','location','version','environment','minX','maxX','minZ','maxZ','w','h'];
    let prepared=this.rooms.get(room);
    if(!prepared||keys.some(k=>prepared.descriptor[k]!==descriptor[k])){
      const previous=prepared?.token;prepared={token:++this.roomSerial,descriptor:{...descriptor}};
      this.rooms.set(room,prepared);this.worker.postMessage({op:'room',previous,token:prepared.token,snapshot:makeSnapshot()});
    }
    const key=[request.startTx,request.startTz,request.goalTx,request.goalTz,!!request.recovery].join(':');
    let row=this.actors.get(actor);
    if(row&&(row.room!==room||row.token!==prepared.token||row.key!==key||this.clock()-row.at>1000)){
      this.invalidate(actor);this.stats.stale++;row=null;
    }
    if(row){
      if(!row.done)return {status:'pending'};
      this.invalidate(actor);
      if(row.failed){this.stats.fallback++;return {status:'fallback'};}
      return {status:'complete',path:row.path};
    }
    if(this.pending.size>=this.maxPending){this.stats.fallback++;return {status:'fallback'};}
    row={actor,room,token:prepared.token,key,id:++this.serial,at:this.clock(),done:false};
    this.actors.set(actor,row);this.pending.set(row.id,row);this.stats.requested++;
    let actorKey=this.actorKeys.get(actor);if(!actorKey){actorKey=++this.actorSerial;this.actorKeys.set(actor,actorKey);}
    this.worker.postMessage({op:'path',actor:actorKey,id:row.id,token:row.token,request,expiresAt:row.at+1000});
    return {status:'pending'};
  }
  metrics(){return {...this.stats,pending:this.pending.size};}
  recordValidation(accepted){if(accepted)this.stats.accepted++;else this.stats.validationFallbacks++;}
  close(){this.closed=true;this.stats.ready=false;this.pending.clear();
    if(this.worker){this.worker.postMessage({op:'close'});const timer=setTimeout(()=>this.worker.terminate(),2000).unref();this.worker.once('exit',()=>clearTimeout(timer));}}
}
module.exports={NpcPathPlanner};
