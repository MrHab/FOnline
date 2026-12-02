'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),crypto=require('node:crypto');
const {audit,project}=require('./lib/road-network-topology'),{shape,digest}=require('./lib/world-road-network-plan');
const {zoneRoadRoute}=require('../src/server/zone-road-route');
const c=require('../data/kromka/sector-surfaces.json'),plan=require('../data/kromka/world-road-network-plan.json'),graph=require('../data/kromka/zone-graph.json');
assert.equal(c.worldRoadNetwork.planSHA256,digest(plan));
const nativeDir=process.env.ROA_ROAD_NETWORK_WORK||'D:/FOnline-work-runtime/road-network-oct25';
const read=file=>JSON.parse(fs.readFileSync(file,'utf8')),fileSHA=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const survey=fs.readFileSync(nativeDir+'/native-survey.jsonl','utf8').trim().split('\n').map(JSON.parse),rows=new Map(survey.flatMap(z=>z.roads.map(r=>[z.zoneId+'/'+r.id,r])));
assert.equal(survey.length,c.profiles.length);
const packets=fs.readFileSync(nativeDir+'/connection-ground.jsonl','utf8').trim().split('\n').map(JSON.parse),ground=new Map(packets.map(p=>[p.zoneId,require('./lib/saved-road-ground').sampler(p)]));
for(const action of plan.connect)assert.equal(digest(packets.find(p=>p.zoneId===action.zoneId)),action.nativeGroundSHA256);
let legacyEvidence=null;
if(plan.legacyAdapter){
 const adapter=plan.legacyAdapter,p=c.profiles.find(p=>p.zoneId===adapter.zoneId),def=read('data/zones/authored/'+adapter.zoneId+'.json');
 assert(p?.legacyDam&&adapter.transport==='pedestrian','Legacy adapter owner/transport differs');
 const packetFile=nativeDir+'/golden-native-ground.json',packet=read(packetFile),candidateFile=nativeDir+'/golden-road-candidates.json',candidate=read(candidateFile);
 const proof=read(nativeDir+'/golden-candidates-native-report.json'),candidateDefFile=nativeDir+'/candidate-golden-definition.json',candidateDef=read(candidateDefFile);
 assert.equal(proof.schema,'roa.goldenRoadCandidatesNative.v1');assert.equal(proof.nativeAccepted,true,'Legacy native movement has not been accepted');
 assert.equal(proof.failure,null);assert.equal(proof.nativeRuntimePrepared,true);assert.equal(packet.schema,'roa.goldenNativeRuntimeGround.v1');
 assert.equal(packet.zoneId,adapter.zoneId);assert.equal(packet.nativeRuntimePrepared,true);
 assert.equal(proof.nativeGroundFileSHA256,fileSHA(packetFile),'Golden native support bytes changed after movement proof');
 assert.equal(proof.candidateFileSHA256,fileSHA(candidateFile),'Golden candidate geometry changed after movement proof');
 assert.equal(proof.candidateDefinitionFileSHA256,fileSHA(candidateDefFile),'Golden candidate navigation changed after movement proof');
 assert.equal(proof.canonicalReliefAssetSHA256,fileSHA('unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset'),'Canonical runtime relief changed after movement proof');
 for(const key of ['oldDefinitionFileSHA256','canonicalReliefAssetSHA256','sourceSceneDependencyHash'])assert.equal(proof[key],packet[key],'Legacy native source binding differs: '+key);
 assert.equal(candidate.nativeGround.SHA256,fileSHA(packetFile),'Legacy planner used a different native ground packet');
 assert.equal(candidate.nativeGround.sourceSceneDependencyHash,packet.sourceSceneDependencyHash);
 assert.equal(packet.oldDefinitionCanonicalSHA256,candidate.definitionSHA256);assert.equal(adapter.sourceDefinitionSHA256,candidate.definitionSHA256);
 assert.equal(adapter.sourceProfileSHA256,candidate.profileSHA256);assert.equal(adapter.fieldSHA256,candidate.fieldSHA256);assert.equal(candidate.fieldSHA256,digest(c.relief));
 assert.equal(c.worldRoadNetwork.legacyAdapter.nativeSupportSHA256,digest(packet),'Published native support binding differs');
 assert.deepEqual(c.worldRoadNetwork.legacyAdapter.roads,adapter.roads.map(r=>r.id));
 const expectedDef=structuredClone(candidateDef);expectedDef.sectorSurfaceVersion=c.sourceHash;expectedDef.surfaceSource.goldenRoadNavigation.nativeAccepted=true;
 assert.deepEqual(def,expectedDef,'Installed Golden gameplay differs from the accepted candidate definition');
 assert.equal(def.surfaceSource.goldenRoadNavigation.candidateSHA256,digest(candidate));
 assert.equal(def.surfaceSource.goldenRoadNavigation.nativeAccepted,true);assert.equal(def.sectorSurfaceVersion,c.sourceHash);
 for(const road of adapter.roads)assert.deepEqual(shape(p.roads.find(r=>r.id===road.id)),shape(road),'Installed legacy road differs: '+road.id);
 const measured=[...proof.routes,...proof.auxiliaryRoutes,...proof.changedAdjacentLinks];
 assert.equal(proof.routes.length,4);assert.equal(proof.auxiliaryRoutes.length,candidate.auxiliaryRoutes.length);
 const finitePoint=v=>Number.isFinite(v?.x)&&Number.isFinite(v?.z),same=(a,b)=>Math.fround(a.x)===Math.fround(b.x)&&Math.fround(a.z)===Math.fround(b.z);
 for(const row of measured){
  assert(row.nativeAccepted===true&&row.nativeRuntimePrepared===true&&row.radius>=.48&&row.points.length>=2&&row.points.every(finitePoint),'Unaccepted legacy path '+row.id);
  assert.equal(row.wholeWidthSurvey.centerAndBothFullWidthEdgesDry,true,'Legacy full-width support absent '+row.id);
  assert.equal(row.movement.length,2);assert.equal(new Set(row.movement.map(m=>m.reverse)).size,2);
  for(const movement of row.movement)assert(movement.completed===true&&movement.nativeSpawn===true&&movement.physicsOverrides===false,'Legacy movement is not original supported capsule motion '+row.id);
 }
 const expectedRoads=[...candidate.routes.filter(r=>r.transport==='pedestrian').map(r=>({id:'gate_'+r.side,...r})),...candidate.auxiliaryRoutes,...proof.changedAdjacentLinks.map(r=>({id:'golden_'+r.id,...r}))];
 // Bind each published road to its exact accepted Float32 path, including all retained native site roads.
 for(const road of adapter.roads){
  const id=road.id.startsWith('gate_')?'golden_network_'+road.id.slice(5):road.id.startsWith('golden_retained_')?road.id.slice(7):road.id;
  const rows=measured.filter(r=>r.id===id);assert.equal(rows.length,1,'Missing unique native path proof '+road.id);
  assert.equal(Math.fround(rows[0].radius),Math.fround(road.halfWidth));assert.equal(rows[0].points.length,road.points.length);
  assert(road.points.every((v,i)=>same(v,rows[0].points[i])),'Published legacy path moved from measured geometry '+road.id);
 }
 assert.equal(adapter.roads.length,expectedRoads.length,'Legacy road set omitted an accepted functional path');
 ground.set(p.zoneId,require('./lib/saved-road-ground').sampler(packet));
 const nav=def.zone.nav,byId=new Map(nav.nodes.map(n=>[n.id,n])),hub=byId.get('hub');assert(hub);assert.equal(byId.size,nav.nodes.length);
 const point=n=>({x:n.x??(n.tx+.5)*2-p.width/2,z:n.z??(n.tz+.5)*2-p.depth/2});
 const adjacency=new Map(nav.nodes.map(n=>[n.id,[]]));
 const acceptedSegments=measured.flatMap(r=>r.points.slice(1).map((b,i)=>[r.points[i],b]));
 for(const [a,b] of nav.links){
  assert(byId.has(a)&&byId.has(b),'Legacy navigation names an absent functional node');adjacency.get(a).push(b);adjacency.get(b).push(a);
  const from=point(byId.get(a)),to=point(byId.get(b));
  assert(acceptedSegments.some(([x,y])=>same(from,x)&&same(to,y)||same(from,y)&&same(to,x)),'Legacy nav edge lacks actual bidirectional capsule proof: '+a+'/'+b);
 }
 const reachable=new Set(['hub']),pending=['hub'];while(pending.length)for(const next of adjacency.get(pending.pop()))if(!reachable.has(next)){reachable.add(next);pending.push(next);}
 assert.equal(reachable.size,nav.nodes.length,'An active Golden functional node is graph-isolated');
 for(const node of nav.nodes){
  const route=zoneRoadRoute(nav,node,'hub');assert(route.length,'Server road routing cannot reach Golden hub from '+node.id);
  assert.deepEqual(route[0],{tx:node.tx,tz:node.tz},'Routing snapped away from isolated functional node '+node.id);
  assert.deepEqual(route.at(-1),{tx:hub.tx,tz:hub.tz},'Server route ends outside the Golden hub '+node.id);
  assert(Number.isFinite(ground.get(p.zoneId).height(point(node).x,point(node).z)),'Functional node has no actual native support '+node.id);
 }
 const opposite={north:'south',south:'north',east:'west',west:'east'},upper=side=>side[0].toUpperCase()+side.slice(1);
 const tile=v=>({tx:Math.max(0,Math.min(p.width/2-1,Math.floor((v.x+p.width/2)/2))),tz:Math.max(0,Math.min(p.depth/2-1,Math.floor((v.z+p.depth/2)/2)))});
 const position=(actual,expected,label)=>{assert(actual&&Math.abs(actual.x-expected.x)<1e-5&&Math.abs(actual.z-expected.z)<1e-5,label+' differs from actual gate position');};
 for(const gate of p.gates){
  const id='gate_'+gate.side,node=byId.get(id),edge=graph.zones.find(z=>z.id===p.zoneId).edges[gate.side],transition=def.transitions.find(t=>t.id===id),zoneGate=def.zone.gates.find(g=>g.dir===gate.side);
  assert(edge.open&&graph.zones.find(z=>z.id===edge.to).edges[opposite[gate.side]].open,'A published Golden road leads into a closed world gate');
  position(node,gate.boundary,id+'/nav');assert.deepEqual({tx:node.tx,tz:node.tz},tile(gate.boundary));
  assert.equal(transition.type,'zoneGate');assert.equal(transition.direction,gate.side);assert.equal(transition.to,edge.to);assert.equal(transition.entryKey,'entryFrom'+upper(opposite[gate.side]));
  position(transition,gate.gate,id+'/transition');assert.deepEqual({tx:transition.tx,tz:transition.tz},tile(gate.gate));
  assert.equal(zoneGate.to,edge.to);assert.equal(zoneGate.road,true);assert.deepEqual({tx:zoneGate.tx,tz:zoneGate.tz},tile(gate.gate));assert.equal(zoneGate.halfWidthTiles,transition.halfWidthTiles);
  const entry=def['entryFrom'+upper(gate.side)];position(entry,gate.entry,id+'/arrival');assert.deepEqual({tx:entry.tx,tz:entry.tz},tile(gate.entry));
  const neighbour=read('data/zones/authored/'+edge.to+'.json'),back=neighbour.transitions.find(t=>t.id==='gate_'+opposite[gate.side]);
  assert(back&&back.to===p.zoneId&&back.entryKey==='entryFrom'+upper(gate.side),'Neighbour does not arrive through the matching Golden entrance');
  const otherProfile=c.profiles.find(q=>q.zoneId===edge.to),otherGate=otherProfile.gates.find(g=>g.side===opposite[gate.side]);
  position(neighbour[transition.entryKey],otherGate.entry,id+'/neighbour arrival');
  for(const target of [node,transition,entry])assert(Math.abs(target.y-ground.get(p.zoneId).height(target.x,target.z)-.1)<.002,'Golden gate height does not match actual native support '+id);
 }
 legacyEvidence={zoneId:p.zoneId,roads:adapter.roads.length,functionalNodes:nav.nodes.length,acceptedNativePaths:measured.length,nativeGroundFileSHA256:proof.nativeGroundFileSHA256};
}
const topology=audit(c,graph,{heightAt:(p,v,r)=>{
 if(ground.has(p.zoneId)){const h=ground.get(p.zoneId).height(v.x,v.z);assert(Number.isFinite(h));return h;}
 const row=rows.get(p.zoneId+'/'+r.id);assert(row,'Road absent from actual native survey');let best=null;
 for(let i=1;i<row.samples.length;i++){const a=row.samples[i-1],b=row.samples[i];if(a[2]===null||b[2]===null)continue;const hit=project(v,{x:a[0],z:a[1]},{x:b[0],z:b[1]});if(!best||hit.distance<best.distance)best={distance:hit.distance,h:a[2]+(b[2]-a[2])*hit.t};}
 assert(best&&best.distance<.005,'Native route interpolation misses actual road');return best.h;
}});
assert.equal(topology.components.length,1,'Saved height layers leave road source disconnected');
if(plan.legacyAdapter)assert.equal(topology.unpairedGates.length,0,'A legacy road/world gate remains unpaired');
for(const a of plan.retire)assert(!c.profiles.find(p=>p.zoneId===a.zoneId).roads.some(r=>r.id===a.roadId));
for(const a of plan.connect){
 const p=c.profiles.find(p=>p.zoneId===a.zoneId),def=require('../data/zones/authored/'+a.zoneId+'.json');
 assert.deepEqual(shape(p.roads.find(r=>r.id===a.route.id)),shape(a.route));assert.equal(def.sectorSurfaceVersion,c.sourceHash);
 const target=a.anchors.at(-1).roadId,byId=new Map(def.zone.nav.nodes.map(n=>[n.id,n]));
 for(const n of def.zone.nav.nodes.filter(n=>n.id.startsWith('network_'))){const route=zoneRoadRoute(def.zone.nav,n,target);assert(route.length,'Server road routing cannot reach existing gate '+n.id);assert.deepEqual(route.at(-1),{tx:byId.get(target).tx,tz:byId.get(target).tz});}
}
for(const [id,side]of[['z_09_13','east'],['z_10_13','west'],['z_10_13','south'],['z_10_14','north']])assert.equal(graph.zones.find(z=>z.id===id).edges[side].open,false,'Dam cleanup gate reopened');
fs.writeFileSync(nativeDir+'/native-topology-after.json',JSON.stringify(topology,null,2));
console.log(JSON.stringify({passed:true,routes:topology.routes,nativeHeightComponents:topology.components.map(r=>r.length),legacyNativeAdapterGates:topology.unpairedGates,legacyEvidence,sourceHash:c.sourceHash}));
