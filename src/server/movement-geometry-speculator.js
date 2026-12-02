'use strict';
const path=require('node:path');
const {Worker}=require('node:worker_threads');
const {MovementGeometryState}=require('./movement-geometry-state');
class MovementGeometrySpeculator {
  constructor(mailbox,getPeer,{terrainModule}={}){
    this.mailbox=mailbox;this.getPeer=getPeer;this.rooms=new WeakMap();this.nextToken=0;
    this.context=new MovementGeometryState(mailbox.capacity);this.output=new MovementGeometryState(mailbox.capacity);
    this.stats={enabled:true,ready:false,terrainReady:false,hits:0,misses:0,errors:0};this.closed=false;
    this.worker=new Worker(path.join(__dirname,'movement-geometry-worker.js'),{execArgv:[],resourceLimits:{maxOldGenerationSizeMb:2048},workerData:{
      capacity:mailbox.capacity,observer:mailbox.observer.buffers(),context:this.context.buffers(),output:this.output.buffers(),
      demand:!mailbox.observerOnWrite,terrainModule}});
    this.worker.unref();
    this.worker.on('message',message=>{
      if(this.closed)return;
      if(message.op==='ready')this.stats.ready=true;
      else if(message.op==='terrainReady'){
        this.stats.terrainReady=true;this.workerMetrics={...(this.workerMetrics||{}),warmup:message.warmup};
      }
      else if(message.op==='metrics')this.workerMetrics=message;
    });
    this.worker.on('error',()=>{this.stats.errors++;this.stats.ready=false;this.stats.terrainReady=false;this.closed=true;});
    this.worker.on('exit',()=>{this.stats.ready=false;this.stats.terrainReady=false;this.closed=true;});
  }
  setProvider(provider){
    this.provider=provider;
    if(!this.closed&&!this.preparing&&typeof provider==='function'){
      this.preparing=true;this.worker.postMessage({op:'prepare'});
    }
  }
  request(peer,snapshot){
    this.refresh(peer,false);const row=peer.geometryContext;
    if(this.closed||!row?.token)return;
    this.context.write(peer.slot,peer.generation,row.token,row.x,row.z,row.radius,row.seq,
      snapshot.data.x,snapshot.data.z,snapshot.data.seq);
    this.mailbox.observer.markChanged(peer.slot);
  }
  refresh(peer,publish=true){
    if(this.closed||!this.provider)return;
    try{
      const current=this.provider(peer.id),previous=peer.geometryContext;
      if(!current||current.mounted||!Number.isFinite(current.x)||!Number.isFinite(current.z)){
        if(previous?.token){this.context.write(peer.slot,peer.generation,0,0,0,0,0,0,0,0);previous.token=0;}
        return;
      }
      let room=this.rooms.get(current.room);
      if(!room||room.blockers!==current.blockers||room.locationId!==current.locationId){
        const old=room?.token;room={token:++this.nextToken,blockers:current.blockers,locationId:current.locationId};
        // Tokens are signed Int32 fields. An exhausted epoch disables the
        // optimization instead of allowing an old result to become current.
        if(this.nextToken>0x7fffffff){this.close();return;}
        this.rooms.set(current.room,room);
        this.worker.postMessage({op:'room',previous:old,token:room.token,locationId:room.locationId,blockers:room.blockers});
      }
      if(previous&&previous.generation===peer.generation&&previous.token===room.token&&Object.is(previous.x,current.x)&&Object.is(previous.z,current.z)
        &&Object.is(previous.radius,current.radius)&&previous.seq===current.seq)return;
      peer.geometryContext={generation:peer.generation,token:room.token,x:current.x,z:current.z,radius:current.radius,seq:current.seq};
      if(publish){
        this.context.write(peer.slot,peer.generation,room.token,current.x,current.z,current.radius,current.seq,0,0,0);
        this.mailbox.observer.markChanged(peer.slot);
      }
    }catch{this.stats.errors++;}
  }
  lookup(id,room,blockers,fromX,fromZ,toX,toZ,radius){
    if(this.closed||!this.stats.ready)return null;
    const peer=this.getPeer(id),source=this.rooms.get(room);
    if(!peer||source?.blockers!==blockers){this.stats.misses++;return null;}
    const result=this.output.read(peer.slot);
    if(!result||result.generation!==peer.generation||result.token!==source.token
      ||!Object.is(result.a,fromX)||!Object.is(result.b,fromZ)||!Object.is(result.c,toX)
      ||!Object.is(result.d,toZ)||!Object.is(result.e,radius)||!Number.isInteger(result.g)||result.g<0||result.g>4096){
      this.stats.misses++;return null;
    }
    this.stats.hits++;
    return result.g;
  }
  metrics(){return{...this.stats,worker:this.workerMetrics||null};}
  close(){
    if(this.closed)return;
    this.closed=true;this.stats.ready=false;this.stats.terrainReady=false;this.worker.postMessage({op:'close'});
    const timer=setTimeout(()=>this.worker.terminate(),2000).unref();this.worker.once('exit',()=>clearTimeout(timer));
  }
}
module.exports={MovementGeometrySpeculator};
