'use strict';
const assert=require('node:assert/strict');
const helper=require('./reward-world-player-demand');
const create=helper.createAdapter;let adapter,transactionCalls=0;
helper.createAdapter=options=>{
  const api={...options.api,transaction:(...args)=>{transactionCalls++;return options.api.transaction(...args);}};
  adapter=create({...options,api});helper.createAdapter=create;return adapter;
};
const core=require('./reward-world-model');
const nativeOrders=require('./reward-world-player-orders');
const market=require('../src/server/faction-market');
const wire=w=>JSON.parse(JSON.stringify(core.snapshot(w))),a=(w,id='hunter')=>w.agents.get(id);
function fixture(wallet=1000) {
  const w=core.createWorld({sourceMode:'authored',strategyMode:'maintained',budgetMode:'native',clockMode:'native',referenceMode:'authored',
    progressionMode:'native',intentMode:'persistent',seedProfile:'none',resourceLocationIds:[],demandMode:'funded',demandBidDurationMs:86400000,
    demandPollMs:60000,demandFallbackMode:'self-supply',demandPatienceMs:300000,
    agents:[{id:'hunter',role:'hunter',tier:1,premium:false,wallet,species:'dustling',mode:'pve',inventory:[{id:'pistol',qty:1},
      {id:'medkit',qty:1},{id:'repairKit',qty:1},{id:'ore',qty:5},{id:'wood',qty:5}]},
      {id:'maker',role:'producer',tier:1,premium:false,wallet:1000,inventory:[{id:'ammo9',qty:4}]}]});
  assert.equal(w.resources.length,0);a(w).timeRemainingMs=core.HOUR;return w;
}
function fulfilled(target=4) {
  const w=fixture();assert(adapter.shortage(w,'hunter','ammo9',target).retryAt);
  const native=nativeOrders.createAdapter({api:core}),parent=native.producerBids(w,'maker','ammo9')[0];assert(parent);
  assert(native.fulfillBid(w,'maker',parent,4,{sequence:1,requestId:'covered_fixture_fill'}).ok);
  assert(core.claim(w,'hunter').ok);return w;
}
function phase(w) {core.step(w,{activeIds:[],maxEvents:0});return w;}
function refs(w) {return {actor:a(w),phase:w.phaseState};}
function checkRefs(w,prior) {assert.equal(a(w),prior.actor);assert.equal(w.phaseState,prior.phase);}
function conserved(w) {const c=core.conservation(w);assert.equal(c.cash.difference,0);assert.equal(c.items.difference,0);assert.equal(c.runtimeInstances.duplicates,0);return c;}
function run() {
  let groups=0;
  // The branch is a real no-op even while a native hunt completion is pending.
  {
    let w=fulfilled();core.step(w,{activeIds:['hunter'],maxEvents:1});assert.equal(w.pendingActions.hunter.kind,'hunt');
    const before=wire(w),prior=refs(w),cash=conserved(w);transactionCalls=0;
    assert.deepEqual(adapter.covered(w,'hunter','ammo9',4),{ok:true});assert.equal(transactionCalls,0,'Covered no-op must not construct a world draft');
    assert.deepEqual(wire(w),before);checkRefs(w,prior);assert.deepEqual(conserved(w),cash);
    w=core.restore(before);assert.deepEqual(wire(w),before);const restoredRefs=refs(w);transactionCalls=0;
    assert(adapter.covered(w,'hunter','ammo9',4).ok);assert.equal(transactionCalls,0);assert.deepEqual(wire(w),before);checkRefs(w,restoredRefs);groups++;
  }
  // A changed requirement and an unfinished fallback must still publish writes.
  {
    const changed=phase(fulfilled()),before=wire(changed),prior=refs(changed);transactionCalls=0;
    assert(adapter.covered(changed,'hunter','ammo9',0).ok);assert(transactionCalls>0);
    before.activities.playerDemand.owners.hunter.ammo9.currentRequired=0;
    assert.deepEqual(wire(changed),before);checkRefs(changed,prior);conserved(changed);
    const unfinished=fixture(10);assert(adapter.shortage(unfinished,'hunter','ammo9',4).selfSupply);
    assert(core.transferItems(unfinished,'maker','hunter',[{id:'ammo9',qty:4}]).ok);phase(unfinished);
    const entry=()=>unfinished.activities.playerDemand.owners.hunter.ammo9;assert.equal(entry().fallback.completed,false);
    const cash=conserved(unfinished),inventory=[...a(unfinished).inventory],rng=unfinished.randomState,completed=unfinished.activities.playerDemand.selfSupply.metrics.completed;
    const phaseRefs=refs(unfinished),eventCount=unfinished.events.length;transactionCalls=0;
    assert(adapter.covered(unfinished,'hunter','ammo9',4).ok);assert(transactionCalls>0);assert.equal(entry().fallback.completed,true);
    assert.equal(unfinished.activities.playerDemand.selfSupply.metrics.completed,completed+1);
    assert.equal(unfinished.events.length,eventCount+1);assert.equal(unfinished.events.at(-1).action,'completed');
    assert.equal(unfinished.events.at(-1).kind,'player-demand-fallback');assert.deepEqual([...a(unfinished).inventory],inventory);
    assert.equal(unfinished.randomState,rng);assert.deepEqual(conserved(unfinished),cash);checkRefs(unfinished,phaseRefs);groups++;
  }
  // A surviving native bid still cancels only its remaining collateral and claims it.
  {
    const w=phase(fulfilled(6)),need=w.activities.playerOrders.owners.hunter.needs.ammo9,order=w.auction.orders[need.orderId];assert(order);
    const collateral=order.escrow,wallet=a(w).wallet,gross=need.actualDebited,prior=refs(w),cash=conserved(w),inventory=[...a(w).inventory],flow=structuredClone(w.book.itemFlows);
    const cancelled=w.activities.playerOrders.metrics.cancelled,covered=w.activities.playerDemand.metrics.cancelledCovered;
    transactionCalls=0;assert(adapter.covered(w,'hunter','ammo9',4).ok);assert(transactionCalls>0);
    assert.equal(w.auction.orders[need.orderId],undefined);assert.equal(a(w).wallet,wallet+collateral);
    assert.equal(w.activities.playerOrders.owners.hunter.needs.ammo9.actualDebited,gross);
    assert.equal(w.activities.playerOrders.metrics.cancelled,cancelled+1);assert.equal(w.activities.playerDemand.metrics.cancelledCovered,covered+1);
    assert.equal(market.shelfFor(w.auction,'hunter').silver,0);assert.deepEqual([...a(w).inventory],inventory);assert.deepEqual(w.book.itemFlows,flow);
    assert.deepEqual(conserved(w),cash);checkRefs(w,prior);assert(w.events.some(e=>e.kind==='player-demand-fallback'&&e.action==='cancelled'&&e.refundToShelf===collateral));
    assert.deepEqual(wire(core.restore(wire(w))),wire(w));groups++;
  }
  console.log(`Demand covered fastpath OK: ${groups} focused groups; zero COW only for accepted no-op, native writes/cancel/refund preserved.`);
  return {groups};
}
if(require.main===module)run();
module.exports={run};
