'use strict';
// Real accepted saved-plane data and production candidate arithmetic. Tiny VM
// require host records data loads; no server, worker thread or Unity process.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),crypto=require('node:crypto');
assert.equal(process.versions.node.split('.')[0],'22');
const repo=path.resolve(__dirname,'..'),dataPath=path.join(repo,'data/kromka/stvor-street-ground.json'),recipePath=path.join(repo,'data/kromka/stvor-street-support-source.json');
const digest=p=>crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex'),read=p=>JSON.parse(fs.readFileSync(p,'utf8').replace(/^\uFEFF/,''));
const document=read(dataPath),recipe=read(recipePath);
assert.equal(document.authority.kind,'ACTUAL_CURRENT_SAVED_LOCAL_GROUND_CHAIN_ONLY');
assert.equal(document.source.authoredRecipeSHA256,digest(recipePath));
assert.equal(document.authority.originalBankReportSHA256,'747d2240206f89580236214efd786f8ea1fdbd471e07c02d7a6098a481e651a7');
assert.equal(document.source.meshIdentity,recipe.meshIdentity);assert.equal(document.source.fullNativeGroundFingerprint,recipe.fullNativeGroundFingerprint);
const profile=require('../src/server/sector-terrain').find('sluiceCity');
const authored={layout:read(path.join(repo,'data/kromka/stvor-infrastructure-layout.json')),parking:read(path.join(repo,'data/kromka/stvor-warehouse-parking.json')),definition:read(path.join(repo,'data/locations/sluiceCity.json'))};
const source=fs.readFileSync(path.join(repo,'src/server/stvor-street-ground.js'),'utf8'),loads=[];
const values=new Map([['../../data/kromka/stvor-street-ground.json',document],['../../data/kromka/stvor-infrastructure-layout.json',authored.layout],['../../data/kromka/stvor-warehouse-parking.json',authored.parking],['../../data/locations/sluiceCity.json',authored.definition]]);
function loadProvider(){
 const context={module:{exports:{}},Buffer,require:name=>{if(name==='node:crypto')return crypto;assert(values.has(name),'unexpected provider import '+name);loads.push(name);return values.get(name);}};
 vm.runInNewContext(source,context,{filename:'stvor-street-ground.js'});return context.module.exports;
}
const provider=loadProvider();provider.requirePublishedAuthority(document);
assert.equal(provider.support({locationId:'otherCity'},0,0),null);assert.throws(()=>provider.support(profile,0,0),/before startup preparation/);assert.deepEqual(loads,[]);
const beforePackedSignature=provider.profileHash(profile);
const started=performance.now(),prepared=provider.prepare(profile),prepareMs=performance.now()-started;
require('../src/server/compact-terrain-vertices').compactSectorPatchVertices(require('../data/kromka/sector-surfaces.json'));
assert.equal(provider.profileHash(profile),beforePackedSignature,'Compaction changed the selected city serialized signature');
assert.equal(prepared.ownerLocationId,'sluiceCity');assert.equal(prepared.vertexCount,192699);assert.equal(prepared.indexCount,409899);assert(Object.isFrozen(prepared));assert.equal(new Set(loads).size,4);assert.equal(loads.length,4);
for(let i=0;i<10;i++)assert.strictEqual(provider.prepare(profile),prepared);
assert.equal(loads.length,4,'repeated preparation must not read/index again');
// Frozen actual native witnesses from the independently accepted local mesh.
const actual={worstHeightWitnesses:[{"x":14.9,"z":45,"native":{"height":0.8696075081825256,"slope":0.1}},{"x":-37.7432556,"z":10.8438492,"native":{"height":-1.4059321880340576,"slope":0.10000116799756155}},{"x":18.1,"z":45,"native":{"height":1.1896075010299683,"slope":0.1}},{"x":-43.53278,"z":8.212248,"native":{"height":-1.620768666267395,"slope":0.04666022949229968}},{"x":-11.25792,"z":18.0227852,"native":{"height":-0.11037810891866684,"slope":0.09669395434351383}},{"x":-14.3966188,"z":17.43428,"native":{"height":-0.23252104222774506,"slope":0.047979934261332687}},{"x":-8.119222,"z":18.6112919,"native":{"height":0.0021305419504642487,"slope":0.07302837042928718}},{"x":-34.8484955,"z":12.15965,"native":{"height":-1.234169602394104,"slope":0.07602458076506613}},{"x":-11.2135029,"z":-56.8936653,"native":{"height":-2.0519111156463623,"slope":0.028238152266227064}},{"x":-6.35029936,"z":-61.8365746,"native":{"height":-2.059394359588623,"slope":0.028573115616623054}},{"x":-9.90586948,"z":-58.831234,"native":{"height":-2.0803680419921875,"slope":0.03386401950451903}},{"x":-8.265287,"z":-60.49633,"native":{"height":-2.0797531604766846,"slope":0.023726386449580382}}]},samples=[];
const firstStarted=performance.now();const first=provider.support(profile,14.9,45),firstQueryMs=performance.now()-firstStarted;assert(Math.abs(first.height-0.8696075081825256)<1e-7);
for(const row of actual.worstHeightWitnesses){const got=provider.support(profile,row.x,row.z);assert(Math.abs(got.height-row.native.height)<1e-7);assert(Math.abs(got.slope-row.native.slope)<1e-9);samples.push({x:row.x,z:row.z,height:got.height,slope:got.slope});}
assert(Math.abs(provider.support(profile,20.5,33.75).height-0.4076269)<1e-7);assert.equal(provider.support(profile,-81,0),null);
assert.equal(loads.length,4,'first/repeated city queries must not read or initialize saved data');
assert.throws(()=>provider.support({...profile},14.9,45),/replaced profile/);assert.throws(()=>provider.prepare({...profile}),/identity changed/);
assert.throws(()=>provider.requirePublishedAuthority({...document,authority:null}),/unpublished/);
assert.throws(()=>provider.requirePublishedAuthority({...document,authority:{...document.authority,nativeGroundChainReportSHA256:'not-a-sha'}}),/native provenance/);
for(const key of ['bankVisualAccepted','globalMapOrWorldAccepted','serverIntegrated','runtimePerformanceAccepted'])assert.throws(()=>provider.requirePublishedAuthority({...document,authority:{...document.authority,[key]:true}}),/physical ground authority cannot accept/);
assert.throws(()=>provider.validateAuthoredInputs(document,{...authored,layout:{...authored.layout,changedForFixture:true}}),/authored layout/);
console.log(JSON.stringify({schema:'roa.savedStvorGroundAcceptedPrewarmBehavior.v1',status:'PASS_ACCEPTED_REAL_PLANE_PREWARM_AND_QUERY_ONLY',node:process.version,acceptedDataSHA256:digest(dataPath),physicalReceiptSHA256:document.authority.nativeGroundChainReportSHA256,providerSHA256:digest(path.join(repo,'src/server/stvor-street-ground.js')),prepareMs,firstQueryMs,dataModuleLoads:loads.length,repeatedPrepareReturnsSameMetadata:true,queriesDoNotLoadOrPrepare:true,unpreparedAndReplacedProfileRejected:true,physicalScopeCannotEscalate:true,samples,parkingPreserved:true,originalFailedBankProvenancePreserved:true,packingPreservesProfileSignature:true,serverLaunched:false,UnityLaunched:false,liveMovementAccepted:false}));
