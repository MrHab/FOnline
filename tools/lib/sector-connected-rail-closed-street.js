'use strict';
const assert=require('node:assert/strict');
const {applyConnectedRailComponent,fragmentLine,digest}=require('./sector-connected-rail-component');
// The caller assembles the guarded predecessor once, then installs this entire
// explicit station component before decks, supports, native ground or caches.
function applySolvedConnectedRailSource(catalog,assembled,document,{surface,shareFoundations,globalMap,phase='after'}) {
  assert(phase==='before'||phase==='after','Invalid connected rail source phase');
  assert.equal(document.schema,'roa.solvedConnectedRailSource.v1');
  if(document.enabled===false)return {applied:false};
  assert.equal(document.enabled,true);assert(surface&&shareFoundations&&globalMap);
  const rows=(globalMap.infrastructure||[]).filter(r=>r.id===document.rail.publicSourceGroupId);
  assert.equal(rows.length,1,'Missing/duplicate public freight source');
  assert.equal(digest(rows[0]),document.globalSource.originalMacroRowSHA256,'Public freight macro predecessor changed');
  assert.equal(rows[0].type,'railway');
  const draft=structuredClone(catalog),before=new Map(draft.profiles.map(p=>[p.zoneId,structuredClone(p)]));
  const product=applyConnectedRailComponent(draft,assembled,document.rail,{surface});
  const yard=document.yard,p=draft.profiles.find(p=>p.zoneId===yard.ownerZoneId);
  assert.equal(require('./sector-authored-road-bypass').canonical(require('./sector-authored-road-bypass').frame(p)),require('./sector-authored-road-bypass').canonical(yard.ownerFrame),'Native freight yard owner frame differs from its guarded source');
  assert(p);assert([yard.x,yard.y,yard.H160,yard.halfXFullMetres,yard.halfZFullMetres,yard.blendFullMetres].every(Number.isFinite));
  assert(yard.halfXFullMetres>0&&yard.halfZFullMetres>0&&yard.blendFullMetres>0);
  const computed={id:yard.id,x:(yard.x-p.mapMinX-10)/20*p.width,z:(p.mapMinY+10-yard.y)/20*p.depth,
    halfX:yard.halfXFullMetres*p.width/320,halfZ:yard.halfZFullMetres*p.depth/320,blend:yard.blendFullMetres*p.width/320,
    height:(yard.H160/160-p.datum)*p.gain,shape:'rectangle',afterRoads:true,fillWater:true,worldKey:p.zoneId+'_'+yard.id};
  assert(yard.nativeCore);for(const key of['x','z','halfX','halfZ','blend','height'])assert(Math.abs(computed[key]-yard.nativeCore[key])<1e-10,'Native yard core scale differs '+key);
  const foundation={...computed,...yard.nativeCore};
  assert(!(p.foundations||[]).some(f=>f.id===foundation.id),'Duplicate authored yard');
  // This narrow source requires actual empty water topology on both dry owners.
  // fillWater here preserves the same dry high-ground soil operator; it is not
  // authority to occupy any source wet bed.
  for(const zone of document.access.ownerZoneIds){const q=before.get(zone);assert(q);assert.equal(q.waterIndices?.length||0,0,'Dry owner has actual water triangles');assert.equal(q.waterEdges?.length||0,0,'Dry owner has actual shore edges');}
  let maxYardEarthwork=0;const raw=before.get(p.zoneId);
  for(let x=foundation.x-foundation.halfX-foundation.blend;x<=foundation.x+foundation.halfX+foundation.blend+1e-7;x+=.25)
  for(let z=foundation.z-foundation.halfZ-foundation.blend;z<=foundation.z+foundation.halfZ+foundation.blend+1e-7;z+=.25){
    const wx=p.mapMinX+(x/p.width+.5)*20,wy=p.mapMinY+(.5-z/p.depth)*20,owner=[...before.values()].find(q=>wx>=q.mapMinX&&wx<=q.mapMinX+20&&wy>=q.mapMinY&&wy<=q.mapMinY+20);assert(owner,'Finite shared yard leaves actual source owners');assert(document.access.ownerZoneIds.includes(owner.zoneId),'Finite yard reaches unguarded dry owner');
    const lx=(wx-owner.mapMinX-10)/20*owner.width,lz=(owner.mapMinY+10-wy)/20*owner.depth,original=surface.groundHeight(owner,draft.relief,lx,lz,false,null,false,false,false),level=(yard.H160/160-owner.datum)*owner.gain,d=surface.foundationDistance(foundation,x,z),t=Math.max(0,Math.min(1,d/foundation.blend)),weight=1-t*t*(3-2*t);
    maxYardEarthwork=Math.max(maxYardEarthwork,Math.abs(level-original)*weight);
  }
  assert(maxYardEarthwork<=8+1e-6,'Actual yard exceeds8native earthwork');
  p.foundations.push(foundation);shareFoundations(draft.profiles);
  const access=document.access;assert.equal(access.schema,'roa.solvedClosedStreetAccess.v1');assert(access.points.length>2);
  assert(Number.isInteger(access.mergeIndex)&&access.mergeIndex>0&&access.mergeIndex<access.points.length-1);
  const start=access.points[access.mergeIndex],end=access.points.at(-1);assert(Math.hypot(start.x-end.x,start.y-end.y)<1e-9&&Math.abs(start.H160-end.H160)<1e-9,'Closed street does not close in XZH');
  const added=[];
  for(const v of access.points)assert([v.x,v.y,v.H160,v.s].every(Number.isFinite),'Nonfinite closed street source point');
  if(phase==='after')for(const zone of access.ownerZoneIds){const q=draft.profiles.find(p=>p.zoneId===zone);assert(q);
    const corridor={zone:q.zoneId,id:access.id,halfWidth:access.coreHalfWidthFullMetres*q.width/320,blend:access.blendFullMetres*q.width/320,points:access.points.map(v=>{
      assert([v.x,v.y,v.H160,v.s].every(Number.isFinite));return{x:(v.x-q.mapMinX-10)/20*q.width,z:(q.mapMinY+10-v.y)/20*q.depth,h:(v.H160/160-q.datum)*q.gain};})};
    assert(!(q.corridors||[]).some(c=>c.id===corridor.id),'Duplicate source street corridor');q.corridors=(q.corridors||[]).concat(corridor);
    const routeIds=[];for(const fragment of fragmentLine(access.points,q)){const id=access.publicSourceGroupId+'__s'+String(Math.round(fragment[0].s*1000)).padStart(8,'0'),points=fragment.map(v=>({x:(v.x-q.mapMinX-10)/20*q.width,z:(q.mapMinY+10-v.y)/20*q.depth}));
      assert(!q.roads.some(r=>r.id===id),'Duplicate physical service road');q.roads.push({id,type:'road',halfWidth:corridor.halfWidth,sourceGroupId:access.publicSourceGroupId,sourceFunctionalEntryId:'entry_w',globalStartMetres:fragment[0].s,globalEndMetres:fragment.at(-1).s,a:points[0],b:points.at(-1),points});routeIds.push(id);added.push({zone,id});}
    assert(routeIds.length,'Dry source owner has no actual road fragment');
    assert(!q.dryRoadCutRetaining,'Duplicate dry cut construction recipe');
    q.dryRoadCutRetaining={schema:'roa.dryRoadCutRetaining.v1',id:zone+'_relay_closed_street_cut',sourceRouteIds:routeIds.sort(),stableSlope:.5,minNewCutFullMetres:.0001,faceFrontCoverFullMetres:.02,closedPrismEmbedFullMetres:.6,toeEmbedFullMetres:1.2,toeWidthIntoRetainedGroundFullMetres:1.6,toeTopCoverFullMetres:.05,sourceEarthworkNativeMetres:8,ownershipReachFullMetres:10};
  }
  draft.globalInfrastructureOverrides={...(draft.globalInfrastructureOverrides||{}),[document.rail.publicSourceGroupId]:{
    schema:'roa.solvedGlobalRailAuthority.v1',sourceMacroRowSHA256:document.globalSource.originalMacroRowSHA256,
    id:document.rail.publicSourceGroupId,publicFunctionPreserved:true,originalMetadata:structuredClone(rows[0]),
    points:product.orderedStations.map(v=>({x:v.x,y:v.y,H160:v.H160,stationMetres:v.s})),legacyReassemblyForbidden:true}};
  const civil=require('./sector-rail-civil-source').applyRailCivilTransitions(draft,document.civilEarthworkTransitions);
  // All mutations above are private. Preserve the original profile-array and
  // profile-object identities used by the remaining post-grade phases.
  for(let i=0;i<catalog.profiles.length;i++){const target=catalog.profiles[i],next=draft.profiles[i];assert.equal(target.zoneId,next.zoneId);for(const key of Object.keys(target))if(!(key in next))delete target[key];Object.assign(target,next);}
  catalog.globalInfrastructureOverrides=draft.globalInfrastructureOverrides;
  return{applied:true,phase,civil,rail:product.report,globalSpans:product.globals,accessRoutes:added,maxYardEarthworkNativeMetres:maxYardEarthwork,requiresActualNativeDryCutRetainers:phase==='after',nativeGeometryAccepted:false};
}
module.exports={applySolvedConnectedRailSource};
