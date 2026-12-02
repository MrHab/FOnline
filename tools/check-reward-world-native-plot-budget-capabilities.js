'use strict';
// New opt-in plot coverage uses real native APIs and actual core transactions.
// Quotes/JSON receipts are never accepted as operation authority.
const assert=require('node:assert/strict');
const core=require('./reward-world-model'),activities=require('./reward-world-activities');
const cap=require('./reward-world-plot-budget'),stations=require('./reward-world-station-plots');
const budget=require('./reward-world-budget'),budgetOperations=require('./reward-world-budget-operations');
const plots=require('../src/server/crafting-plots'),building=require('../src/server/building-tiers');
let groups=0,groupIndex=0;
const from=Number(process.argv.find(arg=>arg.startsWith('--from='))?.slice(7)||1);
const only=process.argv.find(arg=>arg.startsWith('--only-group='))?.slice(13);
function group(name,fn){groupIndex++;if(groupIndex<from||only&&only!==String(groupIndex)&&only!==name)return;fn();groups++;}
const inventory={metalBar:500,wood:500,plank:100,ore:100,oil:100,weaponParts:100,electronics:100,metalBarT2:100,plankT2:100};
const opts={sourceMode:'authored',resourceLocationIds:['settlement'],seedProfile:'none',budgetMode:'native',stationAccessMode:'native-plots',progressionMode:'native',strategyMode:'maintained',clockMode:'event-only',intentMode:'legacy',plotBudgetMode:'native',budgetMarketHubLocationId:'settlement',activities:true};
const a=(w,id='owner')=>w.agents.get(id),wire=w=>JSON.parse(JSON.stringify(core.snapshot(w)));
function exact(w){const c=core.conservation(w);assert.equal(c.cash.difference,0);assert.equal(c.items.difference,0);assert.equal(c.runtimeInstances.duplicates,0);return c;}
function create(extra={}){return core.createWorld({...opts,...extra,agents:['owner','user'].map(id=>({id,role:'producer',tier:1,wallet:20000,professionTier:2,inventory:Object.entries(inventory).map(([id,qty])=>({id,qty}))}))});}
function run(w,events=[],api=core){const r=activities.applyHour(w,api,{worldActivities:{hourIndex:w.hour,events:events.map(e=>({hour:w.hour,...e}))}});exact(w);return r;}
function event(w,e){const r=run(w,[e]).events[0];assert(r.ok,r.error||r.reason);return r;}
const lot=stations.location(core.catalogs,'settlement').cityPlan.plots.find(p=>p.open),plotId=plots.plotIdFor('settlement',lot.id);
function paid(station='tool_bench',city='settlement'){
 const w=create(),loc=stations.budgetLocation(w,city),lot=loc.cityPlan.plots.find(p=>p.open),pid=plots.plotIdFor(city,lot.id);
 event(w,{id:'bid',kind:'plotBid',agentId:'owner',locationId:city,objectId:lot.id,amount:100});w.now+=25*core.HOUR;run(w);
 event(w,{id:'build',kind:'plotBuild',agentId:'owner',plotId:pid,station});
 const object=stations.stationObjects(w,city).find(o=>o.interactive?.plotId===lot.id&&stations.matchesStation(core.catalogs,o,station));assert(object);
 for(const actor of w.agents.values())actor.stationRefs={[station]:{locationId:city,objectId:object.id,plotId:pid}};
 return {w,plotId:pid};
}
function craft(w,id='user',item='axe',options={}){a(w,id).timeRemainingMs=core.HOUR;const result=core.craft(w,id,item,options);assert(result.ok,result.error||result.reason);exact(w);return result;}
group('new native mode starts complete without generic marker; empty settlement preserves completeness',()=>{
 const w=create();assert.equal(budget.coverage(w).complete,true);run(w);assert.equal(budget.coverage(w).complete,true);const saved=wire(w);assert.deepEqual(wire(core.restore(saved)),saved);
});
group('actual native bid-outbid-rent-build-upgrade-fee-demolish with exact ledger heads',()=>{
 const w=create();event(w,{id:'a',kind:'plotBid',agentId:'owner',locationId:'settlement',objectId:lot.id,amount:100});event(w,{id:'b',kind:'plotBid',agentId:'user',plotId,amount:105});assert.equal(a(w).wallet,20000);assert.equal(w.activities.monetary.custody,105);
 w.now+=25*core.HOUR;run(w);assert.equal(w.activities.monetary.burned,105);event(w,{id:'build',kind:'plotBuild',agentId:'user',plotId,station:'tool_bench'});
 const old=a(w,'user').wallet,q=building.previewUpgrade(w.activities.plots.plots[plotId],{scope:'city',typeId:'tool_bench',expectedFromTier:1});
 event(w,{id:'upgrade',kind:'plotUpgrade',agentId:'user',plotId,expectedFromTier:1});assert.equal(a(w,'user').wallet,old-q.cost.silver);event(w,{id:'fee',kind:'plotFee',agentId:'user',plotId,feePct:.2});
 const refund=plots.stationRefundValue(w.activities.plots.plots[plotId]),cash=a(w,'user').wallet;event(w,{id:'demolish',kind:'plotDemolish',agentId:'user',plotId});assert.equal(a(w,'user').wallet,cash+refund);
 const audit=budget.audit(w);assert.equal(audit.coverage.complete,true);assert.equal(audit.audit.reconciled,true);const before=structuredClone(w.activities.plots);assert(event(w,{id:'demolish',kind:'plotDemolish',agentId:'user',plotId}).replay);assert.deepEqual(w.activities.plots,before);
});
group('actual craft one-use native fee proof: own, foreign payout+claim, unleased burn',()=>{
 const {w}=paid(),before=a(w).wallet;craft(w,'owner');assert.equal(a(w).wallet,before);const q=core.resolveStation(w,'user','axe').quote,old=a(w,'user').wallet,issuance=exact(w).cash.issued,burned=exact(w).cash.burned;
 craft(w);assert.equal(a(w,'user').wallet,old-q.fee);assert.equal(w.activities.plots.payouts.owner,q.fee);assert.equal(exact(w).cash.issued,issuance);assert.equal(exact(w).cash.burned,burned);
 const claim=a(w).wallet;run(w);assert.equal(a(w).wallet,claim+q.fee);assert(!w.activities.plots.payouts.owner);
 w.now+=8*24*core.HOUR;run(w);const uq=core.resolveStation(w,'user','axe').quote,b=exact(w).cash.burned;craft(w);assert.equal(exact(w).cash.burned,b+uq.fee);
 assert.equal(budget.coverage(w).complete,true);const audit=budget.audit(w);assert.equal(audit.coverage.complete,true);assert.equal(audit.audit.reconciled,true);assert.deepEqual(wire(core.restore(wire(w))),wire(w));
});
group('actual monetary input recipe pays M+F; unknown opening material basis stays unknown',()=>{
 const {w}=paid('energy_bench'),q=core.resolveStation(w,'user','plasmaRifleT1').quote,old=a(w,'user').wallet,burn=exact(w).cash.burned;
 let proof;const take=cap.takeCraftEvidence;cap.takeCraftEvidence=(...args)=>{proof=take(...args);return proof;};let result;try{result=craft(w,'user','plasmaRifleT1');}finally{cap.takeCraftEvidence=take;}assert.equal(proof.materialMarks,10);assert.equal(proof.stationFee,q.fee);assert.equal(proof.basisAction.cashFeeMicros,(10+q.fee)*1000000);assert.equal(result.materialMarks,10);assert.equal(a(w,'user').wallet,old-q.fee-10);assert.equal(exact(w).cash.burned,burn+10);assert(!a(w,'user').inventory.has('silver'));
 const owner=Object.values(w.book.budgetTelemetry.selfProvisionShards).flatMap(shard=>Object.values(shard)).find(row=>row.ownerKey==='user');assert(owner);
 const goods=Object.values(owner.goods);assert(!goods.some(row=>row.id==='plasmaRifleT1'),'Unknown opening inputs cannot become certified paid output basis');
 assert.equal(budget.coverage(w).complete,true);assert.deepEqual(wire(core.restore(wire(w))),wire(w));
});
group('native tier2 station other city remains compatible with one market hub',()=>{
 const probe=create(),city=stations.cityIds(core.catalogs).filter(id=>id!=='settlement').find(id=>stations.budgetLocation(probe,id)?.cityPlan?.plots?.some(p=>p.open));assert(city);
 const {w,plotId}=paid('tool_bench',city);event(w,{id:'upgrade',kind:'plotUpgrade',agentId:'owner',plotId,expectedFromTier:1});craft(w,'owner','axeT2');assert.equal(w.options.budgetMarketHubLocationId,'settlement');assert.equal(budget.coverage(w).complete,true);
});
group('unsupported attempted activity invalidates before nested native reward; no recovery on later plot',()=>{
 const w=create();let observed=false;const api={...core,credit(world,owner,...args){assert.equal(budget.coverage(world).complete,false);observed=true;return core.credit(world,owner,...args);}};
 const r=run(w,[{id:'quest',kind:'quest',agentId:'owner',questId:'side_quiet_squeak'}],api);assert.equal(r.applied,1);assert(observed);assert(budget.coverage(w).unresolved.includes('additional-activity-cost-adapters-unconfirmed'));run(w);assert.equal(budget.coverage(w).complete,false);
 const rejected=create();assert.equal(run(rejected,[{id:'bad',kind:'unknown',agentId:'owner'}]).rejected,1);assert.equal(budget.coverage(rejected).complete,false);
});
group('genuine late payout fault rolls back same native COW references, exact finance/RNG/XP',()=>{
 const {w}=paid();a(w,'user').timeRemainingMs=core.HOUR;const before=wire(w),refs={book:w.book,activities:w.activities,budget:w.budget,actor:a(w,'user')},original=plots.creditPayout;
 plots.creditPayout=()=>{throw Error('candidate-integration-payout-fault');};try{const r=core.craft(w,'user','axe');assert.equal(r.reason,'transaction-aborted');assert.match(r.error,/candidate-integration-payout-fault/);}finally{plots.creditPayout=original;}
 assert.deepEqual(wire(w),before);for(const key of ['book','activities','budget'])assert.equal(w[key],refs[key]);assert.equal(a(w,'user'),refs.actor);exact(w);
});
group('accepted pending completion restart: fee proof only once; actual price consent refusal no basis',()=>{
 function pending(w){core.step(w,{activeIds:['user'],maxEvents:0});w.phaseState.queue=w.phaseState.queue.filter(j=>j.agentId!=='user');a(w,'user').timeRemainingMs=core.HOUR;const r=core.craft(w,'user','axe');assert(r.pending);w.phaseState.queue.push({at:r.finishAt,order:++w.phaseState.order,agentId:'user',round:1000,complete:true});w.phaseState.queue.sort((a,b)=>a.at-b.at||a.order-b.order);return r;}
 let {w}=paid();const before=a(w,'user').wallet,xp=a(w,'user').professionXp;pending(w);assert.equal(a(w,'user').wallet,before);assert.deepEqual(a(w,'user').professionXp,xp);w=core.restore(wire(w));core.step(w,{maxEvents:1});assert.equal(w.events.filter(e=>e.kind==='craft').length,1);assert.equal(w.pendingActions.user,undefined);exact(w);
 let second=paid().w;pending(second);event(second,{id:'raise',kind:'plotFee',agentId:'owner',plotId,feePct:.3});const old=wire(second);core.step(second,{maxEvents:1});assert(second.events.some(e=>e.kind==='craft-refused'&&e.reason==='price-changed'));assert.equal(a(second,'user').wallet,old.agents.find(a=>a.id==='user').wallet);assert.deepEqual([...a(second,'user').inventory],old.agents.find(a=>a.id==='user').inventory);assert.equal(second.pendingActions.user,undefined);exact(second);
});
group('pre-existing phantom plot native identity rejects before mutation; real other-city paid plot remains valid',()=>{
 const w=create();assert(core.transaction(w,draft=>{plots.ensurePlot(draft.activities.plots,draft.economy.plots,{locationId:'settlement',objectId:'nonexistent_native_plot',station:''});activities.snapshot(draft);return {ok:true};}).ok);
 const before=wire(w),refs={book:w.book,activities:w.activities,actor:a(w)};assert.throws(()=>run(w),/Native plot settlement failed/);
 assert.deepEqual(wire(w),before);assert.equal(w.book,refs.book);assert.equal(w.activities,refs.activities);assert.equal(a(w),refs.actor);exact(w);
 const probe=create(),city=stations.cityIds(core.catalogs).filter(id=>id!=='settlement').find(id=>stations.budgetLocation(probe,id)?.cityPlan?.plots?.some(p=>p.open));assert(city);
 const other=paid('tool_bench',city);craft(other.w,'user');assert.equal(budget.audit(other.w).audit.reconciled,true);assert.equal(budget.coverage(other.w).complete,true);
});
group('actual paid station owner absent from agents retains fee payout custody and restart; no new wallet',()=>{
 const cost=plots.stationBuildCost(core.economy.plots,'tool_bench'),w=core.createWorld({...opts,agents:[
  {id:'owner',role:'producer',tier:1,wallet:100+(cost.silver||0),professionTier:1,inventory:Object.entries(cost).filter(([id])=>id!=='silver').map(([id,qty])=>({id,qty}))},
  {id:'user',role:'producer',tier:1,wallet:20000,professionTier:1,inventory:Object.entries(inventory).map(([id,qty])=>({id,qty}))}]});
 const lot=stations.location(core.catalogs,'settlement').cityPlan.plots.find(p=>p.open),pid=plots.plotIdFor('settlement',lot.id);
 event(w,{id:'bid',kind:'plotBid',agentId:'owner',locationId:'settlement',objectId:lot.id,amount:100});w.now+=25*core.HOUR;run(w);event(w,{id:'build',kind:'plotBuild',agentId:'owner',plotId:pid,station:'tool_bench'});
 assert.equal(a(w).wallet,0);assert.equal([...a(w).inventory.values()].reduce((n,v)=>n+v,0),0);
 // The departing actor owns no physical wallet/items. Paid native station
 // liability stays; this changes no opening money or physical item quantity.
 w.agents.delete('owner');exact(w);let restored=core.restore(wire(w));assert(!restored.agents.has('owner'));
 const object=stations.stationObjects(restored,'settlement').find(o=>o.interactive?.plotId===lot.id&&stations.matchesStation(core.catalogs,o,'tool_bench'));
 a(restored,'user').stationRefs={tool_bench:{locationId:'settlement',objectId:object.id,plotId:pid}};
 const fee=core.resolveStation(restored,'user','axe').quote.fee;craft(restored);assert.equal(restored.activities.plots.payouts.owner,fee);run(restored);
 assert.equal(restored.activities.plots.payouts.owner,fee);assert.equal(restored.activities.monetary.custody,fee);assert(!restored.agents.has('owner'));
 const audit=budget.audit(restored);assert.equal(audit.audit.reconciled,true);assert.deepEqual(wire(core.restore(wire(restored))),wire(restored));exact(restored);
});
group('actual consumed craft evidence rejects forged/restored/wrong-world/token/owner/replay authority',()=>{
 const {w}=paid(),take=cap.takeCraftEvidence;let count=0;
 cap.takeCraftEvidence=(world,evidence,token,actor)=>{
  assert.throws(()=>take(world,JSON.parse(JSON.stringify(evidence)),token,actor),/Untrusted/);
  assert.throws(()=>take({...world},evidence,token,actor),/Untrusted/);
  assert.throws(()=>take(world,evidence,{},actor),/Untrusted/);
  assert.throws(()=>take(world,evidence,token,a(world,'owner')),/Untrusted/);
  const proof=take(world,evidence,token,actor);count++;assert.throws(()=>take(world,evidence,token,actor),/consumed/);return proof;
 };
 try{craft(w);}finally{cap.takeCraftEvidence=take;}
 assert.equal(count,1);assert.equal(budget.audit(w).audit.reconciled,true);exact(w);
});
group('absent native plot-budget mode retains legacy unresolved marker; unsupported rejected attempt still closes',()=>{
 const w=create({plotBudgetMode:undefined}),before=budget.coverage(w);assert.equal(before.complete,false);assert(before.unresolved.includes('native-plot-craft-cost-adapter-unconfirmed'));run(w);
 assert(budget.coverage(w).unresolved.includes('additional-activity-cost-adapters-unconfirmed'));assert.equal(budget.coverage(w).complete,false);
 const explicit=create({plotBudgetMode:'legacy'});run(explicit);const saved=wire(explicit);assert.deepEqual(wire(core.restore(saved)),saved);
 const normalized=w=>{const s=wire(w);delete s.options.plotBudgetMode;return s;};assert.deepEqual(normalized(w),normalized(explicit));exact(w);exact(explicit);
});

