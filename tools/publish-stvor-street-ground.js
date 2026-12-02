'use strict';
// Candidate target: tools/publish-stvor-street-ground.js.
// Generation/check tool only; the game never loads Unity assets or Logs.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
assert.equal(process.versions.node.split('.')[0],'22');
const arg=name=>{const i=process.argv.indexOf(name);return i<0?null:process.argv[i+1];},root=path.resolve(arg('--repo')||''),recipePath=arg('--source'),output=arg('--output'),check=arg('--check-existing');
assert(recipePath&&(output||check),'--repo --source and --output or --check-existing required');
// Installed tooling uses the real server module; a Logs-only source trial can
// explicitly select the candidate module without changing the repository.
const query=require(arg('--runtime-module')||path.join(root,'src/server/stvor-street-ground.js'));
const sha=b=>crypto.createHash('sha256').update(b).digest('hex'),read=p=>JSON.parse(fs.readFileSync(p)),digest=p=>sha(fs.readFileSync(p));
const recipe=read(recipePath);assert.equal(recipe.schema,'roa.authoredStvorSavedGroundSource.v1');assert.equal(recipe.ownerLocationId,'sluiceCity');assert.equal(recipe.ownerZoneId,'z_08_13');
const resolve=pin=>{const p=path.resolve(root,pin.path);assert(p.startsWith(root+path.sep));assert.equal(digest(p),pin.sha256,'authored Unity source changed; update recipe only after a new actual source acceptance');return p;};
const scene=resolve(recipe.scene),asset=resolve(recipe.meshAsset),profilePath=resolve(recipe.profileResource),profile=read(profilePath);
const mesh=require(path.join(root,'tools/lib/unity-authored-mesh.js')).readMesh(recipe.meshReference);
assert.equal(mesh.vertices.length,recipe.vertexCount);assert.equal(mesh.indices.length,recipe.indexCount);
const positions=Buffer.alloc(mesh.vertices.length*12),indices=Buffer.alloc(mesh.indices.length*4);mesh.vertices.forEach((v,i)=>v.forEach((h,a)=>positions.writeFloatLE(h,i*12+a*4)));mesh.indices.forEach((v,i)=>indices.writeUInt32LE(v,i*4));
const authored={layout:read(path.join(root,recipe.dataInputFiles.layout)),parking:read(path.join(root,recipe.dataInputFiles.parking)),definition:read(path.join(root,recipe.dataInputFiles.definition))};
const document={schema:'roa.savedStvorGroundSupport.v1',ownerLocationId:recipe.ownerLocationId,ownerZoneId:recipe.ownerZoneId,selectedProfileSHA256:query.profileHash(profile),authoredInputs:{infrastructureLayoutSHA256:query.profileHash(authored.layout),parkingPlanSHA256:query.profileHash(authored.parking),locationDefinitionSHA256:query.profileHash(authored.definition)},source:{meshIdentity:recipe.meshIdentity,frameBits:recipe.frameBits,fullNativeGroundFingerprint:recipe.fullNativeGroundFingerprint,scene:recipe.scene,meshAsset:recipe.meshAsset,profileResource:recipe.profileResource,authoredRecipeSHA256:digest(recipePath)},vertexCount:mesh.vertices.length,indexCount:mesh.indices.length,positionBytesSHA256:sha(positions),indexBytesSHA256:sha(indices),positionsFloat32LEBase64:positions.toString('base64'),indicesUInt32LEBase64:indices.toString('base64'),authority:null};
query.createPositionIndex(document,profile);query.validateAuthoredInputs(document,authored);
if(check){
 const published=read(check);query.requirePublishedAuthority(published);query.validateAuthoredInputs(published,authored);query.createPositionIndex(published,profile);
 for(const key of ['source','vertexCount','indexCount','selectedProfileSHA256','authoredInputs','positionBytesSHA256','indexBytesSHA256','positionsFloat32LEBase64','indicesUInt32LEBase64'])assert.deepEqual(published[key],document[key],'published saved city support stale: '+key);
 console.log(JSON.stringify({status:'PASS_CURRENT_AUTHORED_SOURCE_AND_POSITION_INDEX_BYTES',file:check,serverRuntimeReadsLogs:false}));
}else{
 const physicalFile=arg('--physical-receipt'),physicalSHA=arg('--physical-receipt-sha256');
 if(physicalFile){
  assert(!arg('--bank-report')&&!arg('--bank-report-sha256'),'choose exactly one explicit native authority contract');
  assert.match(physicalSHA||'',/^[0-9a-f]{64}$/);assert.equal(digest(physicalFile),physicalSHA);
  const verifier=require(arg('--physical-validator')||path.join(root,'tools/lib/stvor-ground-physical-authority.js'));
  const receipt=read(physicalFile);verifier.validateReceipt(receipt,{repo:root,recipe,profileHash:query.profileHash});
  document.authority={kind:'ACTUAL_CURRENT_SAVED_LOCAL_GROUND_CHAIN_ONLY',nativeGroundChainReportSHA256:physicalSHA,originalBankReportSHA256:receipt.provenance.bank.sha256,fullNativeGroundFingerprint:recipe.fullNativeGroundFingerprint,selectedProfileSHA256:document.selectedProfileSHA256,bankVisualAccepted:false,globalMapOrWorldAccepted:false,serverIntegrated:false,runtimePerformanceAccepted:false};
  query.requirePublishedAuthority(document);
 }else{
  assert(!physicalSHA,'physical receipt SHA without a physical receipt');
  const bankFile=arg('--bank-report'),bankSHA=arg('--bank-report-sha256');assert(bankFile&&/^[0-9a-f]{64}$/.test(bankSHA||''),'one-time actual native acceptance required for publication');assert.equal(digest(bankFile),bankSHA);const bank=read(bankFile);
  assert.equal(bank.schema,'roa.currentBankOverviewSyncDraftReport.v1');assert.equal(bank.status,'CANDIDATE_GENERATED_SOURCE_AND_OTHER_SECTOR_FILE_GUARDS_ONLY');assert.equal(bank.error,null);
  for(const key of ['protectedChanged','authoritativeFilePinProblems','sourceImportDependenciesChanged'])assert.deepEqual(bank[key],[]);
  assert(bank.savedStreetCurrentSourceChain.length>0);for(const chain of bank.savedStreetCurrentSourceChain){
   assert.equal(chain.status,'EXACT_CURRENT_BASE_PARKING_AND_STREET_CHAIN_MATCH_SAVED_LOCAL_ONLY');assert(chain.warehouseOriginalMatchesCurrentGeneric&&chain.warehouseCarveEqualsStreetOriginalFullNative&&chain.all11NativeStreetReplaysEqualSaved&&chain.cleanupVerified);assert.deepEqual(chain.borrowedStateProblems,[]);
   assert.equal(chain.nativeReplays.length,11);assert(chain.nativeReplays.every(row=>row.fullNativeReplayEqualsSaved&&row.savedFingerprint===row.replayFingerprint));assert.equal(chain.nativeReplays[0].savedFingerprint,recipe.fullNativeGroundFingerprint);assert.equal(chain.nativeReplays[0].savedMesh,recipe.meshIdentity);
  }
  for(const p of [asset,scene,profilePath]){const row=Object.entries(bank.protectedBefore).find(([k])=>path.resolve(k).toLowerCase()===p.toLowerCase());assert(row);assert.equal(row[1],digest(p));}
  document.authority={kind:'ACTUAL_CURRENT_BASE_PARKING_AND_ALL11_STREET_NATIVE_CHAIN',actualBankReportSHA256:bankSHA,fullNativeGroundFingerprint:recipe.fullNativeGroundFingerprint,selectedProfileSHA256:document.selectedProfileSHA256};query.requirePublishedAuthority(document);
 }
 // No automatic output overwrite. Root selects a new Logs candidate first;
 // reviewed integration later installs its exact bytes into authored data/.
 assert(!fs.existsSync(output),'output already exists; preserve prior generated data');fs.writeFileSync(output,JSON.stringify(document)+'\n');console.log(JSON.stringify({status:'GENERATED_NATIVE_BOUND_SAVED_GROUND_CANDIDATE',file:output,sha256:digest(output),bytes:fs.statSync(output).size,serverRuntimeReadsLogs:false}));
}
