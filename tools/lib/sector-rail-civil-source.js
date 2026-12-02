'use strict';
// Finite rail civil source. This installs a real deck/formation transition;
// callers must run the ordinary deck and pier planners afterwards.
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const KIND='roa.finiteRailCivilEarthworkTransition.v1',digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
function validateTransition(t){
 assert(t&&t.schema===KIND,'Unknown rail civil transition');
 assert.deepEqual(Object.keys(t).sort(),['endMetres','schema','startMetres']);
 assert(Number.isFinite(t.startMetres)&&Number.isFinite(t.endMetres)&&t.endMetres>t.startMetres,'Invalid finite rail interval');
 return t;
}
function applyRailCivilTransitions(catalog,rows){
 if(rows===undefined)return{applied:false,rows:[]};
 assert(Array.isArray(rows)&&rows.length>0,'Empty civil source intent must be absent');
 const seen=new Set(),reports=[];
 for(const spec of rows){
  assert.equal(spec.schema,'roa.authoredFiniteRailCivilSource.v1');
  assert.deepEqual(Object.keys(spec).sort(),['endIndex','owner','predecessorRouteSHA256','routeId','schema','startIndex','transition']);
  const key=spec.owner+'/'+spec.routeId;assert(!seen.has(key));seen.add(key);
  const p=catalog.profiles.find(p=>p.zoneId===spec.owner);assert(p,'Missing rail civil owner');
  assert.equal(p.waterIndices?.length||0,0,'Civil rail needs explicit dry source');assert.equal(p.waterEdges?.length||0,0);
  const matches=(p.railInfrastructure||[]).filter(r=>r.id===spec.routeId&&!r.foreign);assert.equal(matches.length,1);
  const route=matches[0];assert.equal(digest(route),spec.predecessorRouteSHA256,'Rail civil predecessor differs');
  assert(!route.civilEarthworkTransition,'Duplicate civil transition');
  const points=route.points,start=spec.startIndex,end=spec.endIndex,t=validateTransition(spec.transition);
  assert(Number.isInteger(start)&&Number.isInteger(end)&&start>=1&&end>start+2&&end+1<points.length);
  assert.equal(points[start].alongMetres,t.startMetres);assert.equal(points[end].alongMetres,t.endMetres);
  assert.equal(points[start].kind,'viaduct');assert.equal(points[start-1].kind,'viaduct');
  assert.equal(points[end].kind,'fill');assert.equal(points[end+1].kind,'fill');
  const viaducts=route.spans.filter(s=>s.kind==='viaduct'&&s.fromIndex<=start&&s.toIndex>=start),fills=route.spans.filter(s=>s.kind==='fill'&&s.fromIndex>start&&s.fromIndex<end&&s.toIndex>=end);
  assert.equal(viaducts.length,1);assert.equal(fills.length,1);const v=viaducts[0],f=fills[0];assert.equal(v.toIndex+1,f.fromIndex);
  for(let i=start;i<end;i++)assert(points[i].kind==='viaduct'||points[i].kind==='fill');
  // The new finite influence (14 native metres here) must remain entirely in
  // the authored owner. Foreign copies then remain exact source predecessors.
  const active=points.slice(start,end+1),reach=Math.max(...active.map(q=>(q.earthworkHalfWidth??route.halfWidth)+(q.earthworkBlend??8)))+3;
  assert(active.every(q=>Math.abs(q.x)+reach<p.width/2&&Math.abs(q.z)+reach<p.depth/2),'Finite civil source reaches another owner; explicit joint intent required');
  const prior=structuredClone(route),oldEnd=v.toIndex;
  for(let i=oldEnd+1;i<end;i++){points[i].kind='viaduct';points[i].spanId=v.globalId;}
  v.toIndex=end-1;f.fromIndex=end;v.serviceEnd=true;
  route.civilEarthworkTransition=structuredClone(t);
  // Numerical alignment/traffic controls and all unrelated rail data are exact.
  const inverse=structuredClone(route);delete inverse.civilEarthworkTransition;
  for(let i=oldEnd+1;i<end;i++){inverse.points[i].kind=prior.points[i].kind;inverse.points[i].spanId=prior.points[i].spanId;}
  inverse.spans=structuredClone(prior.spans);assert.deepEqual(inverse,prior);
  reports.push({owner:p.zoneId,routeId:route.id,predecessorSHA256:digest(prior),sourceSHA256:digest(route),transition:structuredClone(t),deckSpan:{id:v.id,fromIndex:v.fromIndex,toIndex:v.toIndex},requiredPublicDownstream:['applyRailDecks','planRailSupports'],changedRailXZOrH:false,foreignRecordsChanged:false,sourceAccepted:false,nativeAccepted:false});
 }
 return{applied:true,rows:reports};
}
module.exports={KIND,validateTransition,applyRailCivilTransitions};