group('unresolved historical compensation refuses before actual settle; no current-price refreeze',()=>{
 const {w}=paid();w.now=w.activities.plots.plots[plotId].leaseEndsAt;run(w);
 event(w,{id:'next_bid',kind:'plotBid',agentId:'user',plotId,amount:100});
 const p=w.activities.plots.plots[plotId];delete p.stationRefund;activities.snapshot(w);w.now=p.auctionEndsAt;
 const before=wire(w),refs={book:w.book,activities:w.activities,actor:a(w,'user')},settle=plots.settleCraftingPlots;let invoked=0;
 plots.settleCraftingPlots=(...args)=>{invoked++;return settle(...args);};try{assert.throws(()=>run(w),/Native plot settlement failed/);}finally{plots.settleCraftingPlots=settle;}
 assert.equal(invoked,0);assert.deepEqual(wire(w),before);assert.equal(w.book,refs.book);assert.equal(w.activities,refs.activities);assert.equal(a(w,'user'),refs.actor);assert.equal(p.stationRefund,undefined);exact(w);
});
group('late paid activity failure discards material debit and preserves actual old COW references',()=>{
 const {w}=paid();let count=0,witnessed=false;
 const api={...core,transaction(world,mutate){
  count++;const before=count===2?wire(world):null,refs=count===2?{book:world.book,activities:world.activities,budget:world.budget,actor:a(world)}:null;
  const r=core.transaction(world,mutate);
  if(before){assert.equal(r.ok,false);assert.deepEqual(wire(world),before);for(const key of ['book','activities','budget'])assert.equal(world[key],refs[key]);assert.equal(a(world),refs.actor);witnessed=true;}
  return r;
 },consumeItems(world,who,rows,source){const r=core.consumeItems(world,who,rows,source);if(source==='station-upgrade')throw Error('actual-late-plot-material-fault');return r;}};
 const r=run(w,[{id:'late_plot',kind:'plotUpgrade',agentId:'owner',plotId,expectedFromTier:1}],api);assert.equal(r.rejected,1);assert.match(r.events[0].error,/actual-late-plot-material-fault/);assert(witnessed);exact(w);
});
group('a separate warehouse mutation cannot hide behind an actual paid craft',()=>{
 const {w}=paid();a(w,'user').timeRemainingMs=core.HOUR;const before=wire(w),commit=cap.commitCraft;
 cap.commitCraft=(world,e,result)=>{world.book.stock.ore=[{qty:1,condition:100}];return commit(world,e,result);};
 try{const result=core.craft(w,'user','axe');assert.equal(result.reason,'transaction-aborted');assert.match(result.error,/actual native craft heads/);}finally{cap.commitCraft=commit;}
 assert.deepEqual(wire(w),before);exact(w);
});
console.log(`check-reward-world-native-plot-budget-capabilities: PASS (${groups} actual behavioral groups; exercised model source-set only)`);
