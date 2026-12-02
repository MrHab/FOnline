'use strict';
// One-shot explicit authoring continuation. Output and originals go to a new
// caller-selected folder before the two authored files are installed.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const proof=require('./lib/stvor-bank-closure-ground-continuity'),runtime=require('../src/server/stvor-street-ground');
assert.equal(process.versions.node.split('.')[0],'22');
const arg=n=>{const i=process.argv.indexOf(n);return i<0?null:process.argv[i+1];};
const root=path.resolve(__dirname,'..'),before=path.resolve(arg('--before')||''),output=path.resolve(arg('--output')||'');
assert(arg('--before')&&arg('--output')&&!fs.existsSync(output),'new output directory and exact native before directory required');
const sourcePath=path.join(root,'data/kromka/stvor-street-support-source.json'),groundPath=path.join(root,'data/kromka/stvor-street-ground.json');
const read=p=>JSON.parse(fs.readFileSync(p,'utf8').replace(/^\uFEFF/,'')),hash=p=>proof.sha(fs.readFileSync(p));
const installedRecipeBytes=fs.readFileSync(sourcePath),installedGroundBytes=fs.readFileSync(groundPath);
const previousPublication=arg('--prior-publication')?path.resolve(arg('--prior-publication')):null;
const priorRecipeBytes=previousPublication?fs.readFileSync(path.join(previousPublication,'previous-source.json')):installedRecipeBytes;
const priorGroundBytes=previousPublication?fs.readFileSync(path.join(previousPublication,'previous-ground.json')):installedGroundBytes;
const recipe=JSON.parse(priorRecipeBytes),prior=JSON.parse(priorGroundBytes);
let previousProof=null;
if(previousPublication){
 assert.equal(hash(path.join(previousPublication,'candidate-ground.json')),proof.sha(installedGroundBytes),'installed ground differs from exact preceding publication');
 assert.equal(hash(path.join(previousPublication,'candidate-source.json')),proof.sha(installedRecipeBytes),'installed recipe differs from exact preceding publication');
 const installed=JSON.parse(installedGroundBytes),installedRecipe=JSON.parse(installedRecipeBytes),historical={...installed.authority};delete historical.unchangedGroundContinuation;
 assert.deepEqual(historical,prior.authority,'original historical authority must remain intact');
 assert.equal(installed.source.authoredRecipeSHA256,proof.sha(installedRecipeBytes));
 const receiptSHA256=hash(path.join(previousPublication,'continuity.json'));
 assert.equal(installed.authority.unchangedGroundContinuation.receiptSHA256,receiptSHA256);
 assert.deepEqual(installedRecipe.unchangedGroundContinuation,installed.authority.unchangedGroundContinuation);
 previousProof={groundSHA256:proof.sha(installedGroundBytes),sourceSHA256:proof.sha(installedRecipeBytes),receiptSHA256};
}
const full=p=>path.resolve(root,p),scenePath=full(recipe.scene.path),cityPath=full(recipe.dataInputFiles.definition);
const input={priorGroundBytes,priorRecipeBytes,beforeCity:read(path.join(before,'city.json')),currentCity:read(cityPath),
 beforeScene:fs.readFileSync(path.join(before,'city.unity'),'utf8'),currentScene:fs.readFileSync(scenePath,'utf8'),
 layout:read(full(recipe.dataInputFiles.layout)),parking:read(full(recipe.dataInputFiles.parking)),profile:read(full(recipe.profileResource.path)),
 meshAssetSHA256:hash(full(recipe.meshAsset.path)),profileResourceSHA256:hash(full(recipe.profileResource.path)),readMesh:require('./lib/unity-authored-mesh').readMesh};
const receipt=proof.qualify(input);if(previousProof)receipt.previousPublication=previousProof;
const receiptBytes=Buffer.from(JSON.stringify(receipt,null,2)+'\n'),receiptSHA256=proof.sha(receiptBytes);
const continuation={kind:'EXACT_UNCHANGED_GROUND_TWO_BANK_FACADE_COLLIDERS',receiptSHA256,priorGroundSHA256:proof.sha(priorGroundBytes),priorRecipeSHA256:proof.sha(priorRecipeBytes)};
if(previousProof)continuation.previousPublication=previousProof;
const nextRecipe={...recipe,scene:{...recipe.scene,sha256:hash(scenePath)},unchangedGroundContinuation:continuation};
const nextRecipeBytes=Buffer.from(JSON.stringify(nextRecipe,null,2)+'\n');
const next={...prior,authoredInputs:{...prior.authoredInputs,locationDefinitionSHA256:runtime.profileHash(input.currentCity)},
 source:{...prior.source,scene:nextRecipe.scene,authoredRecipeSHA256:proof.sha(nextRecipeBytes)},authority:{...prior.authority,unchangedGroundContinuation:continuation}};
runtime.requirePublishedAuthority(next);runtime.validateAuthoredInputs(next,{layout:input.layout,parking:input.parking,definition:input.currentCity});
runtime.createPositionIndex(next,input.profile);
const nextBytes=Buffer.from(JSON.stringify(next)+'\n');
fs.mkdirSync(output,{recursive:true});
for(const [name,bytes]of Object.entries({'previous-ground.json':priorGroundBytes,'previous-source.json':priorRecipeBytes,'continuity.json':receiptBytes,'candidate-source.json':nextRecipeBytes,'candidate-ground.json':nextBytes}))fs.writeFileSync(path.join(output,name),bytes,{flag:'wx'});
if(previousProof){fs.writeFileSync(path.join(output,'previous-installed-ground.json'),installedGroundBytes,{flag:'wx'});fs.writeFileSync(path.join(output,'previous-installed-source.json'),installedRecipeBytes,{flag:'wx'});}
if(process.argv.includes('--install')){
 // Recheck mutable inputs immediately before the narrow two-file install.
 assert.equal(hash(sourcePath),proof.sha(installedRecipeBytes));assert.equal(hash(groundPath),proof.sha(installedGroundBytes));
 assert.equal(hash(scenePath),nextRecipe.scene.sha256);assert.deepEqual(read(cityPath),input.currentCity);
 assert.equal(hash(full(recipe.meshAsset.path)),input.meshAssetSHA256);assert.equal(hash(full(recipe.profileResource.path)),input.profileResourceSHA256);
 assert.deepEqual(read(full(recipe.dataInputFiles.layout)),input.layout);assert.deepEqual(read(full(recipe.dataInputFiles.parking)),input.parking);
 try{fs.writeFileSync(sourcePath,nextRecipeBytes);fs.writeFileSync(groundPath,nextBytes);}
 catch(error){fs.writeFileSync(sourcePath,installedRecipeBytes);fs.writeFileSync(groundPath,installedGroundBytes);throw error;}
}
console.log(JSON.stringify({status:process.argv.includes('--install')?'PASS_INSTALLED_EXACT_GROUND_CONTINUATION':'PASS_CANDIDATE_EXACT_GROUND_CONTINUATION',receiptSHA256,groundSHA256:proof.sha(nextBytes),sourceSHA256:proof.sha(nextRecipeBytes),output,unityLaunched:false,terrainModified:false,historicalAuthorityPreserved:true}));
