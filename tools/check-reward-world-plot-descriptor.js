'use strict';
// Narrow descriptor consumer only. Default CLI reuses the existing source-only
// isolation wrapper; neither direct run() nor --isolated may fault-write main.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const ROOT=path.resolve(__dirname,'..'),sha=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const isolation=require('./check-reward-world-source-guard'),runner=require('./analyze-reward-world');
const disposable=()=>isolation.disposable();
function run({pins}={}){
 const owned=disposable();pins??=owned.pins;assert.deepEqual(pins,owned.pins);
 const core=require('./reward-world-model'),plot=require('./reward-world-plot-budget'),guard=require('./reward-world-source-guard');
 const world=core.createWorld({profile:'young',seed:17,sourceMode:'authored',resourceLocationIds:[],seedProfile:'none',premiumShare:0,
  strategyMode:'maintained',budgetMode:'native',clockMode:'native',referenceMode:'authored',progressionMode:'native',
  intentMode:'persistent',stationAccessMode:'native-plots',plotBudgetMode:'native',budgetMarketHubLocationId:'settlement',
  agents:[{id:'descriptor_owner',role:'producer',tier:1,professionTier:1,premium:false,wallet:1000,inventory:[]}]});
 const sourceHashes=runner.sourceHashes({authoredResources:true,nativePlots:true});
 for(const [key,value]of Object.entries(sourceHashes))assert.equal(pins[key],value,'Actual descriptor source not pinned: '+key);
 const wire=w=>JSON.parse(JSON.stringify(core.snapshot(w))),before=wire(world),strict=plot.descriptor(world),files=plot.sourceFiles(world);
 const scoped=guard.withPinnedSources(pins,()=>plot.descriptor(world));
 assert.deepEqual(scoped,strict);assert.deepEqual(plot.sourceFiles(world),files);
 assert.equal(scoped.sourceHashes['tools/reward-world-source-guard.js'],pins['tools/reward-world-source-guard.js']);
 assert.throws(()=>{scoped.sourceHashes['tools/reward-world-plot-budget.js']='forged';},TypeError);
 assert.deepEqual(plot.descriptor(world),strict);assert.deepEqual(wire(world),before);
 for(const key of ['data/kromka/apocalypse-weapons.json','tools/reward-world-source-guard.js']){
  const partial={...pins};delete partial[key];
  assert.throws(()=>guard.withPinnedSources(partial,()=>plot.descriptor(world)),/Consumed source is not pinned/);
 }
 const originalAlias=plot.candidateSourceFile;
 try{
  plot.candidateSourceFile=__filename;
  assert.equal(plot.descriptor(world).sourceHashes['tools/reward-world-plot-budget.js'],sha(__filename));
  assert.throws(()=>guard.withPinnedSources(pins,()=>plot.descriptor(world)),/does not support candidate source aliases/);
  plot.candidateSourceFile=path.join(ROOT,'tools/reward-world-plot-budget.js');
  assert.throws(()=>guard.withPinnedSources(pins,()=>plot.descriptor(world)),/does not support candidate source aliases/);
 }finally{plot.candidateSourceFile=originalAlias;}
 const target=path.join(ROOT,'data/kromka/apocalypse-weapons.json'),bytes=fs.readFileSync(target);
 let callbackInvoked=false;
 try{
  disposable();fs.writeFileSync(target,Buffer.concat([bytes,Buffer.from('\n')]));
  assert.throws(()=>guard.withPinnedSources(pins,()=>{callbackInvoked=true;return plot.descriptor(world);}),/Pinned source changed/);
  assert.equal(callbackInvoked,false);
  assert.throws(()=>core.restore(before),/source files changed|policy identity/);
 }finally{disposable();fs.writeFileSync(target,bytes);}
 try{
  assert.throws(()=>guard.withPinnedSources(pins,()=>{
   assert.deepEqual(plot.descriptor(world),strict);disposable();fs.writeFileSync(target,Buffer.concat([bytes,Buffer.from('\n')]));return true;
  }),/Pinned source changed/);
 }finally{disposable();fs.writeFileSync(target,bytes);}
 assert.equal(sha(target),pins['data/kromka/apocalypse-weapons.json']);assert.equal(guard.lookup([]),null);
 assert.deepEqual(guard.withPinnedSources(pins,()=>plot.descriptor(world)),strict);
 assert.deepEqual(wire(core.restore(before)),before);assert.deepEqual(wire(world),before);
 const c=core.conservation(world);assert.equal(c.cash.difference,0);assert.equal(c.items.difference,0);
 const sourceHashesAfter=runner.sourceHashes({authoredResources:true,nativePlots:true});assert.deepEqual(sourceHashesAfter,sourceHashes);
 return {schema:'roa.nativePlotDescriptorCheck.v1',status:'pass',count:3,sourceHashes,sourceHashesAfter,
  groups:['strict/scoped descriptor equality + exact consumed pins','strict-only alias rejection in physical pinned scope','entry/exit source drift + strict restore refusal + cleanup'],
  descriptorHash:strict.descriptorHash,sourceKeys:Object.keys(strict.sourceHashes).length,sourceChanged:[],worldUnchanged:true,
  scope:'new descriptor consumer only; no old source-guard suite or speedup/equilibrium claim'};
}
if(require.main===module){
 if(!process.argv.includes('--isolated')){
  assert.equal(process.argv.length,2,'Default descriptor check self-isolates; child paths are not public options');
  isolation.runIsolated({checkFile:'tools/check-reward-world-plot-descriptor.js'});
 }else{
  const owned=disposable(),pinArg=process.argv.find(x=>x.startsWith('--pins='))?.slice(7),resultArg=process.argv.find(x=>x.startsWith('--result='))?.slice(9);
  assert(pinArg&&resultArg);assert.equal(fs.realpathSync(path.resolve(pinArg)),owned.pinFile);assert.equal(path.resolve(resultArg),owned.resultFile);
  const result=run({pins:owned.pins});fs.writeFileSync(owned.resultFile,JSON.stringify(result,null,2)+'\n',{flag:'wx'});
  console.log(`check-reward-world-plot-descriptor: PASS (${result.count} narrow consumer groups; no old source-guard groups)`);
 }
}
module.exports={run};
