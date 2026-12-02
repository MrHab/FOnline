'use strict';
// A finite provenance transfer. It never derives or edits any concrete mesh.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const P=require('./lib/straight-eastern-rail');
const main='data/kromka/sector-surfaces.json',mirror='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json';
const sha=b=>crypto.createHash('sha256').update(b).digest('hex'),read=f=>JSON.parse(fs.readFileSync(f));
const allowed=new Set(['sourceGroundHash','sourceProfileHash','compactHeaderHash']);
function numericBody(m){return Object.fromEntries(Object.entries(m).filter(([key])=>!allowed.has(key)));}
function prepare(work,originalFile){
 const bytes=fs.readFileSync(main),catalog=JSON.parse(bytes),original=read(originalFile);assert.equal(fs.readFileSync(mirror,'utf8'),bytes.toString());
 const plan=read(path.join(work,'plan.json'));for(const row of plan.rows)assert.equal(P.digest(P.fields(catalog.profiles.find(p=>p.zoneId===row.zoneId))),row.resultSHA256);
 const originalKeys={z_10_07:'z_10_07_6298c7662f5c9f340d56ef8b2ad8b85f9ac21c28385e9527090f77ea173ad096',z_15_10:'z_15_10_8fe9f1a3da89b4969167287cd98be66f47d72997ff6a665491967b7ddf22c037'};
 const owners=['z_10_07','z_15_10'].map(zoneId=>{const a=original.profiles.find(p=>p.zoneId===zoneId),b=catalog.profiles.find(p=>p.zoneId===zoneId);assert.deepEqual(a.dryRoadCutRetaining,b.dryRoadCutRetaining);assert.deepEqual(a.solvedDryRoadRetainingMeshes,b.solvedDryRoadRetainingMeshes);assert.deepEqual(a.waterVertices,b.waterVertices);assert.deepEqual(a.waterIndices,b.waterIndices);
  const m=a.solvedDryRoadRetainingMeshes[0],coherent=m.sourceGroundHash===a.groundLattice.geometryHash&&m.sourceProfileHash===a.groundLattice.profileGeometryHash;
  const key=coherent?require('./lib/sector-dry-road-physical-bindings').dryRoadResourceKeys(a).binding:'RealmOfAshes/DryRoadCutBindings/'+originalKeys[zoneId];
  const asset='Assets/Resources/'+key+'.json',indexBytes=fs.readFileSync('unity-client/'+asset),index=JSON.parse(indexBytes);
  assert.equal(index.sourceCodeHash,coherent?a.groundLattice.codeHash:'3071d0b803ca66b68b5b082ced10570c8ed2a91a6670b56325a2d8c6135b2ce8');assert.equal(index.sourceGroundHash,m.sourceGroundHash);assert.equal(index.sourceProfileHash,m.sourceProfileHash);assert.equal(index.acceptedGeometryHash,m.geometryHash);
  const context=structuredClone(a);context.groundLattice={...context.groundLattice,geometryHash:index.sourceGroundHash,profileGeometryHash:index.sourceProfileHash,codeHash:index.sourceCodeHash};
  return{zoneId,originalBindingAsset:asset,originalBindingSHA256:sha(indexBytes),authoringProfileSHA256:P.digest(a),authoringLatticeAuthority:{geometryHash:a.groundLattice.geometryHash,profileGeometryHash:a.groundLattice.profileGeometryHash,codeHash:a.groundLattice.codeHash},acceptedAuthorityRecoveredFromImmutableBinding:true,originalFullAuditProfileAvailable:false,acceptedProfileContext:context};});
 const old=original.profiles.find(p=>p.zoneId==='z_14_10'),current=catalog.profiles.find(p=>p.zoneId==='z_14_10'),empty=old.solvedDryRoadRetainingMeshes?.[0];
 assert(!current.dryRoadCutRetaining&&!(current.solvedDryRoadRetainingMeshes||[]).length,'Unreviewed retiring product');
 if(empty){assert.equal(empty.bakedPieceCount,0);for(const key of['requiredCutArea','coveredCutArea','requiredToeArea','coveredToeArea','requiredFillArea','coveredFillArea','surfaceDressingArea'])assert.equal(empty[key]??0,0);}else assert(!old.dryRoadCutRetaining,'Original nonempty retaining source cannot be retired');
 const request={schema:'roa.easternRailRetainingCarryRequest.v1',catalogSHA256:sha(bytes),planSHA256:P.digest(plan),originalCatalogSHA256:sha(fs.readFileSync(originalFile)),owners,retiredEmpty:empty?[{zoneId:old.zoneId,beforeProfile:old}]:[]};
 fs.writeFileSync(path.join(work,'retaining-carry-request.json'),JSON.stringify(request),{flag:'wx'});console.log('Prepared finite retaining carry; actual Unity indexed geometry must still match.');
}
function apply(work){
 const request=read(path.join(work,'retaining-carry-request.json')),proof=read(path.join(work,'retaining-carry.json')),bytes=fs.readFileSync(main),catalog=JSON.parse(bytes);
 assert.equal(sha(bytes),request.catalogSHA256);assert.equal(fs.readFileSync(mirror,'utf8'),bytes.toString());assert.equal(proof.schema,'roa.easternRailRetainingCarry.v1');assert.equal(proof.status,'PASS');assert.equal(proof.catalogSHA256,request.catalogSHA256);assert.equal(proof.owners.length,2);
 assert.equal(proof.retiredEmptyProducts?.length,request.retiredEmpty.length);assert.deepEqual(proof.retiredEmptyProducts.map(q=>({zoneId:q.zoneId,visibleRendererCount:q.visibleRendererCount,status:q.status})),request.retiredEmpty.map(q=>({zoneId:q.zoneId,visibleRendererCount:0,status:'PASS_EMPTY_RETIRED'})));
 for(const row of request.owners){const result=proof.owners.find(q=>q.zoneId===row.zoneId);assert(result&&result.status==='PASS_EXACT_PHYSICAL_CARRY'&&result.currentOriginalValidateBakedPassed);assert.equal(result.fullOldAuditFilesAvailable,false);assert.equal(result.fullAuditRegenerated,false);assert.equal(result.protectedResourceBatch,'HOLD');
  const p=catalog.profiles.find(q=>q.zoneId===row.zoneId),original=p.solvedDryRoadRetainingMeshes[0],serialized=JSON.parse(result.compactCanonicalJson),canonicalOriginal=read(path.join(work,'retaining-originals',row.zoneId+'-compact.json'));
  for(const value of[serialized,canonicalOriginal])for(const key of['pieces','surfaceDressing','toeBeams']){assert(value[key]==null||value[key].length===0);delete value[key];}
  // Canonical C# JSON is kept as a string to avoid a second floating point
  // serialization by the proof writer. Every original number stays literal.
  assert.deepEqual(numericBody(canonicalOriginal),numericBody(original),'Original C# compact archive differs');
  assert.deepEqual(numericBody(serialized),numericBody(canonicalOriginal),'Retaining geometry or original audit/capture identity changed');
  const next=structuredClone(original);for(const key of allowed)next[key]=serialized[key];
  assert.deepEqual(numericBody(next),numericBody(original));assert.equal(result.originalAuditIdentity,original.geometryHash);assert.equal(next.sourceGroundHash,p.groundLattice.geometryHash);assert.equal(next.sourceProfileHash,p.groundLattice.profileGeometryHash);
  require('./lib/sector-dry-road-physical-bindings').assertCompactHeader(p,p.dryRoadCutRetaining,next);p.solvedDryRoadRetainingMeshes=[next];
 }
 for(const p of catalog.profiles)require('./lib/sector-dry-road-physical-bindings').assertDryRoadRetainingMeshes(p);
 delete catalog.sourceHash;catalog.sourceHash=P.digest(catalog);const output=JSON.stringify(catalog)+'\n';
 const carryWork=path.join(work,'retaining-finish');fs.mkdirSync(carryWork,{recursive:true});
 fs.writeFileSync(path.join(carryWork,'before-catalog.json'),bytes,{flag:'wx'});fs.copyFileSync(path.join(work,'selection.json'),path.join(carryWork,'selection.json'),fs.constants.COPYFILE_EXCL);
 fs.writeFileSync(path.join(carryWork,'retaining-provenance-allowance.json'),JSON.stringify({schema:'roa.exactRetainingProvenanceAllowance.v1',proofSHA256:sha(fs.readFileSync(path.join(work,'retaining-carry.json'))),owners:request.owners.map(q=>q.zoneId),allowedKeys:[...allowed]}),{flag:'wx'});
 assert.equal(sha(fs.readFileSync(main)),request.catalogSHA256);assert.equal(fs.readFileSync(mirror,'utf8'),bytes.toString());
 fs.writeFileSync(main,output);fs.writeFileSync(mirror,output);
 const publication=read(path.join(work,'publication.json'));publication.sourceHash=catalog.sourceHash;publication.retainingCarrySHA256=sha(fs.readFileSync(path.join(work,'retaining-carry.json')));fs.writeFileSync(path.join(work,'publication.json'),JSON.stringify(publication,null,2)+'\n');
 fs.writeFileSync(path.join(work,'retaining-publication.json'),JSON.stringify({status:'PUBLISHED_EXACT_PHYSICAL_CARRY',sourceHash:catalog.sourceHash,originalAuditIdentityPreserved:true,fullAuditRegenerated:false,protectedResourceBatch:'HOLD'},null,2)+'\n');
 console.log('Published unchanged retaining meshes with fresh source bindings; original audit identity retained.');
}
if(require.main===module){const [mode,work,original]=process.argv.slice(2);assert(work);if(mode==='prepare')prepare(path.resolve(work),path.resolve(original));else if(mode==='apply')apply(path.resolve(work));else throw Error('Expected prepare|apply work [original-catalog]');}
module.exports={prepare,apply};
