'use strict';
const assert=require('node:assert/strict');
const core=require('./reward-world-model'),helper=require('./reward-world-station-plots');
const plots=require('../src/server/crafting-plots'),activities=require('./reward-world-activities'),sources=require('./reward-world-sources');
const wire=w=>JSON.parse(JSON.stringify(core.snapshot(w))),actor=w=>w.agents.get('user');
const recipe=core.recipes.get('axe'),inventory=Object.entries(recipe.inputs).map(([id,qty])=>({id,qty:qty*10}));
const world=core.createWorld({sourceMode:'authored',resourceLocationIds:['settlement'],seedProfile:'none',budgetMode:'native',clockMode:'event-only',
 stationAccessMode:'native-plots',strategyMode:'maintained',progressionMode:'native',intentMode:'persistent',agents:[
 {id:'owner',role:'producer',tier:1,wallet:10000,professionTier:2,inventory:[{id:'metalBar',qty:100},{id:'wood',qty:100}]},
 // Start below the native T1 XP cap so this witness proves an actual XP grant.
 {id:'user',role:'producer',tier:1,wallet:10000,professionTier:1,inventory}]});
function exact(w){const result=core.conservation(w);assert.equal(result.cash.difference,0);assert.equal(result.items.difference,0);assert.equal(result.runtimeInstances.duplicates,0);return result;}
function nativeEvent(w,input){const result=activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[{hour:w.hour,...input}]}}).events[0];assert(result.ok,result.error||result.reason);exact(w);}
const lot=helper.location(core.catalogs,'settlement').cityPlan.plots.find(p=>p.open),plotId=plots.plotIdFor('settlement',lot.id);
nativeEvent(world,{id:'retry_fixture_bid',kind:'plotBid',agentId:'owner',locationId:'settlement',objectId:lot.id,amount:core.economy.plots.minBid});
for(let hour=0;hour<24;hour++)core.step(world,{activeIds:[]});activities.applyHour(world,core,{worldActivities:{hourIndex:world.hour,events:[]}});
nativeEvent(world,{id:'retry_fixture_build',kind:'plotBuild',agentId:'owner',plotId,station:'tool_bench'});
const object=helper.stationObjects(world,'settlement').find(o=>o.interactive?.plotId===lot.id&&o.model==='craftStationTools');assert(object);
actor(world).stationRefs={tool_bench:{locationId:'settlement',objectId:object.id,plotId}};
core.step(world,{activeIds:['user'],maxEvents:0});world.phaseState.queue=[];actor(world).timeRemainingMs=core.HOUR;
const admitted=core.craft(world,'user','axe');assert(admitted.pending,admitted.reason||admitted.error);
const job={at:admitted.finishAt,order:++world.phaseState.order,agentId:'user',round:1000,complete:true};
world.phaseState.queue.push(job,{at:admitted.finishAt+1,order:++world.phaseState.order,agentId:'owner',round:1000});
const start=wire(world),fee=core.resolveStation(world,'user','axe').quote.fee;assert(fee>0);assert(start.pendingActions.user.milliseconds>0);
const reference=core.restore(start);core.step(reference,{maxEvents:1});exact(reference);
const good=wire(reference),outputQty=core.runtime.outputQty(recipe,actor(reference).profile);
const totalXp=x=>Object.values(x).reduce((n,value)=>n+value,0);
assert(totalXp(actor(reference).professionXp)>totalXp(start.agents.find(a=>a.id==='user').professionXp));
function attemptFault(w,apply,undo,pattern){
 const before=wire(w),refs={phase:w.phaseState,queue:w.phaseState.queue,pending:w.pendingActions,child:w.pendingActions.user,job:w.phaseState.queue[0],
  agents:w.agents,actor:actor(w),book:w.book,budget:w.budget,activities:w.activities};
 apply();try{assert.throws(()=>core.step(w,{maxEvents:1}),pattern);}finally{undo();}
 const expected=structuredClone(before);expected.now=admitted.finishAt;assert.deepEqual(wire(w),expected);
 assert.equal(w.phaseState,refs.phase);assert.equal(w.phaseState.queue,refs.queue);assert.equal(w.pendingActions,refs.pending);assert.equal(w.pendingActions.user,refs.child);
 assert.equal(w.phaseState.queue[0],refs.job);assert.equal(w.agents,refs.agents);assert.equal(actor(w),refs.actor);assert.equal(w.book,refs.book);
 assert.equal(w.budget,refs.budget);assert.equal(w.activities,refs.activities);assert.equal(w.phaseState.completing,undefined);exact(w);
 const saved=wire(w),restored=core.restore(saved);assert.deepEqual(wire(restored),saved);core.step(restored,{maxEvents:1});assert.deepEqual(wire(restored),good);
 assert.equal(restored.pendingActions.user,undefined);assert.equal(restored.events.filter(e=>e.kind==='craft').length,1);
 assert.equal(actor(restored).wallet,start.agents.find(a=>a.id==='user').wallet-fee);assert.equal(restored.activities.plots.payouts.owner,fee);
 assert.equal(actor(restored).inventory.get('axe'),outputQty);assert.equal(actor(restored).workedMs,start.agents.find(a=>a.id==='user').workedMs);
 assert.equal(actor(restored).timeRemainingMs,start.agents.find(a=>a.id==='user').timeRemainingMs);exact(restored);return restored;
}
// Actual native payout faults after input/return RNG work on the discarded COW draft.
const credit=plots.creditPayout;
const retried=attemptFault(world,()=>{plots.creditPayout=()=>{throw Error('actual-native-payout-fault');};},()=>{plots.creditPayout=credit;},/Prevalidated pending action failed: transaction-aborted/);
// Unexpected pre-domain throw has the same accepted-child preservation, not a refusal.
const transaction=core.transaction;
attemptFault(core.restore(start),()=>{core.transaction=()=>{throw Error('unexpected-before-domain');};},()=>{core.transaction=transaction;},/unexpected-before-domain/);
// A consent refusal is accepted once: clear child/job, keep prepaid work, no cost/XP.
const refused=core.restore(start);assert(plots.setPlotFee(refused.activities.plots,core.economy.plots,plotId,'owner',.3,refused.now).ok);
assert(core.resolveStation(refused,'user','axe').quote.fee>fee);const refusedBefore=wire(refused),old=actor(refused);
core.step(refused,{maxEvents:1});assert.equal(refused.pendingActions.user,undefined);assert(!refused.phaseState.queue.some(row=>row.complete&&row.agentId==='user'));
assert.equal(refused.events.filter(e=>e.kind==='craft-refused'&&e.reason==='price-changed').length,1);assert.equal(refused.events.filter(e=>e.kind==='craft').length,0);
for(const key of ['wallet','workedMs','timeRemainingMs','xp','professionXp','inventory','conditions'])assert.deepEqual(wire(refused).agents.find(a=>a.id==='user')[key],refusedBefore.agents.find(a=>a.id==='user')[key]);
assert.equal(actor(refused),old);exact(refused);const savedRefusal=wire(refused),afterRefusal=core.restore(savedRefusal);assert.deepEqual(wire(afterRefusal),savedRefusal);
core.step(afterRefusal,{maxEvents:1});assert.equal(afterRefusal.events.filter(e=>e.kind==='craft-refused').length,1);exact(afterRefusal);
// Inject only the scheduler's post-commit attribution fault seam. It is not an
// accepted source/provenance claim, and must not requeue a committed real craft.
const post=core.restore(start);post.pendingActions.user.sourceContext={opportunity:{id:'fault-seam',operationId:'fault-seam',kind:'test-diagnostic'},before:{inventory:[...actor(post).inventory],wallet:actor(post).wallet}};
const accept=sources.acceptDelegated;sources.acceptDelegated=()=>{throw Error('after-accepted-domain-attribution');};
try{assert.throws(()=>core.step(post,{maxEvents:1}),/after-accepted-domain-attribution/);}finally{sources.acceptDelegated=accept;}
assert.equal(post.pendingActions.user,undefined);assert(!post.phaseState.queue.some(row=>row.complete&&row.agentId==='user'));
assert.equal(post.events.filter(e=>e.kind==='craft').length,1);assert.equal(actor(post).wallet,actor(reference).wallet);assert.equal(actor(post).inventory.get('axe'),outputQty);
assert.equal(post.randomState,reference.randomState);assert.equal(post.activities.plots.payouts.owner,fee);exact(post);
const resumed=core.restore(wire(post));core.step(resumed,{maxEvents:1});assert.equal(resumed.events.filter(e=>e.kind==='craft').length,1);assert.equal(resumed.activities.plots.payouts.owner,fee);exact(resumed);
exact(retried);
console.log('check-reward-world-native-plot-retry: PASS (4 focused domain-fault/refusal boundaries)');
