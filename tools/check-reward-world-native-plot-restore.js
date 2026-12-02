'use strict';
// Canonical permanent-check candidate: intended location is tools/.
const assert=require('node:assert/strict');
const core=require('./reward-world-model'),helper=require('./reward-world-station-plots'),activities=require('./reward-world-activities'),budget=require('./reward-world-budget');
const plots=require('../src/server/crafting-plots');
const wire=w=>JSON.parse(JSON.stringify(core.snapshot(w))),actor=(w,id='owner')=>w.agents.get(id),states=new Map(),rejected=[];
function exact(w){const c=core.conservation(w);assert.equal(c.cash.difference,0);assert.equal(c.items.difference,0);assert.equal(c.runtimeInstances.duplicates,0);}
function refs(w){return {activities:w.activities,plots:w.activities.plots,monetary:w.activities.monetary,itemCustody:w.activities.itemCustody,agents:w.agents,
 owner:actor(w),user:actor(w,'user'),book:w.book,budget:w.budget,pending:w.pendingActions,phase:w.phaseState};}
function sameRefs(w,r){for(const [key,value]of Object.entries(refs(w)))assert.equal(value,r[key],key);}
function pureRoundtrip(label,w){
 const before=wire(w),old=refs(w),snapshot=activities.snapshot,normalize=plots.normalizeCraftingPlotState;
 const forbidden=['ensurePlot','settleCraftingPlots','takePayout','freezeStationRefund'],originals=Object.fromEntries(forbidden.map(key=>[key,plots[key]])),audit=budget.audit;
 let snapshots=0,normalizations=0;
 activities.snapshot=disposable=>{assert.notEqual(disposable,w);assert.notEqual(disposable.activities,w.activities);snapshots++;return snapshot(disposable);};
 plots.normalizeCraftingPlotState=function(raw,config,priceOf){assert.equal(arguments.length,2);assert.equal(priceOf,undefined);normalizations++;return normalize(raw,config);};
 for(const key of forbidden)plots[key]=()=>{throw Error(`Forbidden restore side effect: ${key}`);};budget.audit=()=>{throw Error('Forbidden restore audit');};
 try{
  helper.restore(w);assert.deepEqual(wire(w),before);sameRefs(w,old);
  const supplied=structuredClone(before),restored=core.restore(supplied);assert.deepEqual(supplied,before);assert.deepEqual(wire(restored),before);
  assert.deepEqual(wire(w),before);sameRefs(w,old);assert(snapshots>=2);assert(normalizations>=2);
  assert(restored.budget.manifest.unresolved.includes('native-plot-craft-cost-adapter-unconfirmed'));
 }finally{activities.snapshot=snapshot;plots.normalizeCraftingPlotState=normalize;for(const key of forbidden)plots[key]=originals[key];budget.audit=audit;}
 exact(w);states.set(label,before);
}
function event(w,input){const result=activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[{hour:w.hour,...input}]}}).events[0];assert(result.ok,result.reason||result.error);exact(w);return result;}
const recipe=core.recipes.get('axe'),allCosts={metalBar:200,wood:200,metalBarT2:100,plankT2:100,electronics:50,
 ...Object.fromEntries(Object.entries(recipe.inputs).map(([id,n])=>[id,Math.max(200,n*30)]))};
const w=core.createWorld({sourceMode:'authored',resourceLocationIds:['settlement'],stationAccessMode:'native-plots',seedProfile:'none',strategyMode:'maintained',
 progressionMode:'native',budgetMode:'native',clockMode:'event-only',intentMode:'persistent',agents:['owner','user'].map(id=>({id,role:'producer',tier:1,wallet:10000,
 professionTier:2,inventory:Object.entries(allCosts).map(([itemId,qty])=>({id:itemId,qty}))}))});
