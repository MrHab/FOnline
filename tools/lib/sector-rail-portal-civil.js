'use strict';
// Explicit source authoring. This does not assert physical acceptance.
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const KIND='roa.authoredNative09And14RailCivilSource.v1',TRANSITION='roa.finiteRailCivilEarthworkTransition.v2';
const hash=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const key=(p,r)=>p.zoneId+'/'+r.id+'/'+Boolean(r.foreign);
const smooth=t=>{t=Math.max(0,Math.min(1,t));return t*t*(3-2*t);};
function apply(catalog,spec){
 assert.equal(spec.schema,KIND);assert.deepEqual(Object.keys(spec).sort(),['hydrology','predecessorRecords','routeFormations','routes','schema','stationCopies']);
 assert.equal(spec.routes.length,3);const ids=spec.routes.map(s=>s.routeId);
 assert.deepEqual(ids,['z_09_10_ore_freight_rail_9','z_14_10_ore_freight_rail_14__s0005108820','z_14_10_ore_freight_rail_14__s0006443341']);
 const copyIds=spec.stationCopies.map(c=>c.owner+'/'+c.routeId);assert.deepEqual(spec.stationCopies,[{owner:'z_15_10',routeId:'z_15_10_ore_freight_rail_14__mirror_00',masterRouteId:ids[2]}]);
 const records=catalog.profiles.flatMap(p=>(p.railInfrastructure||[]).filter(r=>ids.includes(r.id)||copyIds.includes(p.zoneId+'/'+r.id)).map(r=>({p,r,before:structuredClone(r)})));
 assert.deepEqual(records.map(q=>key(q.p,q.r)).sort(),spec.predecessorRecords.map(r=>r.key).sort());
 for(const q of records){const pin=spec.predecessorRecords.find(r=>r.key===key(q.p,q.r));assert.deepEqual(Object.keys(pin).sort(),['SHA256','key']);assert.equal(hash(q.r),pin.SHA256);}
 const reports=[];
 for(const intent of spec.routes){
  assert.deepEqual(Object.keys(intent).sort(),['civil','mouth','owner','routeId','shoulders']);
  const owner=catalog.profiles.find(p=>p.zoneId===intent.owner),master=records.find(q=>q.p===owner&&q.r.id===intent.routeId&&!q.r.foreign);assert(master);
  assert.equal(owner.width,320);assert.equal(owner.depth,320);assert.equal(owner.gain,160);assert.equal(owner.waterIndices?.length||0,0);const hydro=spec.hydrology.find(h=>h.owner===owner.zoneId);assert(hydro);for(const field of ['waterVertices','waterIndices','waterEdges'])assert.equal(hash(owner[field]),hydro[field+'SHA256'],'Current hydraulic source differs '+field);
  const original=master.before,n=original.points.length;let next=structuredClone(original);
  if(intent.mouth){
   const m=intent.mouth;assert.deepEqual(Object.keys(m).sort(),['currentEndIndex','newEndIndex']);
   const old=m.currentEndIndex,end=m.newEndIndex;assert(Number.isInteger(old)&&Number.isInteger(end)&&end>old&&end+1<n);
   const tunnel=next.spans.filter(s=>s.kind==='tunnel'&&s.toIndex===old&&s.portalEnd),cut=next.spans.filter(s=>s.kind==='cut'&&s.fromIndex===old+1&&s.toIndex>=end+1);assert.equal(tunnel.length,1);assert.equal(cut.length,1);
   assert.equal(tunnel[0].toIndex+1,cut[0].fromIndex);
   for(let i=old+1;i<=end;i++){assert.equal(next.points[i].kind,'cut');next.points[i].kind='tunnel';next.points[i].spanId=tunnel[0].globalId;}
   tunnel[0].toIndex=end;cut[0].fromIndex=end+1;
  }
  if(intent.civil){
   const c=intent.civil;assert.deepEqual(Object.keys(c).sort(),['endIndex','fromWeight','startIndex','toWeight']);const a=c.startIndex,b=c.endIndex;
   assert(Number.isInteger(a)&&Number.isInteger(b)&&a>0&&b>a+2&&b+1<n);assert([0,1].includes(c.fromWeight)&&[0,1].includes(c.toWeight)&&c.fromWeight!==c.toWeight);assert.equal(next.civilEarthworkTransition,undefined);
   const isRising=c.fromWeight===0,oldViaduct=next.spans.filter(s=>s.kind==='viaduct'&&s.fromIndex<=b&&s.toIndex>=a),oldFill=next.spans.filter(s=>s.kind==='fill'&&s.fromIndex<=b&&s.toIndex>=a);assert.equal(oldViaduct.length,1);assert.equal(oldFill.length,1);const v=oldViaduct[0],f=oldFill[0];
   assert.equal(next.points[a-1].kind,isRising?'viaduct':'fill');assert.equal(next.points[b+1].kind,isRising?'fill':'viaduct');
   if(isRising){assert.equal(v.toIndex+1,f.fromIndex);for(let i=v.toIndex+1;i<b;i++){next.points[i].kind='viaduct';next.points[i].spanId=v.globalId;}v.toIndex=b-1;f.fromIndex=b;v.serviceEnd=true;}
   else{assert.equal(f.toIndex+1,v.fromIndex);for(let i=a;i<v.fromIndex;i++){next.points[i].kind='viaduct';next.points[i].spanId=v.globalId;}f.toIndex=a-1;v.fromIndex=a;v.serviceStart=true;}
   next.civilEarthworkTransition={schema:TRANSITION,startMetres:next.points[a].alongMetres,endMetres:next.points[b].alongMetres,fromWeight:c.fromWeight,toWeight:c.toWeight};
  }
  for(const s of intent.shoulders){
   assert.deepEqual(Object.keys(s).sort(),['endIndex','fullFromIndex','fullUntilIndex','maximumBlend','startIndex']);assert(s.startIndex<s.fullFromIndex&&s.fullFromIndex<=s.fullUntilIndex&&s.fullUntilIndex<s.endIndex&&s.endIndex<n&&s.maximumBlend>8&&s.maximumBlend<=32);
   const cp=original.points,weight=q=>smooth((q.alongMetres-cp[s.startIndex].alongMetres)/(cp[s.fullFromIndex].alongMetres-cp[s.startIndex].alongMetres))*(1-smooth((q.alongMetres-cp[s.fullUntilIndex].alongMetres)/(cp[s.endIndex].alongMetres-cp[s.fullUntilIndex].alongMetres)));
   for(const q of next.points){const w=weight(q);if(w>0){assert(Number.isFinite(q.earthworkBlend)&&q.earthworkBlend>0);q.earthworkBlend=q.earthworkBlend+(s.maximumBlend-q.earthworkBlend)*w;}}
  }
  // All route copies use common world stations. Imported geometry, rail alignment,
  // serialized source datum and every deck height stay exactly authored.
  for(const rec of records.filter(q=>q.r.id===intent.routeId||spec.stationCopies.some(c=>c.owner===q.p.zoneId&&c.routeId===q.r.id&&c.masterRouteId===intent.routeId))){
   const {p,r,before}=rec,ratio=p.width/owner.width,byStation=new Map(next.points.map(q=>[q.alongMetres,q])),oldByStation=new Map(original.points.map(q=>[q.alongMetres,q]));assert.equal(p.depth/owner.depth,ratio);assert.equal(p.gain/owner.gain,ratio);const copied=structuredClone(before);
   for(let i=0;i<copied.points.length;i++){const b=before.points[i],a=oldByStation.get(b.alongMetres),q=byStation.get(b.alongMetres);if(!q)continue;assert.equal(a.worldX,b.worldX);assert.equal(a.worldY,b.worldY);assert(Math.abs(owner.datum+a.h/owner.gain-p.datum-b.h/p.gain)<1e-12);assert.equal(a.earthworkHalfWidth*ratio,b.earthworkHalfWidth);copied.points[i]={...b,kind:q.kind,spanId:q.spanId,earthworkBlend:q.earthworkBlend*ratio};}
   if(r.id===intent.routeId)copied.spans=structuredClone(next.spans);else for(const span of copied.spans){const indices=copied.points.map((q,i)=>q.kind===span.kind?i:-1).filter(i=>i>=0);assert(indices.length);span.fromIndex=Math.min(...indices);span.toIndex=Math.max(...indices);}
   for(const k of Object.keys(r))delete r[k];Object.assign(r,copied);if(next.civilEarthworkTransition)r.civilEarthworkTransition=structuredClone(next.civilEarthworkTransition);
   const inverse=structuredClone(r);inverse.spans=structuredClone(before.spans);for(let i=0;i<before.points.length;i++)for(const k of ['kind','spanId','earthworkBlend']){if(Object.hasOwn(before.points[i],k))inverse.points[i][k]=before.points[i][k];else delete inverse.points[i][k];}if(Object.hasOwn(before,'civilEarthworkTransition'))inverse.civilEarthworkTransition=structuredClone(before.civilEarthworkTransition);else delete inverse.civilEarthworkTransition;assert.deepEqual(inverse,before);
   const influence=[];for(let i=1;i<before.points.length;i++)if(JSON.stringify(before.points[i-1])!==JSON.stringify(r.points[i-1])||JSON.stringify(before.points[i])!==JSON.stringify(r.points[i])||r.civilEarthworkTransition&&r.points[i].alongMetres>=r.civilEarthworkTransition.startMetres&&r.points[i-1].alongMetres<=r.civilEarthworkTransition.endMetres){const a=r.points[i-1],b=r.points[i],reach=Math.max(a.earthworkHalfWidth+a.earthworkBlend,b.earthworkHalfWidth+b.earthworkBlend)+Math.SQRT2*p.width/128;influence.push({segment:i-1,bounds:{minX:Math.min(a.x,b.x)-reach,maxX:Math.max(a.x,b.x)+reach,minZ:Math.min(a.z,b.z)-reach,maxZ:Math.max(a.z,b.z)+reach}});}
   reports.push({owner:p.zoneId,routeId:r.id,foreign:!!r.foreign,predecessorSHA256:hash(before),sourceSHA256:hash(r),influence,changedRailXYZHOrStations:false,requiredPublicDownstream:['applyRailDecks','planRailSupports'],sourceAccepted:false,nativeAccepted:false});
  }
 }
 const formation=spec.routeFormations;assert.equal(formation.schema,'roa.authoredNative09FiniteRoadFormations.v1');assert.equal(formation.status,'FINITE_SOURCE_CONTROLS_PENDING_ACTUAL_COMPOSITE_AUDIT');assert.deepEqual(formation.rows.map(r=>r.roadId),['gate_north','gate_south']);const formationReports=[],formationOwners=new Map();
 for(const row of formation.rows){assert.equal(row.owner,'z_09_10');const p=catalog.profiles.find(p=>p.zoneId===row.owner),road=p.roads.find(r=>r.id===row.roadId);assert(road);assert.equal(hash(road),row.sourceRoadSHA256);assert(row.maximumAuthoredCenterGrade<=.1498&&row.maximumAuthoredCenterComfort<=.03);assert(/^[a-f0-9]{64}$/.test(row.motorCandidateSHA256));const c=row.corridor;assert.equal(c.zone,p.zoneId);assert.equal(c.id,'native09_'+row.roadId+'_finite_formation');assert.equal(c.halfWidth,4.75);assert.equal(c.blend,24);assert.equal(c.limits.length,c.points.length);assert.deepEqual(c.formationEndBlend,{schema:'roa.finiteRoadFormationEndBlend.v1',run:16});assert(!p.corridors.some(v=>v.id===c.id));assert(c.points.length>=3&&c.points.every(q=>[q.x,q.z,q.h].every(Number.isFinite)));const controls=road.points||[road.a,road.b],distance=(q,a,b)=>{const dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((q.x-a.x)*dx+(q.z-a.z)*dz)/(dx*dx+dz*dz||1)));return Math.hypot(q.x-a.x-t*dx,q.z-a.z-t*dz);};for(const q of c.points)assert(Math.min(...controls.slice(1).map((b,i)=>distance(q,controls[i],b)))<1e-9,'Finite source formation leaves the actual authored road XY');for(let i=1;i<c.points.length;i++){const a=c.points[i-1],b=c.points[i];assert.equal(c.limits[i],.1498*Math.hypot(b.x-a.x,b.z-a.z));assert(Math.abs(b.h-a.h)/Math.hypot(b.x-a.x,b.z-a.z)<=.1498,'Finite source centerline needs physical vertical redesign');if(i>1){const v=c.points[i-2],ds=Math.hypot(b.x-a.x,b.z-a.z),priorDs=Math.hypot(a.x-v.x,a.z-v.z);assert(Math.abs(((b.h-a.h)/ds-(a.h-v.h)/priorDs)/((ds+priorDs)/2))<=.03,'Finite source center comfort needs physical vertical redesign');}}p.corridors.push(structuredClone(c));formationOwners.set(c.id,{p,c:p.corridors.at(-1)});formationReports.push({owner:p.zoneId,roadId:road.id,corridorId:c.id,sourceRoadSHA256:hash(road),controlsSHA256:hash(c.points),maximumAuthoredCenterGrade:row.maximumAuthoredCenterGrade,maximumAuthoredCenterComfort:row.maximumAuthoredCenterComfort,motorCandidateSHA256:row.motorCandidateSHA256,sourceHeightQueries:0,actualCompositeAuditRequired:true});}
 // The ordinary canonical corridor producer supplies all foreign records; merge
 // only these two newly authored IDs, preserving every existing corridor.
 const formationIds=new Set(formationOwners.keys()),shells=catalog.profiles.map(p=>({...p,corridors:[]}));
 const shellOwners=new Map([...formationOwners].map(([id,{p,c}])=>[id,{p:shells.find(q=>q.zoneId===p.zoneId),c:structuredClone(c)}]));
 require('./sector-grading').shareCorridors(shells,shellOwners);
 const canonicalCopies=[];for(const p of catalog.profiles){const added=shells.find(q=>q.zoneId===p.zoneId).corridors;assert(added.every(c=>formationIds.has(c.id)));p.corridors=p.corridors.filter(c=>!formationIds.has(c.id)).concat(added);if(added.length)canonicalCopies.push({owner:p.zoneId,corridors:added.map(c=>({id:c.id,SHA256:hash(c)}))});}
 return{schema:'roa.actualNative09And14RailCivilSourceReplay.v1',intentSHA256:hash(spec),rows:reports,finiteOrdinaryRouteFormations:formationReports,canonicalOrdinaryFormationCopies:canonicalCopies,sourceHeightQueries:0,hydraulicSourceUnchanged:true,hydraulicInteractionPendingActualSourceAudit:true,sourceAccepted:false,nativeAccepted:false,worldAccepted:false};
}
module.exports={KIND,TRANSITION,apply,hash,key};