// Explicit finite cross-section authoring. The old civil producer above is
// retained verbatim; default/v1 callers execute precisely that original path.
const JOINT_CIVIL='roa.authoredFiniteRailCivilSource.v2',SHOULDER='roa.finiteJointRailEarthworkShoulder.v1';
function extendRailEarthworkShoulder(catalog,spec){
 assert.equal(spec.schema,JOINT_CIVIL);const s=spec.earthworkShoulder;
 assert(s&&s.schema===SHOULDER);assert.deepEqual(Object.keys(s).sort(),['dataOnlyOwners','endMetres','foreignCivilCopies','fullFromMetres','fullUntilMetres','maximumBlend','physicalOwners','schema','sourceRecords','sourceRoadIds','startMetres']);
 assert([s.startMetres,s.fullFromMetres,s.fullUntilMetres,s.endMetres,s.maximumBlend].every(Number.isFinite));assert(s.startMetres<s.fullFromMetres&&s.fullFromMetres<=s.fullUntilMetres&&s.fullUntilMetres<s.endMetres&&s.maximumBlend>8);
 assert.deepEqual(s.physicalOwners,['z_04_10','z_05_10']);assert.deepEqual(s.dataOnlyOwners,['z_06_10']);assert.deepEqual(s.sourceRoadIds,['ore_freight_rail_4','ore_freight_rail_5','ore_freight_rail_6']);
 const smooth=(a,b,v)=>{const t=Math.max(0,Math.min(1,(v-a)/(b-a)));return t*t*(3-2*t);},weight=v=>smooth(s.startMetres,s.fullFromMetres,v)*(1-smooth(s.fullUntilMetres,s.endMetres,v)),by=new Map(catalog.profiles.map(p=>[p.zoneId,p])),key=(p,r)=>p.zoneId+'/'+r.id+'/'+Boolean(r.foreign),records=[];
 for(const p of catalog.profiles)for(const r of p.railInfrastructure||[])if(s.sourceRoadIds.includes(r.sourceRoadId)&&r.points.some(q=>weight(q.alongMetres)>0))records.push({p,r,key:key(p,r),before:structuredClone(r)});
 assert.deepEqual(records.map(q=>q.key).sort(),s.sourceRecords.map(q=>q.key).sort(),'Unexpected finite rail source/copy membership');
 for(const q of records){const expected=s.sourceRecords.find(r=>r.key===q.key);assert.equal(digest(q.r),expected.predecessorSHA256,'Stale finite shoulder rail source');assert.equal(q.p.width,320);assert.equal(q.p.depth,320);assert.equal(q.p.gain,160);assert.equal(q.p.waterIndices?.length||0,0);assert.equal(q.p.waterEdges?.length||0,0);}
 assert.equal(spec.owner,'z_04_10');assert.equal(spec.routeId,'z_04_10_ore_freight_rail_4');assert.deepEqual(s.foreignCivilCopies,[{owner:'z_05_10',routeId:spec.routeId}]);for(const r of s.sourceRecords)assert.deepEqual(Object.keys(r).sort(),['key','predecessorSHA256']);const owner=by.get(spec.owner),master=(owner.railInfrastructure||[]).find(r=>r.id===spec.routeId&&!r.foreign);assert(master);assert.deepEqual(master.civilEarthworkTransition,spec.transition);
 for(const copy of s.foreignCivilCopies){assert.deepEqual(Object.keys(copy).sort(),['owner','routeId']);const p=by.get(copy.owner),r=(p?.railInfrastructure||[]).find(r=>r.id===copy.routeId&&r.foreign);assert(p&&r&&copy.routeId===master.id);assert.equal(r.points.length,master.points.length);for(let i=0;i<r.points.length;i++){const a=master.points[i],b=r.points[i];assert.equal(a.alongMetres,b.alongMetres);assert.equal(a.worldX,b.worldX);assert.equal(a.worldY,b.worldY);assert(Math.abs(owner.datum+a.h/owner.gain-p.datum-b.h/p.gain)<1e-12);b.kind=a.kind;b.spanId=a.spanId;}r.spans=structuredClone(master.spans);r.civilEarthworkTransition=structuredClone(master.civilEarthworkTransition);}
 const rows=[];for(const q of records){const {p,r,before}=q;for(const point of r.points){const w=weight(point.alongMetres);if(w>0){const old=point.earthworkBlend??8;assert(old===8,'Unexpected predecessor cross-section blend');point.earthworkBlend=old+(s.maximumBlend-old)*w;}}
  const modifiedSegments=[];for(let i=1;i<r.points.length;i++){const a=r.points[i-1],b=r.points[i];if(a.earthworkBlend===before.points[i-1].earthworkBlend&&b.earthworkBlend===before.points[i].earthworkBlend)continue;const reach=Math.max((a.earthworkHalfWidth??r.halfWidth)+(a.earthworkBlend??8),(b.earthworkHalfWidth??r.halfWidth)+(b.earthworkBlend??8))+3;const box={minX:Math.min(a.x,b.x)-reach,maxX:Math.max(a.x,b.x)+reach,minZ:Math.min(a.z,b.z)-reach,maxZ:Math.max(a.z,b.z)+reach};if(s.dataOnlyOwners.includes(p.zoneId))assert(box.maxX<-p.width/2||box.minX>p.width/2||box.maxZ<-p.depth/2||box.minZ>p.depth/2,'Declared data-only rail source reaches actual owner surface');modifiedSegments.push({index:i-1,influenceBounds:box});}
  const inverse=structuredClone(r);for(let i=0;i<inverse.points.length;i++){inverse.points[i].earthworkBlend=before.points[i].earthworkBlend;if(!Object.hasOwn(before.points[i],'earthworkBlend'))delete inverse.points[i].earthworkBlend;inverse.points[i].kind=before.points[i].kind;inverse.points[i].spanId=before.points[i].spanId;}inverse.spans=structuredClone(before.spans);if(Object.hasOwn(before,'civilEarthworkTransition'))inverse.civilEarthworkTransition=structuredClone(before.civilEarthworkTransition);else delete inverse.civilEarthworkTransition;assert.deepEqual(inverse,before,'Finite shoulder changed an unowned rail field');
  rows.push({owner:p.zoneId,routeId:r.id,foreign:Boolean(r.foreign),predecessorSHA256:digest(before),sourceSHA256:digest(r),modifiedSegments,physicalOwner:s.physicalOwners.includes(p.zoneId),dataOnlyOwner:s.dataOnlyOwners.includes(p.zoneId),railXZAndDeckHExact:true,sourceAccepted:false,nativeAccepted:false});}
 return{schema:'roa.actualFiniteJointRailShoulderReplay.v1',rows,physicalOwners:s.physicalOwners,dataOnlyOwners:s.dataOnlyOwners,fullOutsideOwnerAuditRequired:true,sourceAccepted:false,nativeAccepted:false};
}
const legacyRailCivilProducer=module.exports.applyRailCivilTransitions;
module.exports.applyRailCivilTransitions=function(catalog,rows){if(!rows?.some(r=>r.schema===JOINT_CIVIL))return legacyRailCivilProducer(catalog,rows);assert.equal(rows.length,1,'Joint civil source requires its explicit single authored source');const spec=rows[0];assert.equal(spec.schema,JOINT_CIVIL);assert.deepEqual(Object.keys(spec).sort(),['earthworkShoulder','endIndex','owner','predecessorRouteSHA256','routeId','schema','startIndex','transition']);const old={...spec,schema:'roa.authoredFiniteRailCivilSource.v1'};delete old.earthworkShoulder;const result=legacyRailCivilProducer(catalog,[old]),joint=extendRailEarthworkShoulder(catalog,spec);return{...result,rows:result.rows.map(r=>({...r,foreignRecordsChanged:true})),jointShoulder:joint};};
module.exports.extendRailEarthworkShoulder=extendRailEarthworkShoulder;