pureRoundtrip('empty',w);
const lot=helper.location(core.catalogs,'settlement').cityPlan.plots.find(row=>row.open),plotId=plots.plotIdFor('settlement',lot.id);
event(w,{id:'restore_paid_bid',kind:'plotBid',agentId:'owner',locationId:'settlement',objectId:lot.id,amount:core.economy.plots.minBid});pureRoundtrip('paid-bid',w);
for(let i=0;i<24;i++)core.step(w,{activeIds:[]});activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[]}});pureRoundtrip('settled-lease',w);
event(w,{id:'restore_paid_build',kind:'plotBuild',agentId:'owner',plotId,station:'tool_bench'});assert.equal(w.activities.plots.plots[plotId].buildingTier,1);
const object=helper.stationObjects(w,'settlement').find(row=>row.interactive?.plotId===lot.id&&row.model==='craftStationTools');assert(object);
for(const a of w.agents.values())a.stationRefs={tool_bench:{locationId:'settlement',objectId:object.id,plotId}};pureRoundtrip('paid-build-T1',w);
event(w,{id:'restore_paid_upgrade',kind:'plotUpgrade',agentId:'owner',plotId,expectedFromTier:1});assert.equal(w.activities.plots.plots[plotId].buildingTier,2);pureRoundtrip('paid-upgrade-T2',w);
actor(w).timeRemainingMs=core.HOUR;assert(core.craft(w,'owner','axe').ok);pureRoundtrip('own-zero-fee-craft',w);
actor(w,'user').timeRemainingMs=core.HOUR;assert(core.craft(w,'user','axe').ok);assert(w.activities.plots.payouts.owner>0);pureRoundtrip('foreign-craft-payout-held',w);
activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[]}});assert.equal(w.activities.plots.payouts.owner,undefined);pureRoundtrip('payout-claimed',w);
const unleased=core.restore(states.get('paid-upgrade-T2'));for(let i=0;i<7*24;i++)core.step(unleased,{activeIds:[]});
activities.applyHour(unleased,core,{worldActivities:{hourIndex:unleased.hour,events:[]}});actor(unleased,'user').timeRemainingMs=core.HOUR;
const burned=unleased.activities.plots.metrics.burned;assert(core.craft(unleased,'user','axe').ok);assert(unleased.activities.plots.metrics.burned>burned);pureRoundtrip('unleased-craft-burn',unleased);
const demolished=core.restore(states.get('paid-upgrade-T2'));event(demolished,{id:'restore_paid_demolish',kind:'plotDemolish',agentId:'owner',plotId});
assert.equal(demolished.activities.plots.plots[plotId].station,'');assert(demolished.activities.plots.metrics.issued>0);pureRoundtrip('demolition-refund',demolished);
const handover=core.restore(states.get('paid-upgrade-T2'));for(let i=0;i<6*24;i++)core.step(handover,{activeIds:[]});
event(handover,{id:'restore_handover_bid',kind:'plotBid',agentId:'user',plotId,amount:plots.minNextBid(handover.activities.plots.plots[plotId],core.economy.plots)});
for(let i=0;i<24;i++)core.step(handover,{activeIds:[]});activities.applyHour(handover,core,{worldActivities:{hourIndex:handover.hour,events:[]}});
assert.equal(handover.activities.plots.plots[plotId].lessee.characterId,'user');assert(handover.activities.plots.metrics.issued>0);pureRoundtrip('handover-frozen-refund',handover);
// An actual fee payee may be outside this modeled actor set. Move its held cash
// and inventory through native transfers before removing the now empty actor.
const outside=core.restore(states.get('foreign-craft-payout-held'));
assert(core.transferCash(outside,'owner','user',actor(outside).wallet).ok);
assert(core.transferItems(outside,'owner','user',[...actor(outside).inventory].map(([id,qty])=>({id,qty}))).ok);
assert.equal(actor(outside).wallet,0);assert.equal(actor(outside).inventory.size,0);outside.agents.delete('owner');
assert(outside.activities.plots.payouts.owner>0);assert.equal(outside.activities.plots.plots[plotId].stationOwner.characterId,'owner');pureRoundtrip('owner-outside-agents',outside);
// Pure typed-custody fixture: move ONE already-held wood to a pending drawer.
// This creates no item/cash and is not an accepted gameplay/provenance claim.
const typed=core.restore(states.get('owner-outside-agents')),user=actor(typed,'user');user.inventory.set('wood',user.inventory.get('wood')-1);
typed.activities.pending.owner=[{loot:[{id:'wood',qty:1}],itemRuntimeRecords:{},itemConditions:{}}];activities.snapshot(typed);
assert.equal(typed.activities.itemCustody.wood,1);pureRoundtrip('typed-pending-existing-item',typed);
// Canonical historical shapes remain unresolved, not upgraded/repriced by restore.
for(const [kind,change]of [
 ['unknown-station',p=>{p.station='legacy_workshop';}],
 ['owner-only',p=>{p.stationCost=null;delete p.stationRefund;delete p.stationUpgradeRefunds;}],
 ['cost-only',p=>{p.stationOwner=null;delete p.stationRefund;delete p.stationUpgradeRefunds;}]
]){
 const historical=core.restore(states.get('paid-build-T1')),p=historical.activities.plots.plots[plotId];change(p);
 pureRoundtrip(`legacy-${kind}`,historical);
 if(kind==='unknown-station'){
  const before=wire(historical);assert.equal(core.resolveStation(historical,'owner','axe').reason,'station-plot-mismatch');assert.deepEqual(wire(historical),before);
 }else assert.equal(plots.stationRefundValue(p),0);
 assert(historical.budget.manifest.unresolved.includes('native-plot-craft-cost-adapter-unconfirmed'));
}

