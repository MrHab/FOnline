'use strict';
const assert=require('node:assert/strict');
const path=require('node:path');
const loader=process.argv.find(arg=>arg.startsWith('--loader='))?.slice('--loader='.length);
const {core,baseline,helper}=loader?require(path.resolve(loader)):
  {core:require('./reward-world-model'),baseline:require('./reward-world-model'),helper:require('./reward-world-player-demand')};
const market=require('../src/server/faction-market');
const intents=require('./reward-world-intents');
const nativeOrders=require('./reward-world-player-orders');
const wire=(w,c=core)=>JSON.parse(JSON.stringify(c.snapshot(w)));
const a=(w,id='hunter')=>w.agents.get(id);
function fixture({sku='ammo9',ammo,condition=100,wallet=1000,makerWallet=1000,makerInputs=true,extra={}}={}) {
  const ammoQty=ammo??(sku==='ammo9'?0:100);
  const hunter=[{id:'pistol',qty:1,condition},...(ammoQty?[{id:'ammo9',qty:ammoQty}]:[]),
    ...(sku==='medkit'?[]:[{id:'medkit',qty:1}]),...(sku==='repairKit'?[]:[{id:'repairKit',qty:1}])];
  const inputs=makerInputs?[{id:'ore',qty:20},{id:'wood',qty:20},{id:'medicine',qty:20},{id:'chemicals',qty:20}]:[];
  return core.createWorld({sourceMode:'authored',strategyMode:'maintained',budgetMode:'native',clockMode:'native',referenceMode:'authored',
    progressionMode:'native',intentMode:'persistent',seedProfile:'none',resourceLocationIds:['settlement'],seed:17,
    demandMode:'funded',demandBidDurationMs:24*core.HOUR,demandPollMs:60000,
    agents:[{id:'hunter',tier:1,role:'hunter',wallet,species:'dustling',mode:'pve',inventory:hunter},
      {id:'maker',tier:1,role:'producer',wallet:makerWallet,inventory:inputs}],...extra});
}
function runToFirstDelivery(w) {
  for(let n=0;n<300;n++) {
    core.step(w,{maxEvents:1});
    if(w.events.some(e=>e.kind==='trade'&&e.intentId&&e.bidId)) return w;
    if(w.hour>=1) throw Error(`No funded delivery: ${JSON.stringify(core.playerDemandSummary(w))}`);
  }
  throw Error('No funded delivery in bounded scheduler events');
}
function exact(w) { const c=core.conservation(w); assert.equal(c.cash.difference,0);assert.equal(c.items.difference,0);assert.equal(c.runtimeInstances.duplicates,0); }
function finishClock(w) { if(w.phaseState) { w.phaseState.queue=w.phaseState.queue.filter(j=>j.economyClock); assert(!Object.keys(w.pendingActions).length); core.step(w); } }
function run() {
 let cases=0;
 // Default legacy creates no new fields; explicitly legacy is economically equal.
 {
  const opts={sourceMode:'legacy-v3',seedProfile:'none',nodesPerFamilyTier:0,population:1,profile:'young'};
  const c=core.createWorld(opts);
  if(core!==baseline) assert.deepEqual(wire(c),wire(baseline.createWorld(opts),baseline));
  const explicit=wire(core.createWorld({...opts,demandMode:'legacy'}));delete explicit.options.demandMode;
  assert.deepEqual(explicit,wire(c),'Explicit legacy retains the same state and optional default snapshot shape');
  assert(!Object.hasOwn(c.options,'demandMode')); assert(!c.activities.playerOrders); assert(!c.activities.playerDemand);
  const savedLegacy=wire(c);assert.deepEqual(wire(core.restore(savedLegacy)),savedLegacy,'Legacy JSON restore is pure and creates no demand/audit fields');
  for(const change of [{demandPollMs:0},{demandPollMs:core.HOUR+1},{demandBidDurationMs:1000},{intentMode:'legacy'},{budgetMode:'authored'}])
   assert.throws(()=>fixture({extra:change})); cases++;
 }
 // Actual pending craft, partial snapshot/JSON restart, native fill and real hunt.
 for(const sku of ['ammo9','medkit','repairKit']) {
  let w=fixture({sku,condition:sku==='repairKit'?1:100});
  core.step(w,{maxEvents:2});
  assert(w.pendingActions.maker,`Actual ${sku} craft must be pending`);
  assert.equal(a(w,'maker').inventory.get(sku)||0,0); assert.equal(a(w).inventory.get(sku)||0,0);
  const posted=w.activities.playerOrders.metrics.bids; assert.equal(posted,1);
  const before=wire(w); w=core.restore(before); assert.deepEqual(wire(w),before);
  runToFirstDelivery(w);
  const trade=w.events.find(e=>e.kind==='trade'&&e.intentId),start=w.events.find(e=>e.kind==='production-intent'&&e.action==='started');
  assert.equal(start.bidKind,'auction-buy'); assert.equal(trade.bidId,start.bidId); assert.equal(trade.intentId,start.intentId);
  assert.equal(trade.proceeds,trade.qty*trade.unitPrice-trade.tax); assert.equal(trade.fee,0);
  assert.equal(w.events.filter(e=>e.kind==='trade'&&e.intentId).length,1);
  assert.equal(a(w).inventory.get(sku)||0,0,'Delivery remains native buyer shelf');
  assert(market.shelfFor(w.auction,'hunter').items.some(r=>r.itemId===sku));
  assert(a(w,'maker').productionIntents.lastClosed?.status==='completed');
  const craft=w.events.find(e=>e.kind==='craft'&&e.itemId===sku); assert(craft,'Actual native recipe completion'); assert.equal(craft.intentId,trade.intentId);
  assert.equal(a(w,'maker').inventory.get(sku)||0,craft.qty-trade.qty,'Full paid batch leaves actual surplus');
  for(let n=0;n<30&&!a(w).huntHead;n++) core.step(w,{maxEvents:1});
  assert(a(w).huntHead>0,'Real received supplies unlock actual hunt');
  assert(w.events.some(e=>e.kind==='player-demand'&&e.action==='claim'&&e.items.some(r=>r.id===sku&&r.bidId===trade.bidId)));
  const hunt=w.events.find(e=>e.kind==='hunt'&&e.eventId); assert(hunt);
  assert(hunt.consumedSupplies.some(row=>row.id===sku&&row.qty>0)); assert(hunt.consumedSupplies.length<=3); exact(w); cases++;
 }
 // Expiry is terminal for this episode, native refund only and no repost fee.
 {
  const w=fixture({ammo:1});runToFirstDelivery(w);
  const need=w.activities.playerOrders.owners.hunter.needs.ammo9,trade=w.events.find(e=>e.kind==='trade'&&e.intentId);
  const shots=core.runtime.route('dustling',1,'pve','pistol').shotsPerKill;
  assert.equal(need.targetQty,shots);assert.equal(trade.qty,shots-1,'Fund only actual uncovered quantity against full absolute target');
  assert.equal(a(w).inventory.get('ammo9'),1);assert.equal(market.shelfFor(w.auction,'hunter').items[0].qty,shots-1);
  for(let n=0;n<30&&!a(w).huntHead;n++)core.step(w,{maxEvents:1});
  const hunt=w.events.find(e=>e.kind==='hunt');assert.equal(hunt.consumedSupplies.find(r=>r.id==='ammo9').qty,shots);exact(w);cases++;
 }
 // Expiry is terminal for this episode, native refund only and no repost fee.
 {
  const w=fixture(),adapter=helper.createAdapter({api:core}); a(w).timeRemainingMs=core.HOUR;
  const first=core.prepareHunt(w,'hunter'); assert(first.retryAt); const old=wire(w),bidCount=w.activities.playerOrders.metrics.bids;
  for(let n=0;n<5;n++) { const r=core.prepareHunt(w,'hunter');assert(r.retryAt); }
  assert.equal(w.activities.playerOrders.metrics.bids,bidCount); assert.equal(w.auction.metrics.burned,old.auction.metrics.burned);
  for(let n=0;n<24;n++) core.step(w,{activeIds:[]});
  assert.equal(Object.keys(w.auction.orders).length,0); assert(market.shelfFor(w.auction,'hunter').silver>0);
  assert.equal(w.activities.playerOrders.metrics.expired,1);
  assert.equal(w.activities.playerOrders.metrics.refundToShelf,market.shelfFor(w.auction,'hunter').silver);
  const r=core.prepareHunt(w,'hunter');assert.equal(r.reason,'expired-no-auto-renewal');
  assert.equal(w.activities.playerOrders.metrics.bids,bidCount);assert.equal(adapter.summary(w).needs.expired,1);
  const saved=wire(w);assert.deepEqual(wire(core.restore(saved)),saved);exact(w);cases++;
 }
 // A purchase from another actor closes need and cancels remaining collateral.
 {
  const w=fixture(),n=nativeOrders.createAdapter({api:core});a(w).timeRemainingMs=core.HOUR;
  assert(core.prepareHunt(w,'hunter').retryAt);
  const need=w.activities.playerOrders.owners.hunter.needs.ammo9,qty=need.targetQty;
  // Maker must actually craft; no post-create material or cash injection.
  a(w,'maker').timeRemainingMs=core.HOUR;assert(core.craft(w,'maker','ammo9',{batches:Math.ceil(qty/core.runtime.outputQty(core.recipes.get('ammo9'),a(w,'maker').profile))}).ok);
  const result=core.list(w,'maker','ammo9',qty,need.unitPrice+1);assert(result.ok);
  assert(core.prepareHunt(w,'hunter').ok);assert(!w.auction.orders[need.orderId]);
  assert.equal(core.playerDemandSummary(w).metrics.cancelledCovered,1);assert.equal(a(w).inventory.get('ammo9'),qty);
  assert.equal(market.shelfFor(w.auction,'hunter').silver,0);exact(w);cases++;
 }
 // Late intent evidence fault aborts actual fill, escrow, inventory and sidecars.
 {
  const w=fixture();core.step(w,{maxEvents:2});core.step(w,{maxEvents:1});
  assert(!w.pendingActions.maker); const before=wire(w),refs={book:w.book,auction:w.auction,actor:a(w,'maker')};
  const original=intents.observe;intents.observe=function(state,input){if(input.kind==='delivery') throw Error('late-delivery-fault');return original(state,input);};
  try {const result=core.actProducer(w,'maker');assert.equal(result.ok,false);assert.equal(result.reason,'transaction-aborted');}
  finally{intents.observe=original;}
  // refresh only revalidates existing parent at the same accepted time.
  assert.deepEqual(wire(w),before);assert.equal(w.book,refs.book);assert.equal(w.auction,refs.auction);assert.equal(a(w,'maker'),refs.actor);
  const retry=core.actProducer(w,'maker');assert(retry.ok,retry.reason);assert.equal(w.events.filter(e=>e.intentId&&e.kind==='trade').length,1);exact(w);cases++;
 }
 // Diagnostics retention never changes accepted escrow, delivery, goal or clock.
 {
  const full=fixture(),limited=fixture({extra:{maxEventsPerHour:1}});
  for(const w of [full,limited]) {
   for(let n=0;n<30&&!w.activities.playerOrders.metrics.fills;n++) core.step(w,{maxEvents:1});
   assert.equal(w.activities.playerOrders.metrics.fills,1);assert.equal(a(w,'maker').productionIntents.metrics.completed,1);
   exact(w);
  }
  const physical=w=>({agents:wire(w).agents,book:wire(w).book,auction:wire(w).auction,cash:wire(w).cash,budget:wire(w).budget,
    activities:wire(w).activities,pending:wire(w).pendingActions,queue:w.phaseState.queue,clock:wire(w).clock,sequence:w.sequence});
  assert.deepEqual(physical(limited),physical(full));assert(limited.eventsDropped>0);assert.equal(limited.events.some(e=>e.kind==='trade'),false);
  for(const w of [full,limited]) { for(let n=0;n<20&&!a(w).huntHead;n++) core.step(w,{maxEvents:1});assert.equal(a(w).huntHead,1); }
  assert.deepEqual(physical(limited),physical(full));exact(limited);cases++;
 }
 // Full native gear claims remain available in funded mode, with exact identity.
 {
  const record={id:'ui_returned',itemRuntimeId:'ui_returned',baseId:'pistol',condition:100,loaded:2,weaponMods:{barrel:'mod_barrel_light'}};
  const w=fixture({extra:{agents:[{id:'hunter',role:'hunter',tier:1,wallet:1000,inventory:[{id:'pistol',qty:1,records:[record]}]},
    {id:'maker',role:'producer',tier:1,wallet:1000,inventory:[]}]}});
  const before=structuredClone(a(w).conditions.get('pistol')[0]),listed=core.list(w,'hunter','pistol',1,100);assert(listed.ok);
  const sell=Object.values(w.auction.orders).find(r=>r.side==='sell');assert(sell);
  assert(market.cancelOrder(w.auction,sell.id,'hunter',w.now).ok);assert.equal(a(w).inventory.get('pistol')||0,0);
  const issued=core.conservation(w).cash.issued,claimed=core.claim(w,'hunter');assert(claimed.ok,claimed.reason);
  assert.deepEqual(a(w).conditions.get('pistol')[0],before);assert.equal(a(w).inventory.get('pistol'),1);
  assert.equal(market.shelfFor(w.auction,'hunter').items.length,0);assert.equal(core.conservation(w).cash.issued,issued);
  assert.equal(w.events.filter(e=>e.kind==='player-demand'&&e.action==='claim').flatMap(e=>e.items).length,0,
    'Unrelated returned equipment is never a demand delivery');exact(w);cases++;
 }
 // Per-SKU sequence is independent of skipped hunt heads and hourly med usage.
 {
  let w=fixture({sku:'medkit',extra:{killsPerHour:4}});core.step(w);assert(a(w).huntHead>=2);
  const first=w.activities.playerOrders.owners.hunter.needs.medkit;assert.equal(first.consumerSequence,1);
  const previousHead=a(w).huntHead,old=wire(w);w=core.restore(old);assert.deepEqual(wire(w),old);
  for(let n=0;n<100;n++) {
    core.step(w,{maxEvents:1});
    if(w.activities.playerOrders.owners.hunter.needs.medkit?.consumerId!==first.consumerId) break;
  }
  const med=w.activities.playerOrders.owners.hunter.needs.medkit;assert(med,'Next hour actual medkit shortage must post');
  assert.equal(med.consumerSequence,2);assert.equal(med.consumerId,`next_hunt_${previousHead+1}`);assert(previousHead>1);
  // Complete the pending second-hour chain through actual hunt, not only quote.
  for(let n=0;n<100&&a(w).huntHead===previousHead;n++) core.step(w,{maxEvents:1});
  assert(a(w).huntHead>previousHead);exact(w);cases++;
 }
 // No wallet credit, producer fee bypass, free work, or unearned tier access.
 {
  const poor=fixture({wallet:0});a(poor).timeRemainingMs=core.HOUR;
  const unchanged=wire(poor);for(const owner of ['missing',null,undefined])assert.equal(core.claim(poor,owner).reason,'unknown-agent');assert.deepEqual(wire(poor),unchanged);
  const noBid=core.prepareHunt(poor,'hunter');assert.equal(noBid.reason,'insufficient-personal-cash');
  assert.equal(Object.keys(poor.auction.orders).length,0);assert.equal(poor.auction.metrics.burned,0);assert.equal(a(poor).wallet,0);exact(poor);
  const maker=fixture({makerWallet:0});core.step(maker,{maxEvents:2});
  assert.equal(maker.activities.playerOrders.metrics.bids,1);assert.equal(a(maker,'maker').inventory.get('ammo9')||0,0);
  assert(!maker.pendingActions.maker);assert.equal(a(maker,'maker').wallet,0);assert.equal(a(maker,'maker').productionIntents.active.spent,0);exact(maker);
  const time=fixture();a(time).timeRemainingMs=core.HOUR;assert(core.prepareHunt(time,'hunter').retryAt);
  a(time,'maker').timeRemainingMs=0;const result=core.actProducer(time,'maker');assert.equal(result.reason,'insufficient-personal-time');
  assert.equal(a(time,'maker').inventory.get('ammo9')||0,0);assert.equal(a(time,'maker').wallet,1000);
  const gated=core.craft(time,'maker','pistolT2');assert.equal(gated.reason,'station-tier-locked');exact(time);cases++;
 }
 // Clock + metadata is one COW envelope, with a retryable original queue job.
 {
  const w=fixture();a(w).timeRemainingMs=core.HOUR;assert(core.prepareHunt(w,'hunter').retryAt);
  core.step(w,{activeIds:[],maxEvents:0});
  const fields=['book','budget','clock','auction','activities'],refs=Object.fromEntries(fields.map(k=>[k,w[k]])),saved=wire(w);
  const runDue=core.clockAdapter.runDue;
  core.clockAdapter.runDue=function(world) {
    const result=runDue(world),activities=structuredClone(world.activities);
    activities.playerOrders.owners.missing_owner={needs:{ammo9:{itemId:'ammo9',targetQty:1,status:'open'}},head:{sequence:0}};
    world.activities=activities;return result;
  };
  try {assert.throws(()=>core.step(w,{maxEvents:1}),/Missing demand owner/);}
  finally {core.clockAdapter.runDue=runDue;}
  for(const key of fields) {assert.equal(w[key],refs[key]);assert.deepEqual(wire(w)[key],saved[key]);}
  assert.deepEqual(w.phaseState.queue,saved.phaseState.queue);assert.equal(w.clock.marketTicks,0);
  const failed=wire(w),restarted=core.restore(failed);assert.deepEqual(wire(restarted),failed);
  core.step(restarted,{maxEvents:1});assert.equal(restarted.clock.marketTicks,1);assert.equal(restarted.clock.monetarySamples,1);exact(restarted);cases++;
 }
 console.log(`PASS player-demand candidate ${cases} behavioral groups`);
 return {cases};
}
if(require.main===module) run();
module.exports={fixture,runToFirstDelivery,finishClock,run,core};
