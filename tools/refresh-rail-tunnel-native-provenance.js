#!/usr/bin/env node
'use strict';
// A producer-provenance refresh, never an analytic replacement of native soil.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const ROOT=path.resolve(__dirname,'..'),DEFAULT_WORK='D:/FOnline-work-runtime/rail-tunnel-access';
const MAIN='data/kromka/sector-surfaces.json',MIRROR='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json';
const B=require('./build-sector-ground-lattices'),L=require('../src/server/sector-ground-lattice');
const sha=bytes=>crypto.createHash('sha256').update(bytes).digest('hex'),hash=value=>sha(JSON.stringify(value));
const read=file=>JSON.parse(fs.readFileSync(file)),abs=file=>path.join(ROOT,file),fileHash=file=>sha(fs.readFileSync(file));
const omit=(value,keys)=>Object.fromEntries(Object.entries(value).filter(([key])=>!keys.includes(key)));
function paths(work=DEFAULT_WORK){
  work=path.resolve(work);const relative=path.relative(ROOT,work);assert(relative.startsWith('..')||path.isAbsolute(relative),'Working files must remain outside the project');
  return {work,input:path.join(work,'mouth-lattice-input.json'),request:path.join(work,'mouth-lattice-request.json'),export:path.join(work,'mouth-lattice-export.json'),proof:path.join(work,'mouth-native-export-proof.json'),manifest:path.join(work,'mouth-lattice-preparation.json'),publication:path.join(work,'mouth-publication.json'),nativePlan:path.join(work,'native-plan.json')};
}
// These are the actual inputs of this bounded reproduction/publication. The
// complete native geometry dependency fingerprint is supplied by L.codeHash;
// explicit transaction/wrapper bytes supplement it. This is deliberately not
// a whole-world finalization source snapshot or a new geometry acceptance.
function frozenSources(){const files=['tools/refresh-rail-tunnel-native-provenance.js','tools/apply-rail-tunnel-curves.js','tools/build-sector-ground-lattices.js','unity-client/Assets/Scripts/World/RoaRailTunnelMouthAccess.cs','unity-client/Assets/Scripts/World/RoaSectorRailInfrastructure.cs','unity-client/Assets/Scripts/World/RoaSectorSurface.cs','unity-client/Assets/Scripts/World/RoaZoneReliefProjection.cs','unity-client/Assets/Editor/RoaRailTunnelAccessBaker.cs','unity-client/Assets/Editor/RoaSectorGroundLatticeExport.cs'];return {schema:'roa.boundedNativeProducerSources.v1',codeHash:L.codeHash(),files:Object.fromEntries(files.map(file=>[file,fileHash(abs(file))]))};}
function write(file,value){const temporary=file+'.tmp-'+process.pid;fs.mkdirSync(path.dirname(file),{recursive:true});fs.writeFileSync(temporary,JSON.stringify(value)+'\n');fs.renameSync(temporary,file);}
function unchangedBits(actual,expected,zoneId){assert.equal(actual.length,expected.length,'Native vertex count changed '+zoneId);for(let i=0;i<actual.length;i++)assert.equal(actual[i],expected[i],'Native Float32 component changed '+zoneId+' component='+i);return actual.length/3;}
function definitions(ids){return ids.map(zoneId=>{const relative='data/zones/authored/'+zoneId+'.json',bytes=fs.readFileSync(abs(relative)),data=JSON.parse(bytes);return {zoneId,relative,sha256:sha(bytes),immutableSHA256:hash(omit(data,['sectorSurfaceVersion']))};});}
function prepare({work=DEFAULT_WORK}={}){
  const f=paths(work);fs.mkdirSync(f.work,{recursive:true});
  const bytes=fs.readFileSync(abs(MAIN)),sourceCatalogSHA256=sha(bytes);assert.equal(fileHash(abs(MIRROR)),sourceCatalogSHA256,'Server and Unity catalogues differ');
  const c=JSON.parse(bytes),selection=read(path.join(f.work,'curves-publication.json'));
  assert.equal(selection.status,'PASS');assert.equal(c.sourceHash,selection.sourceHash,'Start provenance refresh from the currently published curve catalogue');
  const zoneIds=[...selection.selectedLatticeZoneIds],nativeIds=read(f.nativePlan).zones.map(row=>row.zoneId);assert.equal(zoneIds.length,8);assert.equal(new Set(zoneIds).size,8);assert.equal(new Set(nativeIds).size,nativeIds.length);
  if(fs.existsSync(f.input))assert.equal(fileHash(f.input),sourceCatalogSHA256,'Existing mouth preparation belongs to another catalogue');else fs.copyFileSync(abs(MAIN),f.input);
  const sources=frozenSources(),request=B.requestFor(bytes,zoneIds);
  const profiles=c.profiles.map(p=>({zoneId:p.zoneId,profileSHA256:hash(p),profileWithoutCacheSHA256:hash(omit(p,['groundLattice'])),cacheSHA256:p.groundLattice?hash(p.groundLattice):null,vertexBitsSHA256:p.groundLattice?hash(p.groundLattice.vertexBits):null,codeHash:p.groundLattice?.codeHash||null}));
  for(const id of zoneIds)assert(c.profiles.find(p=>p.zoneId===id)?.hasGroundLattice,'Selected native cache absent '+id);
  const manifest={schema:'roa.railTunnelMouthNativeProvenancePreparation.v1',sourceCatalogSHA256,sourceHash:c.sourceHash,sources,geometryHash:request.geometryHash,codeHash:request.codeHash,zoneIds,nativeIds,profiles,immutableTopSHA256:hash(omit(c,['sourceHash','profiles','stvorDamCleanupNativeRefinement','railTunnelMouthNativeProvenance'])),definitions:definitions(nativeIds),nativePlanSHA256:fileHash(f.nativePlan)};
  write(f.request,request);manifest.requestSHA256=fileHash(f.request);
  assert.equal(fileHash(abs(MAIN)),sourceCatalogSHA256);assert.equal(fileHash(abs(MIRROR)),sourceCatalogSHA256);assert.deepEqual(frozenSources(),sources);assert.equal(L.codeHash(),request.codeHash);
  write(f.manifest,manifest);console.log(JSON.stringify({status:'PREPARED_REQUIRES_REAL_UNITY',zoneIds,input:f.input,request:f.request,export:f.export,proof:f.proof,codeHash:request.codeHash,boundedProducerSourcesSHA256:hash(sources)}));return manifest;
}
function publish({work=DEFAULT_WORK}={}){
  const f=paths(work),m=read(f.manifest);assert.equal(m.schema,'roa.railTunnelMouthNativeProvenancePreparation.v1');
  function fresh(){assert.equal(fileHash(abs(MAIN)),m.sourceCatalogSHA256,'Current world changed during native export');assert.equal(fileHash(abs(MIRROR)),m.sourceCatalogSHA256);assert.equal(fileHash(f.input),m.sourceCatalogSHA256);assert.equal(fileHash(f.request),m.requestSHA256);assert.equal(fileHash(f.nativePlan),m.nativePlanSHA256);assert.deepEqual(frozenSources(),m.sources);assert.equal(L.codeHash(),m.codeHash);for(const d of m.definitions)assert.equal(fileHash(abs(d.relative)),d.sha256,'Authored definition changed '+d.zoneId);}
  fresh();const bytes=fs.readFileSync(f.input),request=read(f.request);B.assertRequest(bytes,request);assert.deepEqual(request.zoneIds,m.zoneIds);
  const exportSHA256=fileHash(f.export),proofSHA256=fileHash(f.proof),proof=read(f.proof);
  assert.equal(proof.status,'PASS');assert.equal(proof.inputSha256,request.inputSha256);assert.equal(proof.geometryHash,m.geometryHash);assert.equal(proof.codeHash,m.codeHash);assert.equal(proof.requestSHA256,m.requestSHA256);assert.equal(proof.exportSHA256,exportSHA256);assert.deepEqual(proof.zoneIds,m.zoneIds);assert.equal(proof.goldenActualLegacyProducerCanonicalExport,true,'Fresh exact Golden native producer proof required');
  const exported=read(f.export),cache=B.cacheFor(request,exported),c=JSON.parse(bytes),selected=new Set(m.zoneIds),accepted=[];
  assert.equal(L.geometryHash(c),m.geometryHash,'Provenance refresh cannot change geometry source');
  for(const p of c.profiles){const old=m.profiles.find(row=>row.zoneId===p.zoneId);assert.equal(hash(p),old.profileSHA256);if(selected.has(p.zoneId)){
    const row=cache.zones.find(row=>row.zoneId===p.zoneId);assert(row);const vertices=unchangedBits(row.vertexBits,p.groundLattice.vertexBits,p.zoneId);
    assert.equal(row.geometryHash,p.groundLattice.geometryHash);assert.equal(row.profileGeometryHash,p.groundLattice.profileGeometryHash);assert.equal(row.segments,p.groundLattice.segments);
    // Preserve nonstandard native producer metadata; only relabel after exact
    // native reproduction, not merely because the source hash is different.
    const previousCache=p.groundLattice;p.groundLattice={...previousCache,codeHash:row.codeHash};
    assert.equal(hash(omit(p.groundLattice,['codeHash'])),hash(omit(previousCache,['codeHash'])));
    accepted.push({zoneId:p.zoneId,vertices,vertexBitsSHA256:old.vertexBitsSHA256,previousCodeHash:old.codeHash,actualExportCodeHash:row.codeHash,allVertexBitsExactlyUnchanged:true});
  }else{assert.equal(hash(p.groundLattice||null),old.cacheSHA256||hash(null),'Unselected native cache changed '+p.zoneId);}}
  for(const p of c.profiles){const old=m.profiles.find(row=>row.zoneId===p.zoneId);assert.equal(hash(omit(p,['groundLattice'])),old.profileWithoutCacheSHA256,'Profile source changed '+p.zoneId);if(!selected.has(p.zoneId))assert.equal(hash(p),old.profileSHA256);}
  assert.equal(hash(omit(c,['sourceHash','profiles','stvorDamCleanupNativeRefinement','railTunnelMouthNativeProvenance'])),m.immutableTopSHA256,'World source changed outside legitimate producer provenance');
  const refine=require('./refine-stvor-dam-shores');
  if(c.stvorDamCleanupNativeRefinement){for(const row of c.stvorDamCleanupNativeRefinement.zones)row.fingerprint=refine.fingerprint(c.profiles.find(p=>p.zoneId===row.zoneId));assert(refine.verifyMarker(c));}
  L.assertCatalog(c,{expectedZones:c.groundLatticeZones});
  c.railTunnelMouthNativeProvenance={schema:'roa.railTunnelMouthNativeProvenance.v1',previousSourceHash:m.sourceHash,boundedProducerSourcesSHA256:hash(m.sources),nativeRequestSHA256:m.requestSHA256,nativeExportSHA256:exportSHA256,nativeProofSHA256:proofSHA256,actualProducerCodeHash:m.codeHash,zoneIds:m.zoneIds,allNativeVertexBitsExactlyUnchanged:true};
  c.sourceHash=hash(omit(c,['sourceHash']));
  const updates=m.definitions.map(d=>{const definition=read(abs(d.relative));definition.sectorSurfaceVersion=c.sourceHash;assert.equal(hash(omit(definition,['sectorSurfaceVersion'])),d.immutableSHA256);return {file:abs(d.relative),data:definition};});
  fresh();assert.equal(fileHash(f.export),exportSHA256,'Native export changed before publication');assert.equal(fileHash(f.proof),proofSHA256,'Native proof changed before publication');
  const text=JSON.stringify(c)+'\n';for(const relative of [MAIN,MIRROR]){const target=abs(relative),temporary=target+'.tmp-mouth-'+process.pid;fs.writeFileSync(temporary,text);fs.renameSync(temporary,target);}
  for(const update of updates){const temporary=update.file+'.tmp-mouth-'+process.pid;fs.writeFileSync(temporary,JSON.stringify(update.data,null,2)+'\n');fs.renameSync(temporary,update.file);}
  const publication={status:'PASS',sourceHash:c.sourceHash,previousSourceHash:m.sourceHash,geometryHash:m.geometryHash,codeHash:m.codeHash,nativeExportSHA256:exportSHA256,nativeProofSHA256:proofSHA256,zoneIds:m.zoneIds,accepted,unselectedNativeProvenanceUnchanged:true,authoredDefinitionsMetadataOnly:m.nativeIds,boundedProducerSourcesSHA256:hash(m.sources),nativeMouthSceneAcceptancePending:true};
  write(f.publication,publication);console.log(JSON.stringify(publication));return publication;
}
function main(argv=process.argv){assert(['prepare','publish'].includes(argv[2]),'Usage: prepare|publish [--work external-directory]');assert(argv.length===3||argv.length===5&&argv[3]==='--work','Unexpected argument');return (argv[2]==='prepare'?prepare:publish)({work:argv[4]||DEFAULT_WORK});}
if(require.main===module){try{main();}catch(error){console.error(error.stack);process.exitCode=1;}}
module.exports={prepare,publish,paths,unchangedBits,main};