const legacy=core.restore(states.get('paid-build-T1'));delete legacy.activities.plots.plots[plotId].stationRefund;pureRoundtrip('unresolved-legacy-refund-not-refrozen',legacy);
const tombstone=core.restore(states.get('paid-build-T1'));tombstone.activities.plots.plots[plotId].stationRefund={version:1,amount:0,
 generation:`invalid:${plotId}`,prices:{},source:'invalid',invalid:true};pureRoundtrip('canonical-refund-tombstone',tombstone);
function reject(label,state,mutate){
 const bad=core.restore(states.get(state));mutate(bad.activities,bad.activities.plots.plots[plotId]);const before=wire(bad),old=refs(bad);
 assert.throws(()=>helper.restore(bad),undefined,label);assert.deepEqual(wire(bad),before);sameRefs(bad,old);
 const supplied=structuredClone(before);assert.throws(()=>core.restore(supplied),undefined,label);assert.deepEqual(supplied,before);rejected.push(label);
}
reject('changed-safe-escrow-with-stale-aggregate','paid-bid',(s,p)=>p.bid.amount++);
reject('negative-escrow','paid-bid',(s,p)=>p.bid.amount=-1);
reject('fractional-escrow','paid-bid',(s,p)=>p.bid.amount+=.25);
reject('bid-clock-reversed','paid-bid',(s,p)=>p.bid.at=p.auctionEndsAt+1);
reject('canonical-plot-identity-mismatch','paid-bid',(s,p)=>p.locationId='different_location');
reject('changed-safe-payout-with-stale-aggregate','foreign-craft-payout-held',s=>s.plots.payouts.owner++);
reject('fractional-payout','foreign-craft-payout-held',s=>s.plots.payouts.owner+=.5);
reject('negative-metric','paid-build-T1',s=>s.plots.metrics.burned=-1);
reject('changed-safe-metric-with-stale-aggregate','paid-build-T1',s=>s.plots.metrics.issued++);
reject('preserved-unsafe-extra-metric','paid-build-T1',s=>s.plots.metrics.extensionCounter=Number.MAX_SAFE_INTEGER+1);
reject('unsafe-native-time','paid-build-T1',(s,p)=>p.leaseEndsAt=Number.MAX_SAFE_INTEGER+1);
reject('reversed-lease','paid-build-T1',(s,p)=>p.leaseEndsAt=p.leaseStartsAt-1);
reject('unsafe-station-material','paid-build-T1',(s,p)=>p.stationCost.wood=Number.MAX_SAFE_INTEGER+1);
reject('negative-frozen-refund','paid-build-T1',(s,p)=>p.stationRefund.amount=-1);
reject('noncanonical-frozen-refund','paid-build-T1',(s,p)=>p.stationRefund.source='missing-source');
reject('negative-frozen-upgrade-price','paid-upgrade-T2',(s,p)=>p.stationUpgradeRefunds[0].prices.metalBarT2=-1);
reject('unsafe-frozen-total','paid-upgrade-T2',(s,p)=>{p.stationRefund.amount=Number.MAX_SAFE_INTEGER;p.stationUpgradeRefunds[0].amount=1;});
for(const field of ['issued','burned','transferred','custody'])reject(`stale-aggregate-${field}`,'paid-build-T1',s=>s.monetary[field]++);
reject('stale-item-aggregate','typed-pending-existing-item',s=>s.itemCustody.wood++);
reject('unsafe-extra-issued','paid-build-T1',s=>s.extraIssued=Number.MAX_SAFE_INTEGER+1);
reject('negative-extra-burned','paid-build-T1',s=>s.extraBurned=-1);
// A nested real craft attempts restore on a corrupted draft. Outer COW aborts;
// no callback publication, price freeze, old reference replacement or repair.
const cow=core.restore(states.get('foreign-craft-payout-held'));actor(cow,'user').timeRemainingMs=core.HOUR;const beforeCow=wire(cow),oldCow=refs(cow);
const result=core.transaction(cow,draft=>{draft.activities.plots.payouts.owner++;return core.craft(draft,'user','axe');});
assert.equal(result.ok,false);assert.equal(result.reason,'transaction-aborted');assert.deepEqual(wire(cow),beforeCow);sameRefs(cow,oldCow);exact(cow);
module.exports={status:'pass',positiveSnapshots:states.size,states:[...states.keys()],rejectedVariants:rejected.length,rejected,
 pure:true,cowOldReferencesPreserved:true,missingLegacyRefundNotReconstructed:true,nonresidentOwnerRetained:true,
 budgetCertified:false,scope:'canonical/aggregate consistency only; no authenticated past or paid-basis certificate'};
console.log(`check-reward-world-native-plot-restore: PASS (${states.size} pure snapshots, ${rejected.length} rejected corruptions, real COW rollback)`);
