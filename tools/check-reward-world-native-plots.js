'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const core=require('./reward-world-model'),helper=require('./reward-world-station-plots'),runner=require('./analyze-reward-world');
const plots=require('../src/server/crafting-plots'),building=require('../src/server/building-tiers'),activities=require('./reward-world-activities');
const budget=require('./reward-world-budget');
const intents=require('./reward-world-intents'),reward=require('../src/server/reward-market');
const wire=w=>JSON.parse(JSON.stringify(core.snapshot(w))),actor=(w,id='owner')=>w.agents.get(id);
const recipe=core.recipes.get('axe');assert(recipe&&recipe.station==='tool_bench');
const baseOptions={sourceMode:'authored',resourceLocationIds:['settlement'],seedProfile:'none',budgetMode:'native',clockMode:'event-only',
 strategyMode:'maintained',progressionMode:'native',intentMode:'persistent'};
const costs={...Object.fromEntries([...core.recipes.values()].filter(r=>['axe','axeT2'].includes(r.output.id)).flatMap(r=>Object.entries(r.inputs).map(([id,n])=>[id,n*20]))),
 metalBar:100,wood:100,metalBarT2:30,plankT2:30,electronics:10};
function create(mode='native-plots'){
 return core.createWorld({...baseOptions,...(mode?{stationAccessMode:mode}:{}),agents:[
 {id:'owner',role:'producer',tier:1,wallet:10000,stationTier:5,professionTier:2,inventory:Object.entries(costs).map(([id,qty])=>({id,qty}))},
 {id:'user',role:'producer',tier:1,wallet:10000,stationTier:5,professionTier:2,inventory:Object.entries(recipe.inputs).map(([id,qty])=>({id,qty:qty*5}))}]});
}
function exact(w){const c=core.conservation(w);assert.equal(c.cash.difference,0);assert.equal(c.items.difference,0);assert.equal(c.runtimeInstances.duplicates,0);}
function event(w,input){const result=activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[{hour:w.hour,...input}]}}).events[0];assert(result.ok,result.reason||result.error);exact(w);return result;}
let leaseWorld,plotId,objectId,plotObjectId,tests=0;
function refs(w){for(const a of w.agents.values())a.stationRefs={tool_bench:{locationId:'settlement',objectId,plotId}};}
function leased(){return core.restore(wire(leaseWorld));}
function craft(w,id='owner',output='axe'){actor(w,id).timeRemainingMs=core.HOUR;const r=core.craft(w,id,output);assert(r.ok,r.error||r.reason);exact(w);return r;}
function pending(w,id='owner'){
 core.step(w,{activeIds:[id],maxEvents:0});
 // This fixture exercises a chosen manual native craft rather than the actor policy.
 // Replace only that owner's unexecuted policy job with its accepted completion.
 w.phaseState.queue=w.phaseState.queue.filter(job=>job.agentId!==id);
 const a=actor(w,id);a.timeRemainingMs=core.HOUR;const r=core.craft(w,id,'axe');assert(r.pending,r.error||r.reason);
 w.phaseState.queue.push({at:r.finishAt,order:++w.phaseState.order,agentId:id,round:1000,complete:true});
 w.phaseState.queue.sort((a,b)=>a.at-b.at||a.order-b.order);return r;
}
// Absent mode and explicit declared share current physics; normalize only that option.
{
 const options={...baseOptions,agents:[{id:'owner',role:'producer',tier:1,wallet:10000,inventory:Object.entries(recipe.inputs).map(([id,qty])=>({id,qty:qty*5}))}]};
 const implicit=core.createWorld(options),declared=core.createWorld({...options,stationAccessMode:'declared'});
 const normalized=w=>{const saved=wire(w);delete saved.options.stationAccessMode;return saved;};
 assert.deepEqual(normalized(implicit),normalized(declared));
 actor(implicit).timeRemainingMs=core.HOUR;actor(declared).timeRemainingMs=core.HOUR;
 assert(core.craft(implicit,'owner','axe').ok);assert(core.craft(declared,'owner','axe').ok);
 assert.deepEqual(normalized(implicit),normalized(declared));exact(implicit);exact(declared);tests++;
}
// Native missing reference is pure and scalar tier5 never grants station access.
{
 const ref={locationId:'settlement',objectId:'plaza_landmark',plotId:plots.plotIdFor('settlement','plaza_landmark')};
 const vacant=helper.location(core.catalogs,'settlement').cityPlan.plots.find(p=>p.open);assert(vacant);
 const w=core.createWorld({...baseOptions,stationAccessMode:'native-plots',agents:[{id:'owner',role:'producer',tier:1,wallet:1000,stationTier:5,professionTier:1,
  stationRefs:{energy_bench:ref,tool_bench:{locationId:'settlement',objectId:vacant.id,plotId:plots.plotIdFor('settlement',vacant.id)},
   weapon_bench:{locationId:'settlement',objectId:'absent_station',plotId:plots.plotIdFor('settlement','absent_station')}}}]});
 assert.deepEqual(w.activities.plots.plots,{});assert.equal(w.coverage.stationAccess.openingRecords,0);
 const energy=[...core.recipes.values()].find(r=>r.station==='energy_bench');assert(energy);
 const before=wire(w);assert.equal(core.resolveStation(w,'owner',energy.output.id).reason,'station-plot-missing');assert.deepEqual(wire(w),before);
 assert.deepEqual(wire(core.restore(before)),before);assert.equal(actor(w).wallet,1000);exact(w);tests++;
}
// Native missing reference is pure and scalar tier5 never grants station access.
{
 const w=create();assert(!budget.coverage(w).complete);assert(budget.coverage(w).unresolved.includes('native-plot-craft-cost-adapter-unconfirmed'));
 // Exercise the real policy guard; this staged witness is discarded, never credited.
 const audit=budget.audit(w);assert.equal(audit.coverage.complete,false);
 const staged=reward.stageTransaction(w.book,[],{deferReceipts:true});
 const guarded=reward.awardActivity(staged,w.config,{eventId:'native_plot_budget_guard',now:w.now,kind:'enemy',creatureTypeId:'dustling',tier:1,mode:'peaceful',
  baseMarks:100,baseXp:37,allowGear:false,participants:[{id:'owner',contribution:1}]});
 assert.equal(guarded.budgetPolicy.reason,'coverage-incomplete');assert.equal(w.budget.lastDecision.canApply,false);exact(w);
 const before=wire(w);assert.equal(core.resolveStation(w,'owner','axe').reason,'station-reference-missing');assert.deepEqual(wire(w),before);
 actor(w).timeRemainingMs=core.HOUR;const b=wire(w),failed=core.craft(w,'owner','axe');assert.equal(failed.reason,'station-reference-missing');assert.deepEqual(wire(w),b);
 const loc=helper.location(core.catalogs,'settlement'),lot=loc.cityPlan.plots.find(p=>p.open);assert(lot);plotObjectId=lot.id;plotId=plots.plotIdFor('settlement',lot.id);
 // Real native paid bid + passage of time, not a free lease or station.
 event(w,{id:'paid_bid',kind:'plotBid',agentId:'owner',locationId:'settlement',objectId:lot.id,amount:core.economy.plots.minBid});
 assert(w.activities.plots.plots[plotId].bid);for(let i=0;i<24;i++)core.step(w,{activeIds:[]});
 activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[]}});assert(plots.leaseActive(w.activities.plots.plots[plotId],w.now));
 event(w,{id:'paid_build',kind:'plotBuild',agentId:'owner',plotId,station:'tool_bench'});
 assert.equal(w.activities.plots.plots[plotId].buildingTier,1);
 const obj=helper.stationObjects(w,'settlement').find(o=>o.interactive?.plotId===plotObjectId&&o.model==='craftStationTools');assert(obj);objectId=obj.id;refs(w);
 const snap=wire(w),resolved=core.resolveStation(w,'owner','axe');assert(resolved.ok,resolved.reason);assert.deepEqual(wire(w),snap);
 assert.equal(resolved.craftMaxTier,1);assert.equal(core.resolveStation(w,'owner','axeT2').reason,'station-tier-locked');
 leaseWorld=w;exact(w);tests++;
}
// Own zero fee, foreign fee to native payout, expired/unleased fee burned exactly once.
{
 const own=leased(),quote=core.resolveStation(own,'owner','axe').quote;assert.equal(quote.fee,0);const wallet=actor(own).wallet;craft(own);assert.equal(actor(own).wallet,wallet);
 const foreign=leased(),q=core.resolveStation(foreign,'user','axe').quote,issued=core.conservation(foreign).cash.issued,burned=core.conservation(foreign).cash.burned;
 assert.equal(q.payee,'owner');const old=actor(foreign,'user').wallet;craft(foreign,'user');assert.equal(actor(foreign,'user').wallet,old-q.fee);
 assert.equal(foreign.activities.plots.payouts.owner,q.fee);assert.equal(core.conservation(foreign).cash.burned,burned);assert.equal(core.conservation(foreign).cash.issued,issued);
 const payout=actor(foreign).wallet;activities.applyHour(foreign,core,{worldActivities:{hourIndex:foreign.hour,events:[]}});assert.equal(actor(foreign).wallet,payout+q.fee);assert.equal(foreign.activities.plots.payouts.owner,undefined);exact(foreign);
 const unleased=leased();for(let i=0;i<7*24;i++)core.step(unleased,{activeIds:[]});activities.applyHour(unleased,core,{worldActivities:{hourIndex:unleased.hour,events:[]}});
 assert(!plots.leaseActive(unleased.activities.plots.plots[plotId],unleased.now));const uq=core.resolveStation(unleased,'owner','axe').quote,ub=core.conservation(unleased).cash.burned;
 assert(uq.fee>0&&!uq.payee);craft(unleased);assert.equal(core.conservation(unleased).cash.burned,ub+uq.fee);tests++;
}
// Existing scheduled paid upgrade opens actual station family only; XP stays separate.
{
 const w=leased(),before=actor(w).inventory.get('metalBarT2'),wallet=actor(w).wallet;
 const quote=building.previewUpgrade(w.activities.plots.plots[plotId],{scope:'city',typeId:'tool_bench',expectedFromTier:1});assert(quote.ok);
 event(w,{id:'paid_upgrade',kind:'plotUpgrade',agentId:'owner',plotId,expectedFromTier:1});
 assert.equal(actor(w).wallet,wallet-quote.cost.silver);assert.equal(actor(w).inventory.get('metalBarT2'),before-quote.cost.metalBarT2);
 assert.equal(core.resolveStation(w,'owner','axeT2').craftMaxTier,2);craft(w,'owner','axeT2');
 const saved=wire(w),restored=core.restore(saved);assert.deepEqual(wire(restored),saved);
 const bad=structuredClone(saved);bad.budget.manifest.unresolved=bad.budget.manifest.unresolved.filter(r=>r!=='native-plot-craft-cost-adapter-unconfirmed');assert.throws(()=>core.restore(bad));tests++;
}
// Admitted fee is consent, not automatic authorization for a higher current fee.
{
 let accepted=leased();pending(accepted,'user');const acceptedFee=core.resolveStation(accepted,'user','axe').quote.fee,acceptedWallet=actor(accepted,'user').wallet;
 accepted=core.restore(wire(accepted));core.step(accepted,{maxEvents:1});assert.equal(actor(accepted,'user').wallet,acceptedWallet-acceptedFee);
 assert.equal(accepted.activities.plots.payouts.owner,acceptedFee);assert.equal(accepted.events.filter(e=>e.kind==='craft').length,1);
 assert.equal(accepted.pendingActions.user,undefined);assert.deepEqual(wire(core.restore(wire(accepted))),wire(accepted));exact(accepted);
 let w=leased();const r=pending(w,'user'),wallet=actor(w,'user').wallet,fee=core.resolveStation(w,'user','axe').quote.fee;
 assert.equal(w.pendingActions.user.finishAt,r.finishAt);const saved=wire(w);w=core.restore(saved);assert.deepEqual(wire(w),saved);
 assert(plots.setPlotFee(w.activities.plots,core.economy.plots,plotId,'owner',.3,w.now).ok);const changed=core.resolveStation(w,'user','axe').quote.fee;assert(changed>fee);
 assert(wallet>changed);assert.equal(w.pendingActions.user.args.options.stationAdmission.fee,fee);
 const before={inventory:[...actor(w,'user').inventory],xp:actor(w,'user').xp,profession:structuredClone(actor(w,'user').professionXp),worked:actor(w,'user').workedMs};
 core.step(w,{maxEvents:1});assert.equal(actor(w,'user').wallet,wallet);assert.equal(w.pendingActions.user,undefined);assert.equal(w.activities.plots.payouts.owner,undefined);
 assert(w.events.some(e=>e.kind==='craft-refused'&&e.reason==='price-changed'));
 assert.deepEqual({inventory:[...actor(w,'user').inventory],xp:actor(w,'user').xp,profession:actor(w,'user').professionXp,worked:actor(w,'user').workedMs},before);
 assert.deepEqual(wire(core.restore(wire(w))),wire(w));exact(w);tests++;
}
// Demolished station at completion refuses without fee/output/XP; paid time remains.
{
 let w=leased();pending(w,'user');const charged=actor(w,'user').workedMs;assert(charged>0);
 event(w,{id:'paid_demolish',kind:'plotDemolish',agentId:'owner',plotId});
 const a=actor(w,'user'),before={wallet:a.wallet,inventory:[...a.inventory],xp:a.xp,profession:structuredClone(a.professionXp),workedMs:a.workedMs};
 const saved=wire(w);w=core.restore(saved);core.step(w,{maxEvents:1});
 assert.equal(w.pendingActions.user,undefined);assert(w.events.some(e=>e.kind==='craft-refused'&&e.reason==='station-plot-mismatch'));
 const after=actor(w,'user');assert.deepEqual({wallet:after.wallet,inventory:[...after.inventory],xp:after.xp,profession:after.professionXp,workedMs:after.workedMs},before);
 assert.deepEqual(wire(core.restore(wire(w))),wire(w));exact(w);tests++;
}
// A changed fee above a frozen parent allowance refuses before even spending it.
{
 const w=leased(),a=actor(w,'user'),fee=core.resolveStation(w,'user','axe').quote.fee;assert(fee>0);
 reward.noteDemand(w.book,w.config,'axe',10,w.now);reward.maintenanceProcurement(w.book,w.config,id=>core.items.get(id).basePrice,w.now);
 const offer=reward.availableOrder(w.book,w.config,'axe',core.items.get('axe').basePrice);assert(offer.qty>0);
 const started=intents.begin(a.productionIntents,{id:'production_user_1',sequence:1,itemId:'axe',qty:1,now:w.now,ownWallet:a.wallet,maxOwnCash:fee,
  deadline:w.now+core.HOUR,missingBidGraceMs:0,access:{stationAllowed:true,professionAllowed:true},
  backedBid:{kind:'procurement',id:offer.reservationId||'procurement:axe',itemId:'axe',coveredQty:offer.qty,unitPrice:offer.price,expiresAt:offer.expiresAt||null}});
 assert(started.ok,started.reason);a.productionIntents=started.state;
 core.step(w,{activeIds:['user'],maxEvents:0});w.phaseState.queue=w.phaseState.queue.filter(j=>j.agentId!=='user');
 const admitted=core.actProducer(w,'user');assert(admitted.pending,admitted.error||admitted.reason);
 const p=w.pendingActions.user;assert.equal(p.productionIntentId,'production_user_1');
 w.phaseState.queue.push({at:p.finishAt,order:++w.phaseState.order,agentId:'user',round:1000,complete:true});
 assert(plots.setPlotFee(w.activities.plots,core.economy.plots,plotId,'owner',.3,w.now).ok);
 const before={wallet:a.wallet,inventory:[...a.inventory],xp:a.xp,worked:a.workedMs};
 core.step(w,{maxEvents:1});assert(w.events.some(e=>e.kind==='craft-refused'&&e.reason==='price-changed'));
 const after=actor(w,'user');assert.deepEqual({wallet:after.wallet,inventory:[...after.inventory],xp:after.xp,worked:after.workedMs},before);assert.equal(w.pendingActions.user,undefined);
 assert.equal(after.productionIntents.active.spent,0);exact(w);tests++;
}
// Due native auction ownership is blocked until actual scheduled settlement.
{
 const w=leased();for(let i=0;i<6*24;i++)core.step(w,{activeIds:[]});
 event(w,{id:'next_paid_bid',kind:'plotBid',agentId:'user',plotId,amount:plots.minNextBid(w.activities.plots.plots[plotId],core.economy.plots)});
 for(let i=0;i<24;i++)core.step(w,{activeIds:[]});const before=wire(w);
 assert.equal(core.resolveStation(w,'user','axe').reason,'station-settlement-due');assert.deepEqual(wire(w),before);
 activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[]}});assert.equal(core.resolveStation(w,'user','axe').quote.own,true);exact(w);tests++;
}
// Late native payout publication fault aborts the whole craft; no swallowed fault.
{
 const w=leased();actor(w,'user').timeRemainingMs=core.HOUR;const old=wire(w),refs={book:w.book,activities:w.activities,owner:actor(w,'user')},credit=plots.creditPayout;
 plots.creditPayout=()=>{throw Error('native-payout-fault');};try{const r=core.craft(w,'user','axe');assert.equal(r.reason,'transaction-aborted');assert.match(r.error,/native-payout-fault/);}finally{plots.creditPayout=credit;}
 assert.deepEqual(wire(w),old);assert.equal(w.book,refs.book);assert.equal(w.activities,refs.activities);assert.equal(actor(w,'user'),refs.owner);exact(w);
 tests++; // Accepted-child fault/retry preservation is covered by the separate retry check.
}
const files=core.stationSourceFiles();assert(files.includes(path.resolve(__dirname,'../server.js')));assert(files.includes(path.resolve(__dirname,'../data/kromka/building-tiers.json')));assert(files.every(f=>fs.existsSync(f)));
// The real runner keeps young actor refs and hashes every lazy station input.
{
 const run=runner,ref={locationId:'settlement',objectId:'absent_station',plotId:plots.plotIdFor('settlement','absent_station')};
 const young=run.prepareWorld({...baseOptions,profile:'young',stationAccessMode:'native-plots',agents:[{id:'owner',role:'producer',tier:1,stationRefs:{tool_bench:ref}}]});
 assert.deepEqual(actor(young).stationRefs,{tool_bench:ref});assert.deepEqual(young.activities.plots.plots,{});exact(young);
 const hashes=run.sourceHashes({nativePlots:true});
 for(const file of files)assert.equal(hashes[path.relative(path.resolve(__dirname,'..'),file).replaceAll(path.sep,'/')],crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex'),file);
 assert.equal(run.progressionSummary(young).stationAccessMode,'native-plots');tests++;
}
console.log(`check-reward-world-native-plots: PASS (${tests} behavioral groups; native plot cost scope remains unconfirmed)`);
