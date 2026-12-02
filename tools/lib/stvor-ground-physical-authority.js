'use strict';
// Candidate target tools/lib/stvor-ground-physical-authority.js. Publication
// tooling only. No game runtime imports this module or reads these receipts.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const sha=bytes=>crypto.createHash('sha256').update(bytes).digest('hex');
const evidence={
 bank:['current-bank-overview-sync-e26eea13cb8c41c6a9255fd9bd06d379/report.json','747d2240206f89580236214efd786f8ea1fdbd471e07c02d7a6098a481e651a7'],
 terminal:['owned-current-bank-20261113T233923298Z-c7c39c158eba47e5889dc1c20c89137b-terminal.json','e3bca58df8563064c39a6020567ff2938be92833de5c7fdf2d080282fe9a86eb'],
 recovery:['owned-bank-glyph-failure-recovery-4ad57c81fa7b41fb8a5bbddbe091f750/recovery.json','c509a8dc309494c7a254b4ded96c5967e1d9af448c51c012d1aeb374393f2428'],
 postreview:['owned-bank-glyph-failure-recovery-4ad57c81fa7b41fb8a5bbddbe091f750/independent-recovery-and-source-integration-postreview.json','560ca97047b0150add1a91736484e368cc6a1310afe4a636f9deef0f411a489f']
};
const norm=p=>path.resolve(p).toLowerCase();
function hashFile(p){
 const hash=crypto.createHash('sha256'),buffer=Buffer.allocUnsafe(1024*1024),fd=fs.openSync(p,'r');
 try{let length;while((length=fs.readSync(fd,buffer,0,buffer.length,null))>0)hash.update(buffer.subarray(0,length));return hash.digest('hex');}
 finally{fs.closeSync(fd);}
}
function qualify({repo,recipe,profileHash}){
 assert.equal(process.versions.node.split('.')[0],'22');repo=path.resolve(repo);
 assert.equal(recipe.schema,'roa.authoredStvorSavedGroundSource.v1');assert.equal(recipe.ownerLocationId,'sluiceCity');assert.equal(recipe.ownerZoneId,'z_08_13');assert.equal(recipe.vertexCount,192699);assert.equal(recipe.indexCount,409899);
 assert.deepEqual(recipe.frameBits,[1065353216,0,0,0,0,1065353216,0,0,0,0,1065353216,0,0,0,0,1065353216]);
 const unity=path.join(repo,'unity-client'),logs=path.join(unity,'Logs/game-quality-goal');
 const read=p=>JSON.parse(fs.readFileSync(p,'utf8').replace(/^\uFEFF/,''));
 const digestPin=(p,expected)=>{assert.match(expected,/^[0-9a-f]{64}$/);assert.equal(hashFile(p),expected,'changed pinned file '+p);};
 const pinned={};for(const [name,[relative,digest]]of Object.entries(evidence)){const p=path.join(logs,relative);digestPin(p,digest);pinned[name]={path:p,sha256:digest};}
 const bank=read(pinned.bank.path),terminal=read(pinned.terminal.path),recovery=read(pinned.recovery.path),post=read(pinned.postreview.path);
 assert.equal(bank.schema,'roa.currentBankOverviewSyncDraftReport.v1');assert.equal(bank.status,'FAIL');assert.equal(typeof bank.error,'string');assert(bank.error.length>0);
 for(const key of ['protectedChanged','authoritativeFilePinProblems','sourceImportDependenciesChanged'])assert.deepEqual(bank[key],[]);
 assert.equal(bank.authoritativePinsNeverRebased,true);
 for(const key of ['currentBankPermanentlyOmitted','nativeReloadWholeZoneLosslessnessProven','desktopMobilePixelsAccepted','runtimeOrFullWorldOr96BudgetAccepted'])assert.equal(bank[key],false);
 assert.equal(bank.savedStreetCurrentSourceChain.length,2);
 const chains=bank.savedStreetCurrentSourceChain;
 for(const chain of chains){
  assert.equal(chain.schema,'roa.savedStvorCurrentSourceChain.v1');assert.equal(chain.status,'EXACT_CURRENT_BASE_PARKING_AND_STREET_CHAIN_MATCH_SAVED_LOCAL_ONLY');assert.equal(chain.error,null);
  for(const key of ['versionStampChanged','serverStreetSupportAccepted','wholeWorldOrPixelsAccepted'])assert.equal(chain[key],false);
  for(const key of ['warehouseOriginalMatchesCurrentGeneric','warehouseCarveEqualsStreetOriginalFullNative','ownedReplayNameNormalizedForFingerprintOnly','all11NativeStreetReplaysEqualSaved','cleanupVerified'])assert.equal(chain[key],true);
  assert.equal(chain.warehouseOriginalCurrentGenericMillimetricFaces,chain.currentGenericMillimetricFaces);assert.equal(chain.warehouseCarveFingerprint,chain.streetOriginalFingerprint);
  assert.equal(chain.protectedBaseRectangleCount,1164);assert.deepEqual(chain.borrowedStateProblems,[]);
  assert.equal(chain.borrowedMask.identity,'336b0045f5c917c49aa51869cd9ca601:2800000');assert.equal(chain.borrowedMask.sameNativeTexture,true);
  assert.equal(chain.borrowedMask.rawMipSHA256Base64,'qq17XQi8iOlTKKKD/7JB9oE3WBKjiWiEp6pBtgYnpdw=');assert.deepEqual(chain.borrowedMask.settings,[1024,1024,4,11,1,1]);
  assert.equal(chain.nativeReplays.length,11);assert.equal(new Set(chain.nativeReplays.map(r=>r.savedMesh)).size,11);
  chain.nativeReplays.forEach((row,i)=>{assert.equal(row.ordinal,i);assert.equal(row.fullNativeReplayEqualsSaved,true);assert.match(row.savedFingerprint,/^[0-9a-f]{64}$/);assert.equal(row.savedFingerprint,row.replayFingerprint);});
  assert.equal(chain.nativeReplays[0].savedFingerprint,recipe.fullNativeGroundFingerprint);assert.equal(chain.nativeReplays[0].savedMesh,recipe.meshIdentity);
 }
 // Preview and actual generation each replayed all eleven inputs independently.
 assert.deepEqual(chains[0],chains[1]);
 assert.equal(terminal.schema,'roa.currentBankOverviewOwnedTerminal.v1');assert.equal(terminal.status,'FAIL');assert.equal(terminal.exitCode,2);assert.equal(terminal.interruption,null);
 assert.deepEqual(terminal.reports,[{path:pinned.bank.path.replaceAll('/','\\'),sha256:pinned.bank.sha256}]);
 for(const key of ['projectProcessesMissing','sourcesUnchanged','protectedInputsAndMembershipUnchanged','inputActivationRunnerCoreUnchanged','trustedHelpersUnchanged'])assert.equal(terminal[key],true);
 for(const key of ['ownershipErrors','cleanupErrors','postErrors'])assert.deepEqual(terminal[key],[]);
 assert(terminal.ownedProcessTree.length>0&&terminal.ownedProcessTree.every(p=>p.exited===true));
 assert.equal(terminal.nativeProducerStatus,'FAIL');assert.equal(terminal.nativeCollectionLeakDetected,false);assert.equal(terminal.nativeReloadOrPixelsOrFullWorldOrBudgetAccepted,false);
 // These whole-bank flags explicitly remain false. Recovery is a separate
 // historical custody proof, not permission to call the native bank successful.
 assert.equal(terminal.reportBound,false);assert.equal(terminal.nativeOutputPinsAndScopeBound,false);assert.equal(terminal.safeFailedOutputRestore,false);
 assert.equal(recovery.schema,'roa.ownedFailedBankPreciseRecovery.v1');assert.equal(recovery.status,'PASS_PRECISE_FAILED_OWNED_OUTPUT_AND_CONTEXT_RESTORED');assert.equal(norm(recovery.terminalPath),norm(pinned.terminal.path));assert.equal(recovery.terminalSHA256,pinned.terminal.sha256);
 assert.equal(recovery.nativeReportAcceptance,false);assert.equal(recovery.originalFailurePreserved,true);assert.equal(recovery.targets.length,3);
 for(const row of recovery.targets){digestPin(row.failedBytesBackup,row.beforeRecoverySHA256);digestPin(row.originalBackup,row.restoredSHA256);}
 assert.equal(post.schema,'roa.independentBankRecoveryAndVerifiedSourcePostReview.v1');assert.equal(post.status,'PASS_EXACT_THREE_FILE_RECOVERY_AND_EXACT_THREE_SOURCE_INTEGRATION_POSTCHECK');assert.equal(norm(post.recovery.path),norm(pinned.recovery.path));assert.equal(post.recovery.sha256,pinned.recovery.sha256);
 for(const key of ['threeFailedByteArchivesVerified','threeRestoredBytesMatchExactOriginalBackups','beforeSourceSetMatchesEa23AfterSources','all1006CurrentSourceAndMetaPinsVerified','originalBankFailurePreserved'])assert.equal(post[key],true);
 for(const key of ['glyphOrBankGenerationAccepted','compactVisualAcceptance'])assert.equal(post[key],false);
 digestPin(terminal.activationPath,terminal.activationSHA256);const activation=read(terminal.activationPath);assert.equal(activation.schema,'roa.currentBankOverviewOwnedActivation.v1');assert.equal(activation.nativeLaunched,false);
 const activationDir=path.dirname(terminal.activationPath);assert.equal(activation.outputBackups.length,9);assert.equal(post.restoredNineOutputs.length,9);
 for(const row of post.restoredNineOutputs){assert.equal(row.originalSHA256,row.currentSHA256);assert.equal(row.originalSHA256,row.backupSHA256);const old=activation.outputBackups.find(p=>p.relativePath===row.path);assert(old);assert.equal(old.sha256,row.originalSHA256);digestPin(path.join(activationDir,old.backup),old.sha256);}
 // Current bank/map outputs may now be in another owned bake. They are not
 // physical inputs; the exact archived bytes above prove the prior recovery.
 // Current *inputs* are all rehashed below, without rebasing any old pin.
 const currentPins=new Map(),addPin=(p,digest)=>{p=path.isAbsolute(p)?p:path.join(unity,p);const key=norm(p);assert(!currentPins.has(key)||currentPins.get(key).sha256===digest,'conflicting current pin '+p);currentPins.set(key,{path:p,sha256:digest});};
 for(const pins of [bank.protectedBefore,bank.authoritativeFilePins])for(const [p,digest]of Object.entries(pins))addPin(p,digest);
 const before=new Map(activation.beforeSources.map(r=>[r.path,r])),after=new Map(activation.afterSources.map(r=>[r.path,r]));
 const editor=['Assets/Editor/RoaStvorStreetProfiles.cs','Assets/Editor/RoaStvorWarehouseParking.cs','Assets/Editor/RoaWorldSurfaceGround.cs','Assets/Editor/RoaWorldMapWebGlSceneBudget.cs','Assets/Scripts/Kromka/Authoring/KromkaPlacedObjectAuthoring.cs'];
 const world=activation.beforeSources.filter(r=>r.path.startsWith('Assets/Scripts/World/')&&r.path.endsWith('.cs')).map(r=>r.path);
 assert(world.length>50);const currentWorld=fs.readdirSync(path.join(unity,'Assets/Scripts/World')).filter(n=>n.endsWith('.cs')).map(n=>'Assets/Scripts/World/'+n).sort();assert.deepEqual(currentWorld,[...world].sort(),'World source membership changed');
 for(const relative of [...world,...editor]){const old=before.get(relative),run=after.get(relative);assert(old&&run);assert.equal(old.sha256,run.sha256);assert.equal(old.metaSHA256,run.metaSHA256);addPin(relative,old.sha256);addPin(relative+'.meta',old.metaSHA256);}
 // The temporary bank instrumentation was restored to its exact original.
 // Prove its generic-ground method is identical apart from the single call
 // that recorded the already accepted native source-chain subproof.
 const baker=activation.sourceChanges.find(r=>r.target==='Assets/Editor/RoaWorldSurfaceBaker.cs');assert(baker&&!baker.addition);digestPin(baker.candidate.path,baker.newSHA256);digestPin(path.join(activationDir,baker.backup),baker.beforeSHA256);
 const clean=s=>s.replaceAll('\r\n','\n'),method=s=>{const start=s.indexOf('        private static bool SavedGeometryMatchesCurrent('),end=s.indexOf('        private static void Bake()',start);assert(start>=0&&end>start);return s.slice(start,end);};
 const injected='                // Deliberate saved Stvor driveway/street layers are authenticated\n                // from the current generic source by existing native producers.\n                if(profile.locationId=="sluiceCity"&&RoaStvorSavedSurfaceChain.Matches(profile,ground,visible))return true;\n';
 const oldMethod=method(clean(fs.readFileSync(path.join(activationDir,baker.backup),'utf8'))),runMethod=method(clean(fs.readFileSync(baker.candidate.path,'utf8')));assert.equal(runMethod.split(injected).length,2);assert.equal(runMethod.replace(injected,''),oldMethod);
 addPin(baker.target,baker.beforeSHA256);addPin(baker.target+'.meta',before.get(baker.target).metaSHA256);
 const nativeHelper=activation.sourceChanges.find(r=>r.target==='Assets/Editor/RoaStvorSavedSurfaceChain.cs');assert(nativeHelper?.addition);digestPin(nativeHelper.candidate.path,nativeHelper.newSHA256);assert.equal(after.get(nativeHelper.target).sha256,nativeHelper.newSHA256);
 for(const pin of currentPins.values())digestPin(pin.path,pin.sha256);
 for(const pin of [recipe.scene,recipe.meshAsset,recipe.profileResource]){const absolute=path.resolve(repo,pin.path);assert.equal(currentPins.get(norm(absolute))?.sha256,pin.sha256);}
 const profile=read(path.resolve(repo,recipe.profileResource.path));
 return {schema:'roa.currentSavedStvorGroundAuthority.v1',status:'PASS_CURRENT_SAVED_LOCAL_GROUND_CHAIN_ONLY',ownerLocationId:'sluiceCity',ownerZoneId:'z_08_13',sourceRecipeDocumentSHA256:sha(JSON.stringify(recipe)),selectedProfileSHA256:profileHash(profile),meshIdentity:recipe.meshIdentity,fullNativeGroundFingerprint:recipe.fullNativeGroundFingerprint,provenance:pinned,activation:{path:terminal.activationPath,sha256:terminal.activationSHA256},nativeHelper:{path:nativeHelper.candidate.path,sha256:nativeHelper.newSHA256},genericGroundMethodSHA256:sha(oldMethod),nativeChainCount:2,nativeReplaysPerChain:11,nativeChainSHA256:sha(JSON.stringify(chains)),currentInputPins:[...currentPins.values()].sort((a,b)=>norm(a.path).localeCompare(norm(b.path))),originalBankStatus:'FAIL',originalBankError:bank.error,originalBankFailurePreserved:true,originalTerminalReportBound:false,originalTerminalOutputPinsAndScopeBound:false,recoveredOriginalOutputsProven:true,currentSavedGroundPlaneBytesProven:true,allCurrentNativeImportDependenciesRevalidated:false,bankVisualAccepted:false,globalMapOrWorldAccepted:false,serverIntegrated:false,runtimePerformanceAccepted:false};
}
function validateReceipt(receipt,options){assert.deepEqual(receipt,qualify(options),'physical-only receipt is stale/incomplete or belongs to another native/source proof');return receipt;}
module.exports={qualify,validateReceipt};
