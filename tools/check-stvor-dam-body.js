#!/usr/bin/env node
'use strict';
const fs=require('node:fs'),assert=require('node:assert/strict'),generator=require('./build-stvor-dam-body');
const document=require('../data/kromka/stvor-dam-body.json'),body=require('../src/server/stvor-dam-body'),catalog=require('../data/kromka/sector-surfaces.json'),terrain=require('../src/server/sector-terrain'),collision=require('../src/server/location-collision');
assert.deepEqual(generator.build(),document,'Published toe projection must equal the current saved native meshes');
assert.deepEqual(generator.build(),document,'Native toe projection must be deterministic');
const hits=(zone,x,z,r=.01)=>body.blockers(zone).filter(b=>collision.circleBlockerPenalty(x,z,r,b)>.001);
let projectedNativeSamples=0,crestSamples=0,roadSamples=0;
for(const zone of ['z_09_13','z_10_13']){
 const p=catalog.profiles.find(p=>p.zoneId===zone),file=document.inputs.nativeAssets[zone].file,text=fs.readFileSync(file,'utf8');
 for(const row of document.zones[zone]){
   const centroid=row.polygon.reduce((q,v)=>({x:q.x+v.x/row.polygon.length,z:q.z+v.z/row.polygon.length}),{x:0,z:0});
   assert(hits(zone,centroid.x,centroid.z).length,'Saved native toe polygon must block its interior');projectedNativeSamples++;
 }
 // The public centre of each physical crest triangle remains traversable.
 for(const v of generator.mesh(text,'StvorDamCrestWalkSurface_'+zone)){
   const q={x:v.reduce((n,p)=>n+p.x/3,0),z:v.reduce((n,p)=>n+p.z/3,0)};
   assert.equal(hits(zone,q.x,q.z,.48).length,0,'Toe projection blocks the native crest passage '+zone);crestSamples++;
 }
 for(const road of p.roads.filter(r=>r.type!=='pipeline'&&r.halfWidth>0)){
   const line=road.points?.length>1?road.points:[road.a,road.b];
   for(let k=1;k<line.length;k++){
     const a=line[k-1],b=line[k],dx=b.x-a.x,dz=b.z-a.z,len=Math.hypot(dx,dz),steps=Math.max(1,Math.ceil(len/.5));
     for(let j=0;j<=steps;j++)for(const side of [-road.halfWidth,0,road.halfWidth]){
       const x=a.x+dx*j/steps-dz/(len||1)*side,z=a.z+dz*j/steps+dx/(len||1)*side;
       assert.equal(hits(zone,x,z,.48).length,0,'Toe projection intrudes on an existing road '+zone+'/'+road.id+' @'+x+','+z);roadSamples++;
     }
   }
 }
 for(const blocker of body.blockers(zone))assert(terrain.staticBlockers(p.locationId).some(b=>b.id===blocker.id),'Live server contract omits a toe polygon');
}
const witnesses=[{from:{x:-100.24941304316242,z:139.97748386075764},to:{x:-100.62358398437499,z:134.99150390625}},{from:{x:2.750633746287435,z:140.34916354825765},to:{x:3.1248046875,z:135.36318359375}}];
for(const q of witnesses){
 assert(hits('z_10_13',q.to.x,q.to.z,.48).length,'Confirmed penetration endpoint is still permitted');
 const steps=25;let blocked=false;
 for(let i=1;i<=steps;i++)if(hits('z_10_13',q.from.x+(q.to.x-q.from.x)*i/steps,q.from.z+(q.to.z-q.from.z)*i/steps,.48).length){blocked=true;break}
 assert(blocked,'Confirmed 0.2-metre penetration path was not stopped');
}
assert.equal(body.blockers('sluiceCity').length,0);assert.equal(body.blockers('z_10_14').length,0);
console.log(JSON.stringify({status:'PASS',nativeProjectionPolygons:projectedNativeSamples,unblockedNativeCrestSamples:crestSamples,unblockedRoadLaneSamples:roadSamples,penetrationPathsBlocked:witnesses.length,deterministic:true,savedNativeMeshesMatch:true}));
