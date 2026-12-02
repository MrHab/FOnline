'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const proof=require('./lib/stvor-bank-closure-ground-continuity'),runtime=require('../src/server/stvor-street-ground');
assert.equal(process.versions.node.split('.')[0],'22');
const arg=n=>{const i=process.argv.indexOf(n);return i<0?null:process.argv[i+1];};
assert(arg('--before')&&arg('--publication'),'native before and generated publication folders required');
const root=path.resolve(__dirname,'..'),before=path.resolve(arg('--before')),pub=path.resolve(arg('--publication'));
const read=p=>JSON.parse(fs.readFileSync(p,'utf8').replace(/^\uFEFF/,'')),hash=p=>proof.sha(fs.readFileSync(p));
const priorRecipeBytes=fs.readFileSync(path.join(pub,'previous-source.json')),priorGroundBytes=fs.readFileSync(path.join(pub,'previous-ground.json')),recipe=JSON.parse(priorRecipeBytes);
const full=p=>path.resolve(root,p),meshReader=require('./lib/unity-authored-mesh').readMesh;
const input={priorRecipeBytes,priorGroundBytes,beforeCity:read(path.join(before,'city.json')),currentCity:read(full(recipe.dataInputFiles.definition)),
 beforeScene:fs.readFileSync(path.join(before,'city.unity'),'utf8'),currentScene:fs.readFileSync(full(recipe.scene.path),'utf8'),
 layout:read(full(recipe.dataInputFiles.layout)),parking:read(full(recipe.dataInputFiles.parking)),profile:read(full(recipe.profileResource.path)),
 meshAssetSHA256:hash(full(recipe.meshAsset.path)),profileResourceSHA256:hash(full(recipe.profileResource.path)),readMesh:meshReader};
const result=proof.qualify(input),receipt=read(path.join(pub,'continuity.json'));
if(receipt.previousPublication){
 const oldGround=read(path.join(pub,'previous-installed-ground.json')),oldRecipe=read(path.join(pub,'previous-installed-source.json'));
 assert.equal(oldGround.source.authoredRecipeSHA256,hash(path.join(pub,'previous-installed-source.json')));
 assert.deepEqual(oldGround.authority.unchangedGroundContinuation,oldRecipe.unchangedGroundContinuation);
 result.previousPublication={groundSHA256:hash(path.join(pub,'previous-installed-ground.json')),sourceSHA256:hash(path.join(pub,'previous-installed-source.json')),receiptSHA256:oldGround.authority.unchangedGroundContinuation.receiptSHA256};
}
assert.deepEqual(result,receipt);
const candidate=read(path.join(pub,'candidate-ground.json')),nextRecipe=read(path.join(pub,'candidate-source.json'));
assert.equal(nextRecipe.scene.sha256,hash(full(recipe.scene.path)));assert.equal(candidate.source.authoredRecipeSHA256,hash(path.join(pub,'candidate-source.json')));
assert.equal(candidate.authority.unchangedGroundContinuation.receiptSHA256,hash(path.join(pub,'continuity.json')));
const originalAuthority={...candidate.authority};delete originalAuthority.unchangedGroundContinuation;
assert.deepEqual(originalAuthority,JSON.parse(priorGroundBytes).authority,'historical authority changed');
runtime.requirePublishedAuthority(candidate);runtime.validateAuthoredInputs(candidate,{layout:input.layout,parking:input.parking,definition:input.currentCity});
const a=runtime.createPositionIndex(JSON.parse(priorGroundBytes),input.profile),b=runtime.createPositionIndex(candidate,input.profile);
let equalQueries=0;
for(let x=-80;x<=80;x+=5)for(let z=-80;z<=80;z+=5){assert.deepEqual(b(x,z),a(x,z));equalQueries++;}
const rejected=[];
function rejects(name,change){assert.throws(()=>proof.qualify({...input,...change}));rejected.push(name);}
const changedCity=structuredClone(input.currentCity);changedCity.spawn.x+=1;rejects('unrelated location change',{currentCity:changedCity});
const missingPart=structuredClone(input.currentCity);missingPart.objects.find(x=>x.id==='stvor_bank_entrance').collisionParts.pop();rejects('missing facade collision',{currentCity:missingPart});
const changedLayout={...input.layout,unexpectedChange:true};rejects('changed infrastructure layout',{layout:changedLayout});
rejects('changed physical mesh asset',{meshAssetSHA256:'0'.repeat(64)});
rejects('changed ground vertex',{readMesh:reference=>{const m=meshReader(reference);return {...m,vertices:[[m.vertices[0][0],m.vertices[0][1]+.01,m.vertices[0][2]],...m.vertices.slice(1)]};}});
rejects('changed ground index',{readMesh:reference=>{const m=meshReader(reference),indices=[...m.indices];indices[0]=indices[0]+1;return {...m,indices};}});
rejects('changed existing scene pose',{currentScene:input.currentScene.replace('m_LocalPosition: {x: -28.75, y: 0.39701027, z: 33.75}','m_LocalPosition: {x: -28.75, y: 0.39701027, z: 34.75}')});
rejects('changed native facade bounds',{currentScene:input.currentScene.replace('m_Size: {x: 1.1393948, y: 2.9900002, z: 0.28}','m_Size: {x: 1.1393948, y: 2.9900002, z: 0.38}')});
const forged=JSON.parse(priorGroundBytes);forged.authority.nativeGroundChainReportSHA256='0'.repeat(64);rejects('rewritten prior authority',{priorGroundBytes:Buffer.from(JSON.stringify(forged)+'\n')});
if(process.argv.includes('--installed')){
 assert.equal(hash(full('data/kromka/stvor-street-ground.json')),hash(path.join(pub,'candidate-ground.json')));
 assert.equal(hash(full('data/kromka/stvor-street-support-source.json')),hash(path.join(pub,'candidate-source.json')));
}
console.log(JSON.stringify({status:'PASS_EXACT_GROUND_CONTINUATION_AND_REJECTIONS',equalQueries,rejected,installed:process.argv.includes('--installed'),historicalAuthorityPreserved:true,unityLaunched:false}));
