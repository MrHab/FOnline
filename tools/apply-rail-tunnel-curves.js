#!/usr/bin/env node
'use strict';
// Bounded two-phase publication. prepare only writes external working files;
// publish requires the matching real Unity export and saved-prefix proof.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const ROOT=path.resolve(__dirname,'..'),DEFAULT_WORK='D:/FOnline-work-runtime/rail-tunnel-access';
const MAIN='data/kromka/sector-surfaces.json',MIRROR='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json',PLAN='data/kromka/rail-tunnel-curves.json';
const P=require('./lib/rail-tunnel-curves'),W=require('./lib/grounded-western-rail'),L=require('../src/server/sector-ground-lattice'),B=require('./build-sector-ground-lattices');
const sha=v=>crypto.createHash('sha256').update(v).digest('hex'),hash=v=>sha(JSON.stringify(v));
const read=file=>JSON.parse(fs.readFileSync(file)),absolute=file=>path.join(ROOT,file),fileHash=file=>sha(fs.readFileSync(file));
const omit=(value,keys)=>Object.fromEntries(Object.entries(value).filter(([key])=>!keys.includes(key)));
const DERIVED=['groundLattice','hasGroundLattice','surfacePatches','physicalShore','roadBankContactWalls','roadBankContactFootings','bridgeBankRevetmentMeshes','solvedAbutmentRetainingMeshes','solvedDryRoadRetainingMeshes'];
const soilPhysical=d=>d===undefined?null:omit(d,['parentSHA256','profileSHA256','geometrySHA256']);
function paths(work=DEFAULT_WORK){
  work=path.resolve(work);const relative=path.relative(ROOT,work);assert(relative.startsWith('..')||path.isAbsolute(relative),'Working files must stay outside the project');
  return{work,plan:path.join(work,'curves-plan.candidate.json'),designerReport:path.join(work,'curves-report.json'),before:path.join(work,'curves-before-catalog.json'),candidate:path.join(work,'curves-catalog.prepared.json'),request:path.join(work,'curves-lattice-request.json'),export:path.join(work,'curves-lattice-export.json'),proof:path.join(work,'curves-native-ground-proof.json'),manifest:path.join(work,'curves-preparation.json'),nativePlan:path.join(work,'native-plan.json'),selection:path.join(work,'curves-selection.json'),cache:path.join(work,'curves-lattice-cache.json'),publication:path.join(work,'curves-publication.json'),publishedPlanBackup:path.join(work,'curves-before-published-plan.json')};
}
function write(file,value){const temporary=file+'.tmp-'+process.pid;fs.mkdirSync(path.dirname(file),{recursive:true});fs.writeFileSync(temporary,JSON.stringify(value)+'\n');fs.renameSync(temporary,file);}
function frozenSources(){return Object.fromEntries(['tools/lib/rail-tunnel-curves.js','tools/lib/grounded-western-rail.js','tools/apply-rail-tunnel-curves.js','tools/build-sector-ground-lattices.js'].map(file=>[file,fileHash(absolute(file))]));}
function validateReport(report,plan){
  assert.equal(report.schema,'roa.railTunnelCurvesCandidate.v1');assert.equal(report.gradePass,true,'Curve grade design is not accepted');
  assert(report.maximumGrade<=plan.maximumGrade+.00001,'Curve exceeds the existing authoritative grade tolerance');
  assert(report.newCurveMinimumRadius>=plan.minimumNewRadiusMetres);assert.equal(report.pointDuplicates,0);
  for(const key of ['sourcePointCountsAndSpanIDsPreserved','goldenBridgeAndApronUnchanged','foreignCopiesShareCanonicalCurve','actualStationsRecomputed'])assert.equal(report[key],true,key);
}
function prepare({work=DEFAULT_WORK}={}){
  const f=paths(work);fs.mkdirSync(f.work,{recursive:true});
  let inputBytes=fs.readFileSync(absolute(MAIN));const sourceSHA256=sha(inputBytes);
  assert.equal(fileHash(absolute(MIRROR)),sourceSHA256,'Published server/Unity catalogues differ');
  const before=JSON.parse(inputBytes),plan=read(f.plan),designer=read(f.designerReport),planSHA256=fileHash(f.plan),designerSHA256=fileHash(f.designerReport),sources=frozenSources();
  validateReport(designer,plan);
  if(fs.existsSync(f.before))assert.equal(fileHash(f.before),sourceSHA256,'Existing preparation belongs to another published world');
  else fs.copyFileSync(absolute(MAIN),f.before);
  inputBytes=null;
  const publishedPlanSHA256=fs.existsSync(absolute(PLAN))?fileHash(absolute(PLAN)):null;
  if(publishedPlanSHA256)assert.equal(publishedPlanSHA256,planSHA256,'Install the exact approved source plan before preparing native code fingerprints');
  if(publishedPlanSHA256){if(fs.existsSync(f.publishedPlanBackup))assert.equal(fileHash(f.publishedPlanBackup),publishedPlanSHA256);else fs.copyFileSync(absolute(PLAN),f.publishedPlanBackup);}
  // Do not clone 176 MB of immutable native vertex/patch arrays in the pure
  // operator. They are restored by reference and separately fingerprinted.
  const thin={...before,profiles:before.profiles.map(p=>omit(p,DERIVED))};
  const result=P.apply(thin,plan),c=result.catalog,report=result.report;
  validateReport(report,plan);assert.equal(hash(report),hash(designer),'Designer report does not replay against the current source/operator');
  for(const p of c.profiles){const old=before.profiles.find(q=>q.zoneId===p.zoneId);for(const key of DERIVED)if(Object.hasOwn(old,key))p[key]=old[key];}
  const soilBefore=new Map(before.profiles.map(p=>[p.zoneId,hash(soilPhysical(p.soilGrading))]));
  W.rebindSoil(c,{rows:[]});
  const soilReport=[];
  for(const p of c.profiles){assert.equal(hash(soilPhysical(p.soilGrading)),soilBefore.get(p.zoneId),'Rail publication altered existing soil depths/coordinates '+p.zoneId);if(p.soilGrading)soilReport.push({zoneId:p.zoneId,physicalSourceSHA256:soilBefore.get(p.zoneId),cutFillDepthsSHA256:hash(p.soilGrading.cutFillDepths),boundaryDepthsSHA256:hash(p.soilGrading.boundaryDepths),unchanged:true});}
  const nativeZoneIds=[...new Set(report.actualNativeGeometryZones||report.nativeGroundRequired)].sort(),latticeZoneIds=[...new Set(report.nativeGroundRequired)].sort();
  assert(nativeZoneIds.length&&latticeZoneIds.length&&latticeZoneIds.every(id=>nativeZoneIds.includes(id)));
  const rows=[];
  for(const zoneId of nativeZoneIds){
    const p=c.profiles.find(p=>p.zoneId===zoneId),old=before.profiles.find(p=>p.zoneId===zoneId),bounds=report.nativeInfluenceBounds[zoneId];assert(p&&old&&bounds,'Missing native influence '+zoneId);
    for(const key of ['minX','maxX','minZ','maxZ'])assert(Number.isFinite(bounds[key]));
    const file=path.join(f.work,'before-profiles',zoneId+'.json');write(file,old);
    rows.push({zoneId,groundInfluence:[bounds],rebuildFreightRoot:true,recutGround:latticeZoneIds.includes(zoneId),changedRouteIds:[...new Set(report.changedRecords.filter(r=>r.zoneId===zoneId&&r.actualInfluence).map(r=>r.id))].sort(),beforeProfile:file,beforeProfileSHA256:fileHash(file)});
  }
  for(const id of latticeZoneIds){const p=c.profiles.find(p=>p.zoneId===id);p.visibleShore=require('./lib/sector-shore').visibleShore(p,c.relief);}
  const profiles=Object.fromEntries(c.profiles.map(p=>{const old=before.profiles.find(q=>q.zoneId===p.zoneId);return[p.zoneId,{preparedProfileSHA256:hash(omit(p,['groundLattice'])),preparedSourceProfileSHA256:hash(omit(p,['groundLattice','hasGroundLattice'])),beforeVertexBitsSHA256:old.groundLattice?hash(old.groundLattice.vertexBits):null,beforeCodeHash:old.groundLattice?.codeHash||null}]}));
  write(f.candidate,c);const candidateSHA256=fileHash(f.candidate),request=B.requestFor(fs.readFileSync(f.candidate),latticeZoneIds);write(f.request,request);
  write(f.nativePlan,{schema:'roa.railTunnelNativePlan.v1',candidate:f.candidate,beforeProfilesDirectory:path.join(f.work,'before-profiles'),latticeRequest:f.request,latticeExport:f.export,nativeGroundProof:f.proof,initialZoneIds:nativeZoneIds,zones:rows});
  write(f.selection,{zoneIds:nativeZoneIds,latticeZoneIds,recutZoneIds:latticeZoneIds,report});
  const manifest={schema:'roa.railTunnelCurvesPreparation.v1',sourceCatalogSHA256:sourceSHA256,publishedPlanSHA256,planSHA256,designerReportSHA256:designerSHA256,sources,candidateSHA256,requestSHA256:fileHash(f.request),geometryHash:request.geometryHash,codeHash:request.codeHash,nativeZoneIds,latticeZoneIds,nativeRows:rows,profiles,soilReport,soilHeightsAndCoordinatesUnchanged:true};
  assert.equal(fileHash(absolute(MAIN)),sourceSHA256,'World changed during preparation');assert.equal(fileHash(absolute(MIRROR)),sourceSHA256);assert.equal(fileHash(f.plan),planSHA256);assert.deepEqual(frozenSources(),sources);B.assertRequest(fs.readFileSync(f.candidate),request);
  write(f.manifest,manifest);console.log(JSON.stringify({status:'PREPARED_REQUIRES_UNITY',nativeZones:nativeZoneIds,latticeZones:latticeZoneIds,soilFieldsUnchanged:soilReport.length,candidate:f.candidate,request:f.request,nativePlan:f.nativePlan}));return manifest;
}
function assertOutsideInfluenceUnchanged(oldBits,newBits,bounds){
  assert.equal(oldBits.length,newBits.length,'Regular native lattice topology changed');
  const buffer=new DataView(new ArrayBuffer(4)),number=v=>{buffer.setUint32(0,v,true);return buffer.getFloat32(0,true);};
  const inside=(x,z)=>bounds.some(b=>x>=b.minX&&x<=b.maxX&&z>=b.minZ&&z<=b.maxZ);let checked=0;
  for(let i=0;i<oldBits.length;i+=3){
    if(inside(number(oldBits[i]),number(oldBits[i+2]))&&inside(number(newBits[i]),number(newBits[i+2])))continue;
    assert.equal(newBits[i],oldBits[i],'Native X changed outside finite influence');assert.equal(newBits[i+1],oldBits[i+1],'Native height changed outside finite influence');assert.equal(newBits[i+2],oldBits[i+2],'Native Z changed outside finite influence');checked++;
  }return checked;
}
function publish({work=DEFAULT_WORK}={}){
  const f=paths(work),m=read(f.manifest);assert.equal(m.schema,'roa.railTunnelCurvesPreparation.v1');
  assert.equal(fileHash(absolute(MAIN)),m.sourceCatalogSHA256,'Published world changed before rail publication');assert.equal(fileHash(absolute(MIRROR)),m.sourceCatalogSHA256);
  assert.equal(fs.existsSync(absolute(PLAN))?fileHash(absolute(PLAN)):null,m.publishedPlanSHA256,'Published curve plan changed');
  assert.equal(fileHash(f.before),m.sourceCatalogSHA256);assert.equal(fileHash(f.plan),m.planSHA256);assert.equal(fileHash(f.designerReport),m.designerReportSHA256);assert.deepEqual(frozenSources(),m.sources);
  assert.equal(fileHash(f.candidate),m.candidateSHA256);assert.equal(fileHash(f.request),m.requestSHA256);
  let candidateBytes=fs.readFileSync(f.candidate),request=read(f.request);B.assertRequest(candidateBytes,request);const c=JSON.parse(candidateBytes);candidateBytes=null;
  const proof=read(f.proof);assert.equal(proof.status,'PASS','Real native prefix/finite-change proof is required');assert.equal(proof.inputSha256,request.inputSha256);assert.equal(proof.codeHash,request.codeHash);
  assert.equal(fileHash(f.export),proof.exportSHA256,'Native proof must bind the exact exported vertex payload');
  assert(Array.isArray(proof.zones)&&new Set(proof.zones.map(r=>r.zoneId)).size===proof.zones.length);
  for(const row of m.nativeRows){assert.equal(fileHash(row.beforeProfile),row.beforeProfileSHA256,'Native prefix source changed');const accepted=proof.zones.find(r=>r.zoneId===row.zoneId);assert(accepted,'Native proof omits '+row.zoneId);assert.equal(accepted.savedPrefixMatches,true);assert.equal(accepted.outsideInfluenceUnchanged,true);}
  const exported=read(f.export),cache=B.cacheFor(request,exported);write(f.cache,cache);const selected=new Set(m.latticeZoneIds),nativeOutsideChecks=[];
  for(const row of cache.zones){
    const p=c.profiles.find(p=>p.zoneId===row.zoneId),before=read(path.join(f.work,'before-profiles',row.zoneId+'.json')),influence=m.nativeRows.find(r=>r.zoneId===row.zoneId).groundInfluence;
    if(before.groundLattice)nativeOutsideChecks.push({zoneId:row.zoneId,unchangedVertices:assertOutsideInfluenceUnchanged(before.groundLattice.vertexBits,row.vertexBits,influence)});
    p.groundLattice=row;p.hasGroundLattice=true;
  }
  request.profiles=null;request.relief=null;request.naturalBanks=null;if(global.gc)global.gc();
  const geometryHash=L.geometryHash(c);assert.equal(geometryHash,m.geometryHash);const retained=[];
  for(const p of c.profiles){
    const baseline=m.profiles[p.zoneId];
    // Only the derived lattice marker is changed in this publication stage.
    assert.equal(hash(omit(p,['groundLattice','hasGroundLattice'])),baseline.preparedSourceProfileSHA256,'Prepared profile changed outside its native lattice');
    if(!selected.has(p.zoneId))assert.equal(hash(omit(p,['groundLattice'])),baseline.preparedProfileSHA256,'Unselected prepared profile changed');
    if(p.groundLattice){
      if(!selected.has(p.zoneId)){assert.equal(hash(p.groundLattice.vertexBits),baseline.beforeVertexBitsSHA256,'Unselected native vertex bits changed');assert.equal(p.groundLattice.codeHash,baseline.beforeCodeHash,'Unselected producer provenance was relabelled');retained.push({zoneId:p.zoneId,vertexBitsSHA256:baseline.beforeVertexBitsSHA256,originalProducerCodeHash:baseline.beforeCodeHash});}
      else assert.equal(p.groundLattice.codeHash,m.codeHash);
      p.groundLattice={...p.groundLattice,geometryHash,profileGeometryHash:L.profileGeometryHash(p,geometryHash)};
    }
  }
  c.groundLatticeZones=[...new Set([...(c.groundLatticeZones||[]),...m.latticeZoneIds])].sort();
  const refine=require('./refine-stvor-dam-shores');
  if(c.stvorDamCleanupNativeRefinement){for(const row of c.stvorDamCleanupNativeRefinement.zones)row.fingerprint=refine.fingerprint(c.profiles.find(p=>p.zoneId===row.zoneId));c.stvorDamCleanupNativeRefinement.geometryHash=geometryHash;assert(refine.verifyMarker(c));}
  L.assertCatalog(c,{expectedZones:c.groundLatticeZones});
  const plan=read(f.plan);c.railTunnelCurves={...c.railTunnelCurves,planSHA256:P.hash(plan),nativeExportSHA256:fileHash(f.export),nativeProofSHA256:fileHash(f.proof),nativeRequestSHA256:m.requestSHA256,nativeZoneIds:m.nativeZoneIds,latticeZoneIds:m.latticeZoneIds,retainedNativeProvenance:retained};
  c.sourceHash=hash(omit(c,['sourceHash']));
  const publication={status:'PASS',sourceHash:c.sourceHash,geometryHash,selectedNativeZoneIds:m.nativeZoneIds,selectedLatticeZoneIds:m.latticeZoneIds,retainedNativeProvenance:retained,nativeOutsideChecks,soilHeightsAndCoordinatesUnchanged:true,nativeSavedPrefixAndOutsideInfluenceAccepted:true};
  // Final freshness check after all expensive validation, before any live write.
  assert.equal(fileHash(absolute(MAIN)),m.sourceCatalogSHA256);assert.equal(fileHash(absolute(MIRROR)),m.sourceCatalogSHA256);assert.equal(fileHash(f.candidate),m.candidateSHA256);assert.equal(fileHash(f.request),m.requestSHA256);assert.equal(fileHash(f.plan),m.planSHA256);assert.deepEqual(frozenSources(),m.sources);assert.equal(L.codeHash(),m.codeHash);
  const text=JSON.stringify(c)+'\n';for(const file of [MAIN,MIRROR]){const target=absolute(file),temporary=target+'.tmp-rail-curves-'+process.pid;fs.writeFileSync(temporary,text);fs.renameSync(temporary,target);}
  // Preserve approved plan bytes: it is itself part of CODE_FILES provenance.
  if(fileHash(f.plan)!==(fs.existsSync(absolute(PLAN))?fileHash(absolute(PLAN)):null))fs.copyFileSync(f.plan,absolute(PLAN));
  write(f.publication,publication);
  console.log(JSON.stringify(publication));return publication;
}
function main(argv=process.argv){const mode=argv[2];assert(['prepare','publish'].includes(mode),'Usage: prepare|publish [--work external-directory]');assert(argv.length===3||argv.length===5&&argv[3]==='--work','Unexpected argument');return(mode==='prepare'?prepare:publish)({work:argv[4]||DEFAULT_WORK});}
if(require.main===module){try{main();}catch(error){console.error(error.stack);process.exitCode=1;}}
module.exports={prepare,publish,paths,validateReport,assertOutsideInfluenceUnchanged,main};
