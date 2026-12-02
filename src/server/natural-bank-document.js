'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const hashJSON=value=>crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const SHA=/^[a-f0-9]{64}$/;
function assertNaturalBankDocument(document,{field,sourceWaterSHA256}={}){
 assert.equal(document?.schema,'roa.naturalBanks.v1','Missing canonical natural bank document');
 assert.equal(document.coordinateSpace,'canonical-map-XY-common-world-H');
 assert(document.diagnostics?.complete===true&&Array.isArray(document.diagnostics.unresolved)&&document.diagnostics.unresolved.length===0,'Incomplete canonical natural bank document');
 for(const key of ['contentSHA256','sourceFieldSHA256','sourceWaterSHA256','canonicalWaterSHA256','canonicalShorelineSHA256'])assert(SHA.test(document[key]||''),'Missing natural bank source binding '+key);
 const content={...document};delete content.contentSHA256;assert.equal(document.contentSHA256,hashJSON(content),'Natural bank content hash mismatch');
 if(field)assert.equal(document.sourceFieldSHA256,hashJSON(field),'Natural bank field differs from actual geometry');
 if(sourceWaterSHA256)assert.equal(document.sourceWaterSHA256,sourceWaterSHA256,'Natural bank original water source changed');
 const vertex=v=>assert(v&&['x','y','h'].every(k=>Number.isFinite(v[k])),'Invalid canonical natural bank vertex');
 assert(Array.isArray(document.edges)&&document.edges.length>0&&Array.isArray(document.waterTriangles)&&document.waterTriangles.length>0,'Missing global natural bank/water geometry');
 for(const triangle of document.waterTriangles){vertex(triangle.a);vertex(triangle.b);vertex(triangle.c);}
 assert.equal(document.canonicalWaterSHA256,hashJSON(document.waterTriangles.map(t=>[t.a,t.b,t.c])),'Natural bank canonical water hash mismatch');
 assert(Array.isArray(document.structuralSource)&&document.structuralSourceSHA256===hashJSON(document.structuralSource),'Missing/stale canonical structural bank source');
 for(const source of document.structuralSource){assert(source.id&&Number.isFinite(source.heightWorld)&&source.points?.length>=3&&source.points.every(p=>Number.isFinite(p.x)&&Number.isFinite(p.y)),'Invalid canonical structural bank footprint');
  if(source.coordinateDerivation!==undefined){assert(['unity-float32-canonical-map-XY.v1','unity-float32-stvor-shell-cover.v1'].includes(source.coordinateDerivation),'Unknown native structural coordinate derivation');
   assert(SHA.test(source.sourceSHA256||'')&&source.sourceFile==='data/kromka/stvor-hydrology.json'&&source.nativeProducer?.file==='unity-client/Assets/Scripts/World/RoaStvorHydraulicInfrastructure.cs'&&SHA.test(source.nativeProducer.sha256||''),'Missing native structural source witness');
   assert(source.originalPlanPoints?.length===source.points.length&&source.originalPlanPoints.every(p=>Number.isFinite(p.x)&&Number.isFinite(p.y)),'Missing native structural unrounded source points');
   if(source.coordinateDerivation==='unity-float32-canonical-map-XY.v1')assert(source.originalPlanPoints.every((p,i)=>Math.fround(p.x)===source.points[i].x&&Math.fround(p.y)===source.points[i].y),'Structural core differs from actual native Float32 source coordinates');
   else assert(source.points.length===4&&source.supportKind==='native-collider-deck'&&source.coverMetres===.08&&source.capMetres===.03&&Number.isFinite(source.sourceCrestWorld)&&source.heightWorld===Math.fround(Math.fround(source.sourceCrestWorld)+Math.fround(Math.fround(.03)*Math.fround(1/160)))&&source.points.every(p=>p.x===Math.fround(p.x)&&p.y===Math.fround(p.y))&&typeof source.sourceAlgorithm==='string','Invalid actual native shell/deck cover witness');
  }
 }
 if(document.retainedSource!==undefined||document.retainedSourceSHA256!==undefined){
  assert(Array.isArray(document.retainedSource)&&document.retainedSourceSHA256===hashJSON(document.retainedSource),'Missing/stale canonical retained bank source');
  for(const source of document.retainedSource)assert(source.id&&source.points?.length>=3&&source.points.every(p=>Number.isFinite(p.x)&&Number.isFinite(p.y)),'Invalid canonical retained bank footprint');
 }
 assert(Number.isFinite(document.policy?.maximumRunMap)&&document.policy.maximumRunMap>0,'Invalid canonical common bank blend reach');
 for(const edge of document.edges){vertex(edge.a);vertex(edge.b);const p=edge.bankProfile;assert(p&&['natural','structural','retained'].includes(p.mode),'Unknown canonical bank mode');
  assert(Number.isFinite(p.blendReach)&&p.blendReach>0&&p.blendReach===document.policy.maximumRunMap,'Canonical bank blend reach differs from common policy');
  if(p.mode==='natural'){for(const key of ['runA','runB','joinStartA','joinStartB','dryStartA','dryStartB','toeOffset','dryOffset','smoothMaximum'])assert(Number.isFinite(p[key])&&p[key]>0,'Invalid canonical natural bank profile '+key);
   for(const suffix of ['A','B'])assert(p['dryStart'+suffix]<=p['joinStart'+suffix]&&p['joinStart'+suffix]<p['run'+suffix],'Invalid canonical bank joining interval');
  }else assert(typeof p.reason==='string'&&p.reason.length>0,'Excluded natural bank requires actual structural reason');
 }
 return document.contentSHA256;
}
module.exports={assertNaturalBankDocument,hashJSON};
