'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const hash=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const point=v=>({x:v.x,z:v.z}),same=(a,b)=>Math.hypot(a.x-b.x,a.z-b.z)<=1e-7;
const pair=(a,b)=>[a,b].sort().join('\0');

// A candidate definition only. The caller must prove these routes against the
// actual saved native scene before publishing the returned clone.
function buildDefinition(profile,definition,candidates,heightAt){
 assert(profile.zoneId==='z_10_10'&&profile.legacyDam===true&&definition.id==='z_10_10','Golden native adapter only');
 assert.equal(candidates.schema,'roa.goldenRoadAdapterCandidates.v1');assert.equal(candidates.zoneId,profile.zoneId);
 assert.equal(candidates.profileSHA256,hash(profile),'Stale Golden profile');assert.equal(candidates.definitionSHA256,hash(definition),'Stale Golden authored definition');
 assert(candidates.preservesTerrainAndModels===true&&candidates.preservesGateBoundaries===true,'Candidate must preserve the native scene');
 assert.equal(typeof heightAt,'function','Actual source height provider required');assert(definition.zone?.nav,'Golden authored navigation missing');
 const routes=candidates.routes.filter(r=>r.transport==='pedestrian');assert.equal(routes.length,4);assert.equal(new Set(routes.map(r=>r.side)).size,4);
 const retired=new Set(profile.gates.flatMap(g=>[pair('gate_'+g.side,'gate_'+g.side+'_turn'),pair('gate_'+g.side+'_turn','hub')]));
 const physical=n=>({x:n.x??(n.tx-profile.width/4+.5)*2,z:n.z??(n.tz-profile.depth/4+.5)*2});
 const oldNav=definition.zone.nav,dependencies=[['poi_s22','gate_west_turn'],['poi_s24','gate_south_turn'],['poi_s74','gate_east'],['site_roadOutpost_west_7','gate_west'],['landmark_s44','hub'],['poi_s27','place_roadOutpost'],['poi_s57','place_roadOutpost_turn']];
 const auxiliary=candidates.auxiliaryRoutes||[];assert.equal(auxiliary.length,dependencies.length,'Missing source auxiliary POI paths');
 const retiredAuxiliary=new Set();
 for(const [id,target]of dependencies){
  const n=oldNav.nodes.find(n=>n.id===id),r=auxiliary.find(r=>r.from===id&&r.sourceNodeId===id);assert(n&&r?.sourceCollisionAndWaterPassed===true&&!r.failure,'Unsolved functional auxiliary '+id);
  assert.deepEqual(r.replaceLink,[id,target],'Auxiliary changed old functional dependency');assert(oldNav.links.some(l=>pair(...l)===pair(id,target)),'Missing old functional edge');retiredAuxiliary.add(pair(id,target));
  let expectedTarget=['landmark_s44','poi_s27','poi_s57'].includes(id)?r.replaceLink[1]:'hub',targetPosition=expectedTarget==='hub'?profile.hub:physical(oldNav.nodes.find(n=>n.id===expectedTarget));
  if(id==='poi_s22'){
   const join=r.joinProof;assert(join&&join.nodeId===r.to&&/^[a-f0-9]{64}$/.test(join.evidenceFileSHA256),'Missing accepted native attachment proof');
   let owner,expectedId;
   if(join.kind==='accepted-gate-road-node'){owner=routes.find(v=>v.side===join.side);assert(owner&&Number.isInteger(join.pointIndex)&&join.pointIndex>0&&join.pointIndex<owner.points.length,'Invalid gate road attachment');expectedId=join.pointIndex===owner.points.length-1?'gate_'+owner.side:'golden_network_'+owner.side+'_'+join.pointIndex;}
   else{assert.equal(join.kind,'accepted-site-road-node');owner=auxiliary.find(v=>v.from==='site_roadOutpost_west_7');assert.equal(join.pointIndex,0);expectedId=owner?.from;}
   assert(owner&&expectedId===r.to&&hash(owner)===join.sourceRouteSHA256&&hash(owner.points)===join.sourcePointsSHA256,'Accepted attachment road geometry changed');
   expectedTarget=expectedId;targetPosition=owner.points[join.pointIndex];assert(same(join.position,targetPosition),'Attachment moved off accepted road');
   const evidence=join.nativeMovementEvidence;assert(evidence?.nativeAccepted===true&&evidence.nativeRuntimePrepared===true&&evidence.radius>=.48&&evidence.points?.length===owner.points.length&&evidence.points.every((v,i)=>Math.hypot(v.x-owner.points[i].x,v.z-owner.points[i].z)<=1e-4),'Attachment lacks matching native route evidence');
   assert(evidence.movement?.length===2&&evidence.movement.every(v=>v.completed===true&&v.physicsOverrides===false),'Attachment route has no unchanged native movement proof');
   for(const key of ['sourceSceneDependencyHash','oldDefinitionFileSHA256','canonicalReliefAssetSHA256'])assert.equal(evidence[key],r.nativeGround?.[key],'Attachment native source changed');
  }
  assert(targetPosition&&r.points?.length>=2&&same(r.points.at(-1),targetPosition)&&r.to===expectedTarget&&r.radius>=.48,'Auxiliary path changed functional endpoint');
  if(['poi_s22','landmark_s44','poi_s27','poi_s57'].includes(id)){
   const native=r.nativeGround;assert(native&&/^[a-f0-9]{64}$/.test(native.SHA256)&&/^[a-f0-9]{32}$/.test(native.sourceSceneDependencyHash)&&/^[a-f0-9]{64}$/.test(native.canonicalReliefAssetSHA256)&&/^[a-f0-9]{64}$/.test(native.oldDefinitionFileSHA256),'Missing native source provenance');
   assert.equal(native.oldDefinitionCanonicalSHA256,hash(definition),'Stale native authored definition');assert.deepEqual(native,candidates.nativeGround,'Native auxiliary source packets disagree');
  }
  if(id==='poi_s22')assert(r.crossfallLimit===.45&&Number.isFinite(r.sourceCrossfall)&&r.sourceCrossfall<=.45+1e-6&&r.gradeLimit===.4&&Number.isFinite(r.maxGrade)&&r.maxGrade<=.4+1e-6,'Watchtower path requires actual full-width native crossfall and grade proof');
  assert(r.points.every(v=>Number.isFinite(v.x)&&Number.isFinite(v.z)&&Math.abs(v.x)<=160&&Math.abs(v.z)<=160),'Invalid auxiliary controls');
  const proof=r.anchorEvidence;assert(proof&&same(proof.sourcePosition,physical(n)),'Stale functional source point');
  if(['current-authored-stockyard-approach','current-authored-watchtower-approach','current-authored-resource-approach'].includes(proof.kind)){
   const stockyard=proof.kind==='current-authored-stockyard-approach',resource=proof.kind==='current-authored-resource-approach';
   assert(id===(stockyard?'poi_s24':resource?'poi_s57':'poi_s22')&&proof.maximumSearchRadius===6,'Only the evidenced obsolete POIs may be rebound');
   assert(stockyard?proof.sourcePositionWet===true:resource?(proof.sourcePositionMissingNativeGround===true||proof.sourcePositionRequiresNativeHeightBinding===true&&Number.isFinite(proof.sourceFloorHeight)):proof.sourcePositionBlockedBy?.includes('s22_t1'),'Missing actual old-anchor defect');
   const objects=definition.objects.filter(o=>o.id.startsWith(stockyard?'s24_':resource?'s57_':'s22_'));assert(objects.length>0&&proof.objects?.length===objects.length,'Missing actual native functional source evidence');
   for(const o of objects)assert(proof.objects.some(v=>v.id===o.id&&v.SHA256===hash(o)),'Changed current native functional object '+o.id);
   assert(Math.hypot(r.points[0].x-proof.proposedApproach.x,r.points[0].z-proof.proposedApproach.z)<=6,'Functional approach exceeds bounded source search');
  }else assert(proof.kind==='retained-authored-functional-node'&&same(r.points[0],physical(n)),'Existing functional position changed');
 }
 const out=structuredClone(definition),nav=out.zone.nav,byId=new Map(nav.nodes.map(n=>[n.id,n]));assert.equal(byId.size,nav.nodes.length);
 assert.equal(retired.size,8);assert.equal(nav.links.filter(l=>retired.has(pair(...l))).length,8,'Expected exactly eight old coarse gate edges');
 nav.links=nav.links.filter(l=>!retired.has(pair(...l))&&!retiredAuxiliary.has(pair(...l)));
 const retiredJunctions=nav.nodes.filter(n=>/^gate_(north|south|east|west)_turn$/.test(n.id));
 assert.equal(retiredJunctions.length,4);assert(!nav.links.some(l=>l.some(id=>retiredJunctions.some(n=>n.id===id))),'Unexpected live dependency on obsolete gate junction');
 nav.nodes=nav.nodes.filter(n=>!retiredJunctions.some(v=>v.id===n.id));for(const n of retiredJunctions)byId.delete(n.id);
 const step=out.grid?.step||2,toPosition=v=>{const h=heightAt(v.x,v.z);assert(Number.isFinite(h),'Missing ground on Golden candidate');return {tx:Math.max(0,Math.min(Math.round(profile.width/step)-1,Math.floor((v.x+profile.width/2)/step))),tz:Math.max(0,Math.min(Math.round(profile.depth/step)-1,Math.floor((v.z+profile.depth/2)/step))),x:v.x,y:h+.1,z:v.z};};
 const edges=new Set(nav.links.map(l=>pair(...l))),edge=(a,b)=>{if(a!==b&&!edges.has(pair(a,b))){nav.links.push([a,b]);edges.add(pair(a,b));}};
 assert(byId.has('hub'));Object.assign(byId.get('hub'),toPosition(profile.hub));
 for(const gate of profile.gates){
  const route=routes.find(r=>r.side===gate.side);assert(route?.sourceCollisionAndWaterPassed===true&&!route.failure,'Unsolved Golden pedestrian route '+gate.side);
  assert(route.radius>=.48&&route.points?.length>=3&&route.points.every(v=>Number.isFinite(v.x)&&Number.isFinite(v.z)&&Math.abs(v.x)<=160&&Math.abs(v.z)<=160),'Invalid Golden route controls');
  assert(same(route.points[0],profile.hub)&&same(route.points.at(-1),gate.boundary),'Golden route changed functional ends');
  for(const v of [gate.entry,gate.gate])assert(route.points.some(p=>same(p,v)),'Golden route bypasses gate entry contract');
  const id='gate_'+gate.side;assert(byId.has(id),'Missing Golden semantic gate node');
  Object.assign(byId.get(id),toPosition(gate.boundary));
  let previous='hub';
  for(let i=1;i<route.points.length-1;i++){
   const nodeId='golden_network_'+gate.side+'_'+i;assert(!byId.has(nodeId),'Golden candidate already installed');
   const n={id:nodeId,surfaceSourcePoint:point(route.points[i]),...toPosition(route.points[i])};nav.nodes.push(n);byId.set(nodeId,n);edge(previous,nodeId);previous=nodeId;
  }edge(previous,id);
  const transition=out.transitions.find(t=>t.id===id);assert(transition?.direction===gate.side&&transition.type==='zoneGate','Missing Golden transition '+id);
  Object.assign(transition,toPosition(gate.gate));
  const zoneGate=out.zone.gates?.find(g=>g.dir===gate.side);assert(zoneGate,'Missing Golden zone gate '+gate.side);const tile=toPosition(gate.gate);Object.assign(zoneGate,{tx:tile.tx,tz:tile.tz});
  const entryKey='entryFrom'+gate.side[0].toUpperCase()+gate.side.slice(1);assert(out[entryKey],'Missing Golden arrival '+entryKey);Object.assign(out[entryKey],toPosition(gate.entry));
 }
 for(const route of auxiliary){
  if(['current-authored-stockyard-approach','current-authored-watchtower-approach','current-authored-resource-approach'].includes(route.anchorEvidence.kind))Object.assign(byId.get(route.from),toPosition(route.points[0]));
  let previous=route.from;
  for(let i=1;i<route.points.length-1;i++){
   const id='golden_aux_'+route.sourceNodeId+'_'+i;assert(!byId.has(id),'Golden auxiliary node already installed');
   const n={id,surfaceSourcePoint:point(route.points[i]),...toPosition(route.points[i])};nav.nodes.push(n);byId.set(id,n);edge(previous,id);previous=id;
  }edge(previous,route.to);
 }
 out.surfaceSource ||= {};
 out.surfaceSource.goldenRoadNavigation={schema:'roa.goldenNativeRoadNavigationCandidate.v1',candidateSHA256:hash(candidates),fieldSHA256:candidates.fieldSHA256,profileSHA256:candidates.profileSHA256,sourceDefinitionSHA256:candidates.definitionSHA256,nativeGround:candidates.nativeGround,nativeAccepted:false,changedGateEdges:8,changedFunctionalEdges:auxiliary.length,retiredJunctions,retiredEdges:oldNav.links.filter(l=>retired.has(pair(...l))||retiredAuxiliary.has(pair(...l))),functionalAnchorEvidence:auxiliary.map(r=>({id:r.from,...r.anchorEvidence})),preserved:'models, earthworks, NPC/site IDs and all unrelated navigation'};
 return out;
}
module.exports={buildDefinition};