// Joined all-eight transport source is an explicit successor; legacy inputs
// execute exactly the original rail/two-road source path above.
// Pure public source authoring for the shared local transport network.
function applyJoinedMotorNetwork(catalog,network){
 assert.equal(network.schema,'roa.authoredNative09JoinedMotorNetwork.v1');assert.equal(network.owner,'z_09_10');assert.equal(network.uniqueLegs.length,6);assert.equal(network.roads.length,8);assert.equal(network.maximumMotorGrade,.1498);assert.equal(network.maximumCenterComfort,.03);assert.equal(network.minimumTurnRadius,16);assert(/^[a-f0-9]{64}$/.test(network.geometrySHA256));
 const p=catalog.profiles.find(p=>p.zoneId===network.owner);assert(p&&p.width===320&&p.depth===320&&p.gain===160);const oldRoads=new Map(p.roads.map(r=>[r.id,structuredClone(r)])),newLegs=new Map(),owners=new Map(),changed=[];
 for(const leg of network.uniqueLegs){assert.equal(leg.id,'native09_joined_'+leg.name);assert(!newLegs.has(leg.name));assert(leg.points.length>=3);for(const q of leg.points)assert([q.x,q.z,q.h].every(Number.isFinite));for(let i=1;i<leg.points.length;i++)assert(Math.hypot(leg.points[i].x-leg.points[i-1].x,leg.points[i].z-leg.points[i-1].z)>1e-6,'Joined source has duplicate fold points');assert.equal(leg.halfWidth,4.75);assert(Number.isFinite(leg.blend)&&leg.blend>0&&leg.blend<=32);newLegs.set(leg.name,leg);}
 for(const row of network.roads){const before=oldRoads.get(row.id);assert(before);assert.equal(hash(before),row.beforeSHA256,'Joined motor source road differs');assert(['road','track'].includes(before.type));assert.equal(row.type,before.type);assert.equal(row.halfWidth,before.halfWidth);assert(row.points.length>=3);for(const q of row.points)assert(Number.isFinite(q.x)&&Number.isFinite(q.z));const old=before.points||[before.a,before.b],next=row.points;for(const side of[0,1]){const a=side?old.at(-1):old[0],b=side?next.at(-1):next[0];if(Math.abs(a.x)===p.width/2||Math.abs(a.z)===p.depth/2)assert.deepEqual(b,{x:a.x,z:a.z},'Paired boundary endpoint must stay exact');}assert(row.legNames.every(id=>newLegs.has(id)));const road=p.roads.find(r=>r.id===row.id);road.points=structuredClone(next);if(Object.hasOwn(road,'a'))road.a={...next[0]};if(Object.hasOwn(road,'b'))road.b={...next.at(-1)};changed.push({roadId:row.id,beforeSHA256:hash(before),sourceSHA256:hash(road),legNames:row.legNames});}
 assert.deepEqual([...changed.map(r=>r.roadId)].sort(),['gate_east','gate_north','gate_south','gate_west','tesma_service_road_3','tesma_service_road_4','tract_main_3','tract_main_4']);
 for(const leg of newLegs.values()){const points=leg.points.map(q=>({...q})),corridor={zone:p.zoneId,id:leg.id,halfWidth:leg.halfWidth,blend:leg.blend,points,limits:points.map((q,i)=>i?.1498*Math.hypot(q.x-points[i-1].x,q.z-points[i-1].z):0)};if(leg.formationEndBlend!=null){assert.deepEqual(leg.formationEndBlend,{schema:'roa.finiteRoadFormationEndBlend.v1',run:16});corridor.formationEndBlend={...leg.formationEndBlend};}owners.set(corridor.id,{p,c:corridor});}
 // Exactly one canonical corridor per physical shared leg. Roads may share a
 // leg; its height is therefore never independently averaged against itself.
 const retired=new Set(['native09_gate_north_finite_formation','native09_gate_south_finite_formation']),newIds=new Set([...owners.keys()]),shells=catalog.profiles.map(q=>({...q,corridors:[]})),shellOwners=new Map([...owners].map(([id,{p,c}])=>[id,{p:shells.find(q=>q.zoneId===p.zoneId),c:structuredClone(c)}]));require('./sector-grading').shareCorridors(shells,shellOwners);
 const copies=[];for(const profile of catalog.profiles){const added=shells.find(q=>q.zoneId===profile.zoneId).corridors;assert(added.every(c=>newIds.has(c.id)));const before=profile.corridors||[];profile.corridors=before.filter(c=>!retired.has(c.id)&&!newIds.has(c.id)).concat(added);if(added.length||before.some(c=>retired.has(c.id)))copies.push({owner:profile.zoneId,corridors:added.map(c=>({id:c.id,SHA256:hash(c)}))});}
 return{schema:'roa.actualNative09JoinedMotorNetworkSource.v1',networkSHA256:hash(network),geometrySHA256:network.geometrySHA256,numericalCandidateSHA256:network.numericalCandidateSHA256??null,roadRows:changed,canonicalCopies:copies,uniquePhysicalLegs:6,transportRoads:8,sourceHeightQueries:0,fullSourceMotorGradeComfortAndContactStillRequired:true,sourceAccepted:false,nativeAccepted:false,worldAccepted:false};
}
module.exports.applyJoinedMotorNetwork=applyJoinedMotorNetwork;

