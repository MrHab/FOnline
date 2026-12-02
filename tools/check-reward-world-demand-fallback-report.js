#!/usr/bin/env node
'use strict';
const assert=require('node:assert/strict'),path=require('node:path');
const {spawnSync}=require('node:child_process');
const {runScenario}=require('./analyze-reward-world');
const flags=['--suite=calibration','--budget=native','--clock=native','--intents=persistent',
  '--demand=funded','--demand-hours=24','--demand-poll-seconds=60',
  '--demand-fallback=self-supply','--demand-patience-seconds=300'];
const cli=args=>spawnSync(process.execPath,[path.join(__dirname,'analyze-reward-world.js'),...args],
  {encoding:'utf8',maxBuffer:4*1024*1024});
const planned=cli(flags);assert.equal(planned.status,0,planned.stderr);
for(const row of JSON.parse(planned.stdout).scenarios){
  assert.equal(row.demandFallbackMode,'self-supply');assert.equal(row.demandPatienceMs,300000);
}
const control=cli(flags.map(arg=>arg==='--demand-fallback=self-supply'?'--demand-fallback=wait-only':arg));
assert.equal(control.status,0,control.stderr);
assert(JSON.parse(control.stdout).scenarios.every(row=>row.demandFallbackMode==='wait-only'&&row.demandPatienceMs===300000));
for(const invalid of [
  flags.filter(arg=>!arg.startsWith('--demand-patience-seconds=')),
  flags.filter(arg=>!arg.startsWith('--demand-fallback=')),
  flags.filter(arg=>arg!=='--demand=funded'),
  flags.map(arg=>arg.startsWith('--demand-patience-seconds=')?'--demand-patience-seconds=0':arg),
  flags.map(arg=>arg.startsWith('--demand-patience-seconds=')?'--demand-patience-seconds=3601':arg),
  flags.map(arg=>arg.startsWith('--demand-fallback=')?'--demand-fallback=unknown':arg),
])assert.notEqual(cli(invalid).status,0,'Incoherent fallback plan must fail before simulation');

const scenario={id:'self-supply-report',hours:1,profile:'established',sourceMode:'authored',
  resourceLocationIds:[],seedProfile:'none',strategyMode:'maintained',budgetMode:'native',clockMode:'native',
  intentMode:'persistent',demandMode:'funded',demandBidDurationMs:24*3600000,demandPollMs:60000,
  demandFallbackMode:'self-supply',demandPatienceMs:300000,maxEventsPerHour:10000,
  agents:[{id:'hunter',role:'hunter',tier:1,mode:'pve',species:'dustling',premium:false,wallet:1000,
    inventory:[{id:'pistol',qty:1},{id:'medkit',qty:1},{id:'repairKit',qty:1},
      ...['ore','wood','medicine','chemicals'].map(id=>({id,qty:20}))]}]};
const full=runScenario(scenario,{returnWorld:true});
assert(full.supply.completedHunts>0,'Explicit opening inputs must be crafted and used after real cancellation/refund');
assert(full.world.events.some(row=>row.kind==='player-demand-fallback'&&row.action==='entered'));
assert.equal(full.conservation.cash.difference,0);assert.equal(full.conservation.items.difference,0);
assert.equal(full.evidence.eventsComplete,true);
const limited=runScenario({...scenario,maxEventsPerHour:1});
assert.equal(limited.supply.completedHunts,full.supply.completedHunts);
assert.deepEqual(limited.conservation,full.conservation);
assert.equal(limited.evidence.eventsComplete,false);assert.equal(limited.evidence.accountingReconciled,true);
// An observation failure leaves real native work intact, but cannot certify a full report.
// This script already used the cached adapter. Load an isolated normal module graph in
// a child process so the actual adapter seam is installed before createWorld.
const isolated=spawnSync(process.execPath,['-e',`
 const assert=require('node:assert/strict');
 const helper=require('./tools/reward-world-player-demand'),create=helper.createAdapter;
 helper.createAdapter=options=>{const adapter=create(options);adapter.observeFallback=()=>{throw Error('metadata-fault');};return adapter;};
 const runner=require('./tools/analyze-reward-world');
 const result=runner.runScenario(${JSON.stringify(scenario)});
 assert(result.supply.completedHunts>0);
 assert.equal(result.conservation.cash.difference,0);assert.equal(result.conservation.items.difference,0);
 assert.equal(result.playerDemand.fallback.observationComplete,false);
 assert.equal(result.evidence.eventsComplete,false);
 assert(result.evidence.reasons.includes('player-demand-fallback-observation-incomplete'));
`],{cwd:path.resolve(__dirname,'..'),encoding:'utf8',maxBuffer:4*1024*1024});
assert.equal(isolated.status,0,isolated.stderr);
console.log('PASS fallback report: explicit coherent plans, real self-supply hunt and unchanged physics with truncated diagnostics');
