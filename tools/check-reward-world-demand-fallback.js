'use strict';
const assert=require('node:assert/strict');
const helper=require('./reward-world-player-demand');
const create=helper.createAdapter;let activeAdapter;
helper.createAdapter=options=>{activeAdapter=create(options);helper.createAdapter=create;return activeAdapter;};
const core=require('./reward-world-model');
const market=require('../src/server/faction-market');
const nativeOrders=require('./reward-world-player-orders');
const HOUR=core.HOUR,PATIENCE=300000;
const wire=w=>JSON.parse(JSON.stringify(core.snapshot(w))),a=(w,id='hunter')=>w.agents.get(id);
function fixture({wallet=1000,inputs=true,makerAmmo=null,extra={},hunterItems=[],condition=100,ammo=0,medkit=1,repairKit=1}={}) {
  const rows=[{id:'pistol',qty:1,condition},...(ammo?[{id:'ammo9',qty:ammo}]:[]),...(medkit?[{id:'medkit',qty:medkit}]:[]),
    ...(repairKit?[{id:'repairKit',qty:repairKit}]:[]),...(inputs?[{id:'ore',qty:5},{id:'wood',qty:5}]:[]),...hunterItems];
  return core.createWorld({sourceMode:'authored',strategyMode:'maintained',budgetMode:'native',clockMode:'native',referenceMode:'authored',
    progressionMode:'native',intentMode:'persistent',seedProfile:'none',resourceLocationIds:['settlement'],seed:17,
    demandMode:'funded',demandBidDurationMs:24*HOUR,demandPollMs:60000,demandFallbackMode:'self-supply',demandPatienceMs:PATIENCE,
    agents:[{id:'hunter',tier:1,role:'hunter',wallet,species:'dustling',mode:'pve',inventory:rows},
      ...(makerAmmo===null?[]:[{id:'maker',tier:1,role:'producer',wallet:1000,inventory:[{id:'ammo9',qty:makerAmmo}]}])],...extra});
}
const ownNeeds=w=>w.activities.playerOrders.owners.hunter?.needs||{},entry=(w,id='ammo9')=>w.activities.playerDemand.owners.hunter?.[id];
function until(w,predicate,limit=400,options={activeIds:['hunter']}) {
  for(let n=0;n<limit&&!predicate(w);n++)core.step(w,{...options,maxEvents:1});
  assert(predicate(w),'Bounded actual scheduler did not reach expected state');return w;
}
function exact(w) {const c=core.conservation(w);assert.equal(c.cash.difference,0);assert.equal(c.items.difference,0);assert.equal(c.runtimeInstances.duplicates,0);}
function post(w) {core.step(w,{activeIds:['hunter'],maxEvents:1});assert.equal(w.activities.playerOrders.metrics.bids,1);return ownNeeds(w).ammo9;}
function fill(w,n) {
  const native=nativeOrders.createAdapter({api:core}),parent=native.producerBids(w,'maker','ammo9')[0];assert(parent);
  const sequence=(w.activities.playerOrders.owners.maker?.head.sequence||0)+1;
  const result=native.fulfillBid(w,'maker',parent,n,{sequence,requestId:`fixture_fill_${sequence}`});assert(result.ok,result.reason);return result;
}
function run() {
 let cases=0;
 // Absent/default mode and explicit wait-only remain the prior native actor model.
 {
  const options={sourceMode:'authored',strategyMode:'maintained',budgetMode:'native',clockMode:'native',progressionMode:'native',intentMode:'persistent',
    seedProfile:'none',resourceLocationIds:['settlement'],demandMode:'funded',demandBidDurationMs:24*HOUR,demandPollMs:60000,
    agents:[{id:'hunter',role:'hunter',wallet:1000,inventory:[{id:'pistol',qty:1},{id:'medkit',qty:1},{id:'repairKit',qty:1}]}]};
  const current=core.createWorld(options);core.step(current,{maxEvents:3});
  assert(!Object.hasOwn(current.options,'demandFallbackMode'));assert(!current.activities.playerDemand.selfSupply);
  const wait=core.createWorld({...options,demandFallbackMode:'wait-only',demandPatienceMs:PATIENCE});core.step(wait,{maxEvents:3});
  const expected=wire(wait);delete expected.options.demandFallbackMode;delete expected.options.demandPatienceMs;assert.deepEqual(expected,wire(current));
  assert.deepEqual(wire(core.restore(wire(wait))),wire(wait));
  for(const extra of [{demandPatienceMs:0},{demandPatienceMs:HOUR+1},{demandPatienceMs:undefined},{demandFallbackMode:'bad'},
    {demandFallbackMode:undefined},{demandMode:'legacy'}])assert.throws(()=>fixture({extra}));cases++;
 }
 // Solo waits actual five calendar minutes, cancels/refunds, pays craft, then hunts.
 {
  let w=fixture();const need=post(w),created=need.createdAt,initialDebited=need.actualDebited;
  until(w,world=>!!world.pendingActions.hunter);
  assert.equal(w.now,created+PATIENCE);assert.equal(entry(w).fallback.enteredAt,w.now);
  assert.equal(w.pendingActions.hunter.kind,'craft');assert.equal(w.auction.orders[need.orderId],undefined);
  assert.equal(w.activities.playerOrders.metrics.bids,1);assert.equal(ownNeeds(w).ammo9.actualDebited,initialDebited);
  assert.equal(a(w).inventory.get('ammo9')||0,0);assert.equal(a(w).workedMs,w.pendingActions.hunter.milliseconds);
  const repeated=wire(w);assert(core.prepareHunt(w,'hunter').pending);assert.deepEqual(wire(w),repeated,'Pending revisit neither reposts nor starts another child');
  const pending=wire(w);w=core.restore(pending);assert.deepEqual(wire(w),pending);
  for(const mutate of [saved=>saved.activities.playerDemand.owners.hunter.ammo9.fallback.extra={},
    saved=>saved.activities.playerDemand.owners.hunter.ammo9.fallback.enteredAt=created,
    saved=>saved.activities.playerDemand.selfSupply.metrics.completed=100]) {
    const bad=structuredClone(pending);mutate(bad);const unchanged=structuredClone(bad);assert.throws(()=>core.restore(bad));assert.deepEqual(bad,unchanged);
  }
  until(w,world=>a(world).huntHead===1);assert.equal(w.activities.playerDemand.selfSupply.metrics.entered,1);
  assert.equal(w.activities.playerOrders.metrics.bids,1);assert.equal(w.activities.playerDemand.selfSupply.metrics.completed,1);
  assert(w.events.some(e=>e.kind==='craft'&&e.agentId==='hunter'));assert(w.events.some(e=>e.kind==='hunt'&&e.consumedSupplies.some(r=>r.id==='ammo9'&&r.qty>0)));
  assert.equal(core.playerDemandSummary(w).fallback.activeWaitMs,null);exact(w);cases++;
 }
 // Partial native fill is claimed once; only remaining collateral is cancelled.
 {
  const w=fixture({makerAmmo:1});const need=post(w),p=fill(w,1),nativeRemaining=w.auction.orders[need.orderId].escrow;
  until(w,world=>!!world.pendingActions.hunter);
  assert.equal(a(w).inventory.get('ammo9'),1);assert.equal(w.activities.playerOrders.metrics.refundToShelf,nativeRemaining);
  assert.equal(w.auction.metrics.issued,0);assert.equal(w.activities.playerDemand.selfSupply.metrics.cancelled,1);
  assert.equal(a(w,'maker').inventory.get('ammo9')||0,0);assert.equal(a(w,'maker').wallet,1000+p.proceeds);
  const output=core.runtime.outputQty(core.recipes.get('ammo9'),a(w).profile),shots=need.targetQty;
  until(w,world=>a(world).huntHead===1);assert.equal(a(w).inventory.get('ammo9'),1+output-shots);
  assert.equal(w.activities.playerOrders.metrics.filledQty,1);exact(w);cases++;
 }
 // Initial insufficient bid cash is an explicit immediate native fallback, no loan.
 {
  const w=fixture({wallet:10});core.step(w,{maxEvents:1});assert.equal(w.now,core.START);
  assert.equal(w.activities.playerOrders.metrics.bids,0);assert.equal(entry(w).fallback.reason,'unfunded-initial-bid');assert(w.pendingActions.hunter);
  until(w,world=>a(world).huntHead===1);assert(w.events.some(e=>e.kind==='craft'));assert.equal(w.cash.externalIssued,0);exact(w);
  const broke=fixture({wallet:0});core.step(broke,{maxEvents:1});
  assert(entry(broke).fallback);assert.equal(broke.activities.playerOrders.metrics.bids,0);assert.equal(a(broke).wallet,0);
  assert.equal(a(broke).inventory.get('ammo9')||0,0);assert(!broke.pendingActions.hunter);assert.equal(a(broke).inventory.get('wood'),5);exact(broke);cases++;
 }
 // Settled-before-deadline goods win; late fill after cancellation cannot mutate.
 {
  const delivered=fixture({makerAmmo:4});post(delivered);fill(delivered,4);until(delivered,w=>a(w).huntHead===1);
  assert.equal(delivered.activities.playerDemand.selfSupply.metrics.entered,0);assert.equal(delivered.events.filter(e=>e.kind==='craft').length,0);exact(delivered);
  const late=fixture({makerAmmo:4}),need=post(late),native=nativeOrders.createAdapter({api:core}),stale=native.producerBids(late,'maker','ammo9')[0];
  until(late,w=>!!entry(w).fallback);const before=wire(late),seq=(late.activities.playerOrders.owners.maker?.head.sequence||0)+1;
  const result=native.fulfillBid(late,'maker',stale,4,{sequence:seq,requestId:'late_fill'});assert.equal(result.ok,false);assert.deepEqual(wire(late),before);
  assert.equal(a(late,'maker').inventory.get('ammo9'),4);assert.equal(need.orderId,stale.id);exact(late);
  const cancelled=fixture();post(cancelled);const own=nativeOrders.createAdapter({api:core});
  const sequence=(cancelled.activities.playerOrders.owners.hunter.head.sequence||0)+1;
  assert(own.cancelBid(cancelled,'hunter','ammo9',{sequence,requestId:'external_early_cancel'}).ok);
  const stillWaiting=core.prepareHunt(cancelled,'hunter');assert(stillWaiting.retryAt);assert(!entry(cancelled).fallback);
  until(cancelled,w=>!!entry(w).fallback);assert.equal(cancelled.activities.playerOrders.metrics.bids,1);
  assert.equal(cancelled.activities.playerOrders.metrics.cancelled,1);assert.equal(cancelled.activities.playerDemand.selfSupply.metrics.cancelled,0);exact(cancelled);cases++;
 }
 // Current requirement0 cancels a now-unneeded kit order after actual native repair.
 {
  const w=fixture({condition:1,ammo:100,repairKit:0});a(w).timeRemainingMs=HOUR;
  assert(core.prepareHunt(w,'hunter').retryAt);const need=ownNeeds(w).repairKit;assert(need&&w.auction.orders[need.orderId]);
  const repaired=core.repair(w,'hunter','pistol');assert(repaired.ok,repaired.reason);assert(core.prepareHunt(w,'hunter').ok);
  assert.equal(w.auction.orders[need.orderId],undefined);assert.equal(entry(w,'repairKit').currentRequired,0);
  assert.equal(ownNeeds(w).repairKit.targetQty,need.targetQty);assert.equal(w.activities.playerDemand.selfSupply.metrics.entered,0);exact(w);cases++;
 }
 // Calendar expiry/offline does not synthesize actor work or reset the episode.
 {
  const lower=fixture({ammo:5,hunterItems:[{id:'smgT1',qty:1}]});a(lower).timeRemainingMs=HOUR;a(lower).weaponId='smgT1';
  assert(core.prepareHunt(lower,'hunter').retryAt);const need=ownNeeds(lower).ammo9;assert(need.targetQty>5);
  a(lower).weaponId='pistol';assert(core.prepareHunt(lower,'hunter').ok);assert.equal(lower.auction.orders[need.orderId],undefined);
  assert.equal(entry(lower).currentRequired,4);assert.equal(ownNeeds(lower).ammo9.targetQty,need.targetQty);exact(lower);
  const switched=fixture({hunterItems:[{id:'rifleT1',qty:1},{id:'ammo556',qty:3}]});a(switched).timeRemainingMs=HOUR;
  assert(core.prepareHunt(switched,'hunter').retryAt);const old=ownNeeds(switched).ammo9;
  a(switched).weaponId='rifleT1';assert(core.prepareHunt(switched,'hunter').ok);assert.equal(switched.auction.orders[old.orderId],undefined);
  assert.equal(entry(switched).currentRequired,0);assert.equal(switched.activities.playerOrders.metrics.bids,1);exact(switched);cases++;
 }
 // Calendar expiry/offline does not synthesize actor work or reset the episode.
 {
  let w=fixture();const need=post(w);w.phaseState.queue=w.phaseState.queue.filter(j=>j.economyClock);core.step(w);
  for(let n=1;n<25;n++)core.step(w,{activeIds:[]});assert.equal(w.hour,25);assert(!entry(w).fallback);assert.equal(a(w).workedMs,0);
  assert.equal(w.auction.orders[need.orderId],undefined);const saved=wire(w);w=core.restore(saved);assert.deepEqual(wire(w),saved);
  core.step(w,{activeIds:['hunter'],maxEvents:1});assert.equal(entry(w).fallback.enteredAt,core.START+25*HOUR);
  assert.equal(w.activities.playerOrders.metrics.bids,1);assert(w.pendingActions.hunter);exact(w);cases++;
 }
 // Cancel→claim failure rolls back exactly; diagnostic failure never undoes child.
 {
  const w=fixture();post(w);until(w,world=>world.now===core.START+PATIENCE&&!entry(world).fallback);
  const before=wire(w),adapter=activeAdapter,commit=market.commitShelfClaim;
  market.commitShelfClaim=()=>{throw Error('claim-publication-fault');};
  try {const r=adapter.shortage(w,'hunter','ammo9',ownNeeds(w).ammo9.targetQty);assert.equal(r.ok,false);assert.equal(r.reason,'transaction-aborted');}
  finally {market.commitShelfClaim=commit;}
  assert.deepEqual(wire(w),before);assert(w.auction.orders[ownNeeds(w).ammo9.orderId]);
  const observe=adapter.observeFallback;adapter.observeFallback=()=>{throw Error('diagnostic-only-fault');};
  try {core.step(w,{maxEvents:1});assert(w.pendingActions.hunter);assert(w.phaseState.queue.some(j=>j.complete&&j.agentId==='hunter'));assert.equal(w.activities.playerDemand.selfSupply.observationComplete,false);}
  finally {adapter.observeFallback=observe;}
  const accepted=wire(w);assert.deepEqual(wire(core.restore(accepted)),accepted);exact(w);cases++;
 }
 // Diagnostic retention has no financial, physical or pending-action influence.
 {
  const full=fixture(),limited=fixture({extra:{maxEventsPerHour:1}});
  for(const w of [full,limited])until(w,world=>a(world).huntHead===1);
  const physics=w=>({agents:wire(w).agents,book:wire(w).book,auction:wire(w).auction,budget:wire(w).budget,activities:wire(w).activities,
    pending:wire(w).pendingActions,cash:w.cash,clock:w.clock,queue:w.phaseState.queue,sequence:w.sequence});
  assert.deepEqual(physics(full),physics(limited));assert(limited.eventsDropped>0);exact(limited);cases++;
 }
 console.log(`PASS bounded demand fallback candidate ${cases} behavioral groups`);return {cases};
}
if(require.main===module)run();
module.exports={core,fixture,until,run};
