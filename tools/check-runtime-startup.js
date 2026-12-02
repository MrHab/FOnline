'use strict';
const assert=require('node:assert/strict');
const { startRuntime }=require('../src/server/runtime-startup');
const order=[];let pending,heap=100;
const metrics=startRuntime({schedule:fn=>{pending=fn;},warmup:()=>order.push('warmup'),
  collectGarbage:()=>{order.push('gc');heap=30;},listen:()=>{assert(metrics.ready);order.push('listen');},memoryUsage:()=>({heapUsed:heap})});
assert.deepEqual(order,[],'Server opened while module initialization temporaries were still live');
pending();assert.deepEqual(order,['warmup','gc','listen']);assert.equal(metrics.heapBeforeGcBytes,100);assert.equal(metrics.heapAfterGcBytes,30);
assert(metrics.manualGcAvailable);
let listened=false;
const noGc=startRuntime({schedule:fn=>fn(),warmup(){},listen:()=>{listened=true;},memoryUsage:()=>({heapUsed:40})});
assert(listened&&noGc.ready&&!noGc.manualGcAvailable);
let collected=false;
assert.throws(()=>startRuntime({schedule:fn=>fn(),warmup(){throw new Error('invalid world');},collectGarbage:()=>{collected=true;},listen:()=>assert.fail('Invalid warmup opened server')}),/invalid world/);
assert(!collected);
// Execute the production warmup callback: an almost-zero elapsed world time
// must still initialize its cold paths before clients can connect.
const fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../server'),'utf8');
const calls=[];
const storage={arrays:1,vertices:3,packedBytes:72};
const terrain={prepareSavedGroundSupport:()=>calls.push('saved'),find:()=>({bridges:[{}]})};
const context={
  terrainRuntimeStorage:null,
  global:{},startRuntime:options=>{options.warmup();return {};},
  require:id=>{if(id==='./src/server/sector-catalog')return{loadRuntimeTerrain:()=>{calls.push('catalog');return {terrain,storage};}};if(id==='./src/server/sector-bridge-ribbon')return{pinBridgeRibbon:()=>calls.push('bridge')};throw new Error('Unexpected startup dependency '+id);},
  LOCATIONS:{sluiceCity:{id:'sluiceCity'}},
  persistSaves:{characterJsonVersions:{enable:()=>calls.push('versions')}},
  serverRunWorldEconomicMutation:(participants,fn)=>{assert.equal(participants.length,0);calls.push('begin');fn();calls.push('commit');},
  serverTickEcology:now=>{assert(Number.isFinite(now));assert(now<=Date.now());calls.push('ecology');},
  WASTELAND_SIM:{tick:(now,options)=>{assert(Number.isFinite(now));assert.equal(options.force,true);calls.push('tick');return true;}},
  invalidateWastelandPublicCache:()=>calls.push('invalidate'),syncWorldSiteLocationDefinitions:()=>calls.push('sites'),
  syncWorldCaravanPlayerTransfers:()=>calls.push('transfers'),
  serverMobilePartyPositions:now=>{assert(Number.isFinite(now));calls.push('positions');}
};
const entry=source.indexOf('const runtimeTerrain = '),entryEnd=source.indexOf('// Prepare immutable saved support',entry);
assert(entry>=0&&entryEnd>entry);
vm.runInNewContext(source.slice(entry,entryEnd)+'\n'+source.slice(source.lastIndexOf('const startupWarmupMetrics = startRuntime(')),context);
assert.strictEqual(context.terrainRuntimeStorage,storage,'Startup lost the first packing receipt');
assert.deepEqual(calls,['catalog','saved','bridge','begin','ecology','tick','invalidate','sites','commit','transfers','positions','versions']);
console.log('Runtime startup OK: initialization unwound, warmup then collection then listen, metrics, no-GC compatibility and fail-closed warmup.');