// Optional exact tunnel-mouth authoring after the original complete civil source.
const priorRail6CivilSource=module.exports.applyRailCivilTransitions;
module.exports.applyFiniteRail6TunnelMouth=require('./sector-rail-tunnel-mouth').apply;
module.exports.applyRailCivilTransitions=function(catalog,rows){if(!rows?.some(r=>r.schema==='roa.authoredFiniteRailCivilSource.v3'))return priorRail6CivilSource(catalog,rows);assert.equal(rows.length,1,'Finite rail6 source requires explicit single civil intent');const spec=rows[0];assert.equal(spec.schema,'roa.authoredFiniteRailCivilSource.v3');assert.deepEqual(Object.keys(spec).sort(),['earthworkShoulder','endIndex','owner','predecessorRouteSHA256','routeId','schema','startIndex','transition','tunnelMouth']);const old={...spec,schema:JOINT_CIVIL};delete old.tunnelMouth;const result=priorRail6CivilSource(catalog,[old]);const tunnelMouth=module.exports.applyFiniteRail6TunnelMouth(catalog,spec.tunnelMouth);return{...result,tunnelMouth};};

// Explicit09/14 remediation follows the unchanged prior civil source.
const priorPortalCivilSource=module.exports.applyRailCivilTransitions;
module.exports.applyRailCivilTransitions=function(catalog,rows){if(!rows?.some(r=>r.schema==='roa.authoredFiniteRailCivilSource.v4'))return priorPortalCivilSource(catalog,rows);assert.equal(rows.length,1);const spec=rows[0];assert.deepEqual(Object.keys(spec).sort(),['earthworkShoulder','endIndex','owner','portalRemediation','predecessorRouteSHA256','routeId','schema','startIndex','transition','tunnelMouth']);const old={...spec,schema:'roa.authoredFiniteRailCivilSource.v3'};delete old.portalRemediation;const result=priorPortalCivilSource(catalog,[old]);return{...result,portalRemediation:require('./sector-rail-portal-civil').apply(catalog,spec.portalRemediation)};};
