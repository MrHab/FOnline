'use strict';
// Behavioural/data acceptance for this bounded reservoir edit.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'..'),work='D:/FOnline-work-runtime/dam-cleanup-oct24';
const zones=['z_09_13','z_10_13','z_10_14'];
const bytes=fs.readFileSync(path.join(root,'data/kromka/sector-surfaces.json'));
assert(bytes.equals(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json'))));
const c=require('../data/kromka/sector-surfaces.json'),graph=require('../data/kromka/zone-graph.json');
const surface=require('../src/server/sector-surface'),placement=require('./lib/lair-placement');
const {frozenZoneProblems}=require('../src/server/zone-runtime');
const {verifyMarker}=require('./refine-stvor-dam-shores');
assert(verifyMarker(c));
const before=JSON.parse(fs.readFileSync(work+'/data-before/data/kromka/sector-surfaces.json'));
assert.deepEqual(c.profiles.map(p=>p.zoneId),before.profiles.map(p=>p.zoneId));
let retained=0,waterChecks=0;
for(const p of c.profiles){
 if(!zones.includes(p.zoneId)){
  const old=before.profiles.find(q=>q.zoneId===p.zoneId);
  if(old.groundLattice){assert.deepEqual(p.groundLattice.vertexBits,old.groundLattice.vertexBits);retained++;}
  continue;
 }
 assert(!p.bridges.some(b=>['shandor_service_bridge','cascade_inspection_bridge','stvor_shandor_crest_service_deck'].includes(b.id)));
 assert(!p.roads.some(r=>r.id.startsWith('stvor_dam_crest_')));
 assert(p.hasGroundLattice&&p.surfacePatches.length&&p.physicalShore.length);
 const definition=require('../data/zones/authored/'+p.zoneId+'.json');
 assert.equal(definition.ground.preset,'river_loam');assert.equal(definition.sectorSurfaceVersion,c.sourceHash);
 assert.deepEqual(frozenZoneProblems(graph,definition),[]);
 const old=before.profiles.find(q=>q.zoneId===p.zoneId);
 for(const bridge of old.bridges.filter(b=>['shandor_service_bridge','cascade_inspection_bridge'].includes(b.id))){
  let wet=0;
  for(const point of bridge.points||[bridge.a,bridge.b]){
   assert(!surface.bridgeAt(p,point.x,point.z));
   if(surface.isWaterAt(p,point.x,point.z,0,c.relief))wet++;
  }
  assert(wet>0,'Retired water crossing no longer contains actual water');waterChecks+=wet;
 }
}
for(const [a,side,b,opposite] of [['z_10_13','south','z_10_14','north']]){
 assert.equal(graph.zones.find(z=>z.id===a).edges[side].open,false);
 assert.equal(graph.zones.find(z=>z.id===b).edges[opposite].open,false);
}
for(const [id,side] of [['z_09_13','east'],['z_10_13','west']])assert.equal(graph.zones.find(z=>z.id===id).edges[side].open,true);
const lair=require('../data/kromka/open-world-alife.json').lairAnchors.find(a=>a.id==='lair_z_10_14_0');
assert.equal(lair.speciesId,'lantern_herd');assert.equal(lair.x,lair.tx*2-159);assert.equal(lair.z,lair.tz*2-159);
const context=placement.context(lair.locationId);
assert.equal(placement.geometry(context,lair,[],lair.speciesId),'');assert(placement.habitat(context,lair,lair.speciesId));
const contacts=JSON.parse(fs.readFileSync(work+'/root-contact.json'));
const damDefinition=require('../data/zones/authored/z_10_13.json');
for(const id of ['s02_w1','s31_sc2_0','s56_w1']){
 assert(!damDefinition.objects.some(o=>o.id===id),'Tree still grows from concrete');
 assert(damDefinition.surfaceSource.removedObjects.some(o=>o.id===id&&o.model==='deadwood'),'Retired tree source lost');
 assert(c.profiles.find(p=>p.zoneId==='z_10_13').placements.some(o=>o.id===id&&o.remove));
}
for(const row of contacts){
 if(c.profiles.find(p=>p.zoneId===row.zoneId).placements.some(p=>p.id===row.id&&p.remove))continue;
 assert(row.actualNativeRootPassed);const p=c.profiles.find(p=>p.zoneId===row.zoneId),actual=require('../data/zones/authored/'+row.zoneId+'.json').objects.find(q=>q.id===row.id),q=p.placements.find(q=>q.id===row.id)||actual.surfaceSourcePosition||actual.position;
 assert(Math.hypot(q.x-row.x,q.z-row.z)<.001);assert(Math.hypot(q.x-row.xBefore,q.z-row.zBefore)<=2.0001);
 const approach=p.interactionApproaches.find(a=>a.id===row.id)||actual.surfaceInteractionApproach;assert(Math.hypot(approach.x-q.x,approach.z-q.z)<=2.5002);
}
const native=JSON.parse(fs.readFileSync(path.join(root,'unity-client/Library/StvorDamCleanup/result.json')));
assert(native.passed&&native.globalMap&&native.nativeGpuRenders>=4);
const legacy=JSON.parse(fs.readFileSync(path.join(root,'unity-client/Library/StvorDamCleanup/legacy-road-result.json')));
assert(legacy.passed&&legacy.savedReloaded&&legacy.outsideSelectedCellsRetained);
console.log(JSON.stringify({passed:true,localZones:zones,retainedNativeLattices:retained,retiredCrossingWetSamples:waterChecks,lairDry:true,nativeRootContacts:contacts.filter(row=>!c.profiles.find(p=>p.zoneId===row.zoneId).placements.some(p=>p.id===row.id&&p.remove)).length,concreteTreesRetired:3,savedScenesAndGpuViews:true}));