const priorJoinedPortalApply=module.exports.apply;
module.exports.apply=function(catalog,spec){if(!spec.joinedMotorNetwork)return priorJoinedPortalApply(catalog,spec);const old={...spec};delete old.joinedMotorNetwork;const result=priorJoinedPortalApply(catalog,old);return{...result,joinedMotorNetwork:applyJoinedMotorNetwork(catalog,spec.joinedMotorNetwork)};};

// Finite at-grade motor/rail terminal shoulder. The real 2.5m rail slab/core
// retains an additional 0.5m source margin; only its earthwork shoulder changes.
function applyFiniteTerminalShoulder(catalog,intent){
 if(intent===undefined)return null;
 assert.equal(intent.schema,'roa.finiteRailRoadTerminalShoulder.v1');assert.equal(intent.beforeCoreMetres,6);assert.equal(intent.coreMetres,3);assert.equal(intent.physicalRailHalfWidthMetres,2.5);assert.equal(intent.physicalCoreMarginMetres,.5);assert.deepEqual(intent.sourceRoadIds,['ore_connector_0','ore_freight_rail_9','ore_freight_rail_authored']);
 const a=intent.worldStationStart,b=intent.worldStationFullFrom,c=intent.worldStationFullUntil,d=intent.worldStationEnd;assert([a,b,c,d].every(Number.isFinite)&&a<b&&b<c&&c<d&&b-a>=25&&d-c>=15);const records=[];
 for(const p of catalog.profiles)for(const r of p.railInfrastructure||[])if(intent.sourceRoadIds.includes(r.sourceRoadId))records.push({p,r});
 assert.equal(records.length,intent.records.length);const report=[];
 for(const{p,r}of records){const guard=intent.records.find(q=>q.owner===p.zoneId&&q.routeId===r.id);assert(guard);assert.equal(hash(r),guard.beforeSHA256,'Terminal rail shoulder source differs');assert.equal(r.halfWidth,2.5);const before=structuredClone(r),changes=[];
  for(let i=0;i<r.points.length;i++){const q=r.points[i],s=q.alongMetres,w=smooth((s-a)/(b-a))*(1-smooth((s-c)/(d-c)));if(w===0)continue;assert(['atGrade','cut','fill'].includes(q.kind),'Finite shoulder cannot narrow tunnel/viaduct structure');assert.equal(q.earthworkHalfWidth,6);q.earthworkHalfWidth=6+(3-6)*w;assert(q.earthworkHalfWidth>=r.halfWidth+.5);changes.push({index:i,alongMetres:s,before:6,after:q.earthworkHalfWidth});}
  const inverse=structuredClone(r);for(const q of inverse.points)q.earthworkHalfWidth=6;assert.deepEqual(inverse,before,'Only real earthwork core width may change');const influence=[];for(let i=1;i<r.points.length;i++)if(before.points[i-1].earthworkHalfWidth!==r.points[i-1].earthworkHalfWidth||before.points[i].earthworkHalfWidth!==r.points[i].earthworkHalfWidth){const x=r.points[i-1],y=r.points[i],reach=Math.max(6+x.earthworkBlend,6+y.earthworkBlend);influence.push({segment:i-1,minX:Math.min(x.x,y.x)-reach,maxX:Math.max(x.x,y.x)+reach,minZ:Math.min(x.z,y.z)-reach,maxZ:Math.max(x.z,y.z)+reach});}
  report.push({owner:p.zoneId,routeId:r.id,beforeSHA256:hash(before),afterSHA256:hash(r),changes,influence,railXYZHNativeSizeAndKindsUnchanged:true,actualFullWidthAndRailContactStillRequired:true});
 }
 return{schema:intent.schema,rows:report,sourceHeightQueries:0,sourceAccepted:false,nativeAccepted:false};
}
const priorTerminalJoined=module.exports.applyJoinedMotorNetwork,priorTerminalApply=module.exports.apply;
module.exports.applyJoinedMotorNetwork=function(catalog,network){const shoulder=applyFiniteTerminalShoulder(catalog,network.finiteRailRoadTerminalShoulder);return{...priorTerminalJoined(catalog,network),finiteRailRoadTerminalShoulder:shoulder};};
module.exports.apply=function(catalog,spec){const result=priorTerminalApply(catalog,spec);if(!spec.joinedMotorNetwork)return result;return{...result,finiteRailRoadTerminalShoulder:applyFiniteTerminalShoulder(catalog,spec.joinedMotorNetwork.finiteRailRoadTerminalShoulder)};};
module.exports.applyFiniteTerminalShoulder=applyFiniteTerminalShoulder;
