'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const core=require('./reward-world-model'),helper=require('./reward-world-station-plots'),runner=require('./analyze-reward-world');
const plots=require('../src/server/crafting-plots'),activities=require('./reward-world-activities');
const reward=require('../src/server/reward-market'),budget=require('./reward-world-budget'),intents=require('./reward-world-intents');
const {createProgressionAdapter}=require('./reward-world-progression');
const wire=w=>JSON.parse(JSON.stringify(core.snapshot(w))),actor=(w,id='user')=>w.agents.get(id);
const options={profile:'established',sourceMode:'authored',resourceLocationIds:['settlement'],seedProfile:'none',budgetMode:'native',
 clockMode:'event-only',strategyMode:'maintained',progressionMode:'native',intentMode:'persistent',stationAccessMode:'native-plots',premiumShare:0};
const rocket=core.recipes.get('rocketAmmo'),plasma=core.recipes.get('plasmaRifleT1');
assert.equal(rocket.inputs.silver,4);assert.equal(plasma.inputs.silver,10);
const allInputs=[...new Set([rocket,plasma].flatMap(r=>Object.keys(r.inputs)).filter(id=>id!=='silver'))];
function exact(w){const c=core.conservation(w);assert.equal(c.cash.difference,0);assert.equal(c.items.difference,0);assert.equal(c.runtimeInstances.duplicates,0);
 for(const a of w.agents.values())assert(!a.inventory.has('silver'),'No physical account money');return c;}
function acceptedEvent(w,input){const result=activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[{hour:w.hour,...input}]}}).events[0];
 assert(result.ok,result.reason||result.error);exact(w);return result;}
const setup=core.createWorld({...options,agents:[
 {id:'landlord',role:'producer',tier:1,wallet:100000,professionTier:1,inventory:[{id:'metalBar',qty:10},{id:'chemicals',qty:6},{id:'electronics',qty:8}]},
 {id:'user',role:'producer',tier:1,wallet:100000,professionTier:1,inventory:[]},
 {id:'supplier',role:'producer',tier:1,wallet:100000,professionTier:1,inventory:allInputs.map(id=>({id,qty:150}))}]});
const lots=helper.location(core.catalogs,'settlement').cityPlan.plots.filter(row=>row.open).slice(0,2);assert.equal(lots.length,2);
const refs={};
for(const [index,station]of ['ammo_bench','energy_bench'].entries()){
 const lot=lots[index],plotId=plots.plotIdFor('settlement',lot.id);
 acceptedEvent(setup,{id:`money_paid_bid_${index}`,kind:'plotBid',agentId:'landlord',locationId:'settlement',objectId:lot.id,amount:core.economy.plots.minBid});
 refs[station]={locationId:'settlement',plotId};
}
for(let hour=0;hour<24;hour++)core.step(setup,{activeIds:[]});
activities.applyHour(setup,core,{worldActivities:{hourIndex:setup.hour,events:[]}});
for(const [index,station]of ['ammo_bench','energy_bench'].entries()){
 const ref=refs[station];acceptedEvent(setup,{id:`money_paid_build_${index}`,kind:'plotBuild',agentId:'landlord',plotId:ref.plotId,station});
 const object=helper.stationObjects(setup,'settlement').find(row=>row.interactive?.plotId===lots[index].id&&row.model===(station==='ammo_bench'?'craftStationAmmo':'craftStationEnergy'));
 assert(object);ref.objectId=object.id;
}
for(const a of setup.agents.values())a.stationRefs=structuredClone(refs);
// Ingredient entitlement is acquired through the actual native auction, not a
// fake basis packet or physical silver opening row. Supplier stock is finite.
for(const owner of ['landlord','user'])for(const sku of allInputs){
 const n=40,price=core.items.get(sku).basePrice;
 assert(core.list(setup,'supplier',sku,n,price).ok,`Native input listing ${sku}`);
 const bought=core.buyAuction(setup,owner,sku,n);assert(bought.ok,bought.reason);assert.equal(bought.qty,n);assert.equal(bought.paid,n*price);
}
exact(setup);const prepared=wire(setup);assert.deepEqual(wire(core.restore(prepared)),prepared);
function fresh(){return core.restore(prepared);}
function ownerBasis(w,id){const shard=crypto.createHash('sha256').update(id).digest('hex').slice(0,2);return w.book.budgetTelemetry.selfProvisionShards[shard][id];}
function basisValue(w,owner,sku){const row=ownerBasis(w,owner).goods[JSON.stringify(['bag',sku])];assert(row);assert(row.lots.every(l=>l.cashBasisMicros!==null));return row.lots.reduce((n,l)=>n+l.cashBasisMicros,0);}
const beforeHashes=runner.sourceHashes({nativePlots:true}),groups=[];
function pass(name,details={}){groups.push({name,...details});console.log(`PASS ${groups.length}: ${name}`);}
function cost(w,id,sku,batches=1){const r=core.recipes.get(sku),resolved=core.resolveStation(w,id,sku);assert(resolved.ok,resolved.reason);const q=resolved.quote;return{material:r.inputs.silver*batches,fee:q.fee*batches,total:(r.inputs.silver+q.fee)*batches,q};}
function craftProof(w,id,sku,batches=1){
 actor(w,id).timeRemainingMs=core.HOUR;const r=core.recipes.get(sku),c=cost(w,id,sku,batches),before=wire(w),a=actor(w,id),cash=exact(w).cash;
 const head=w.budget.cashHeads[id],sequence=w.budget.operationSequence,oldBook=w.book,oldTelemetry=structuredClone(w.book.budgetTelemetry),previous=new Map(a.inventory);
 const result=core.craft(w,id,sku,{batches});assert(result.ok,result.reason||result.error);assert.equal(actor(w,id).wallet,a.wallet); // stable canonical actor
 assert.equal(result.materialMarks,c.material);assert.equal(result.fee,c.fee);assert.equal(result.cashCost,c.total);
 assert.equal(actor(w,id).wallet,before.agents.find(row=>row.id===id).wallet-c.total);
 assert(!result.returned.some(([itemId])=>itemId==='silver'));assert.equal(w.book.itemFlows.byItem.silver,undefined);
 const afterCash=exact(w).cash;assert.equal(afterCash.issued,cash.issued);
 assert.equal(afterCash.burned-cash.burned,c.material+(c.q.payee?0:c.fee));
 assert.equal(w.cash.externalBurned-before.cash.externalBurned,c.material);
 assert.equal(w.activities.extraBurned,before.activities.extraBurned,'Material money is not duplicated in activity ledger');
 assert.equal(w.budget.cashHeads[id],head+1);assert.equal(w.budget.operationSequence,sequence+1);
 assert.deepEqual(oldBook.budgetTelemetry,oldTelemetry,'Accepted COW book evidence remains immutable');
 let inputValue=0;for(const [input,n]of Object.entries(r.inputs))if(input!=='silver'){
  const consumed=(previous.get(input)||0)-(actor(w,id).inventory.get(input)||0);
  assert.equal(consumed,n*batches-(new Map(result.returned).get(input)||0));inputValue+=consumed*core.items.get(input).basePrice;
 }
 assert.equal(basisValue(w,id,sku),(inputValue+c.total)*1e6,'Cash material+station fee enter actual output basis once');
 const event=w.events.findLast(e=>e.kind==='craft'&&e.agentId===id);assert.equal(event.materialMarks,c.material);assert.equal(event.cashCost,c.total);
 assert(!budget.coverage(w).complete);assert(budget.coverage(w).unresolved.includes('native-plot-craft-cost-adapter-unconfirmed'));
 return {result,c,before,inputValue};
}
// Own fee0 still burns authored material marks. Foreign fee transfers only F.
{
 const w=fresh(),{c,result}=craftProof(w,'landlord','rocketAmmo',2);assert(c.q.own);assert.equal(c.fee,0);assert.equal(c.material,8);
 const value=basisValue(w,'landlord','rocketAmmo');assert(core.consumeItems(w,'landlord',[{id:'rocketAmmo',qty:result.qty}],'actual-use').ok);
 assert.equal(ownerBasis(w,'landlord').pending.cashBasisMicros,value);assert.equal(ownerBasis(w,'landlord').pending.knownQty,result.qty);exact(w);
 pass('own station monetary materials retained and actual used basis once',{material:c.material,fee:c.fee});
}
{
 const w=fresh(),old=w.activities.plots.payouts.landlord||0,{c}=craftProof(w,'user','rocketAmmo',2);assert.equal(c.q.payee,'landlord');assert(c.fee>0);
 assert.equal(w.activities.plots.payouts.landlord-old,c.fee);assert.equal(w.activities.plots.metrics.transferred-prepared.activities.plots.metrics.transferred,c.fee);
 pass('foreign station separates material burn and landlord payout',{material:c.material,fee:c.fee});
}
{
 const w=fresh();for(let hour=0;hour<7*24;hour++)core.step(w,{activeIds:[]});
 activities.applyHour(w,core,{worldActivities:{hourIndex:w.hour,events:[]}});
 const {c}=craftProof(w,'user','rocketAmmo',2);assert(!c.q.leased);assert(!c.q.payee);assert(c.fee>0);
 assert.equal(w.activities.plots.payouts.landlord,undefined);pass('unleased station burns material marks plus native fee',{material:c.material,fee:c.fee});
}
{
 const w=fresh(),oldXp=structuredClone(actor(w).professionXp),{result}=craftProof(w,'user','plasmaRifleT1');
 const p=createProgressionAdapter({tierConfig:core.catalogs.config,items:core.catalogs.itemCatalog.items,recipes:core.catalogs.recipeCatalog.recipes,harvestXp:core.runtime.harvestXp});
 const packet=p.craft({professionXp:oldXp,recipeId:plasma.id,requirementsByBatch:[plasma.inputs]});
 assert.deepEqual(actor(w).professionXp,packet.nextProfessionXp);assert.equal(result.materialMarks,10);
 assert.deepEqual(p.craft({professionXp:oldXp,recipeId:plasma.id,requirementsByBatch:[Object.fromEntries(Object.entries(plasma.inputs).filter(([id])=>id!=='silver'))]}),packet);
 pass('second authored recipe and native XP exclude monetary material units');
}
{
 const w=fresh(),c=cost(w,'user','rocketAmmo');assert(core.burn(w,'user',actor(w).wallet-(c.total-1),'fixture-real-wallet-spend').ok);
 actor(w).timeRemainingMs=core.HOUR;const before=wire(w),r=core.craft(w,'user','rocketAmmo');assert.equal(r.reason,'insufficient-personal-cash');assert(r.nativePlotRefusal);
 assert.deepEqual(wire(w),before);exact(w);pass('combined wallet preflight refuses with no material or output mutation');
}
function startParent(w,cap){
 reward.noteDemand(w.book,w.config,'rocketAmmo',40,w.now);reward.maintenanceProcurement(w.book,w.config,id=>core.items.get(id).basePrice,w.now);
 const offer=reward.availableOrder(w.book,w.config,'rocketAmmo',core.items.get('rocketAmmo').basePrice);assert(offer.qty>0,'Actual funded native procurement parent');
 const a=actor(w),r=intents.begin(a.productionIntents,{id:'money_parent_1',sequence:1,itemId:'rocketAmmo',qty:1,now:w.now,ownWallet:a.wallet,maxOwnCash:cap,
  deadline:w.now+core.HOUR,missingBidGraceMs:0,access:{stationAllowed:true,professionAllowed:true},
  backedBid:{kind:'procurement',id:offer.reservationId||'procurement:rocketAmmo',itemId:'rocketAmmo',coveredQty:offer.qty,unitPrice:offer.price,expiresAt:offer.expiresAt||null}});
 assert(r.ok,r.reason);a.productionIntents=r.state;
}
function phase(w){core.step(w,{activeIds:['user'],maxEvents:0});w.phaseState.queue=[];actor(w).timeRemainingMs=core.HOUR;}
function queue(w,r){assert(r.pending,r.reason||r.error);const p=w.pendingActions.user;w.phaseState.queue.push({at:p.finishAt,order:++w.phaseState.order,agentId:'user',round:1000,complete:true});return p;}
{
 const w=fresh(),c=cost(w,'user','rocketAmmo');startParent(w,c.total-1);actor(w).timeRemainingMs=core.HOUR;
 const before=wire(w),r=core.actProducer(w,'user');assert.equal(r.reason,'production-intent-cash-cap');assert(!w.pendingActions.user);
 for(const key of ['wallet','inventory','conditions','xp','professionXp','workedMs','timeRemainingMs'])assert.deepEqual(wire(w).agents.find(a=>a.id==='user')[key],before.agents.find(a=>a.id==='user')[key]);
 assert.equal(actor(w).productionIntents.active.spent,0);exact(w);pass('producer combined cap includes both material and station fee before admission');
}
{
 let w=fresh();const c=cost(w,'user','rocketAmmo');startParent(w,c.total);phase(w);
 const r=core.actProducer(w,'user'),p=queue(w,r),before=wire(w);assert.equal(p.productionIntentId,'money_parent_1');assert.equal(actor(w).productionIntents.active.spent,0);
 w=core.restore(before);assert.deepEqual(wire(w),before);const charge=actor(w).workedMs;core.step(w,{maxEvents:1});
 assert.equal(actor(w).wallet,before.agents.find(a=>a.id==='user').wallet-c.total);assert.equal(actor(w).productionIntents.active.spent,c.total);
 assert.equal(actor(w).workedMs,charge);assert.equal(w.pendingActions.user,undefined);
 assert.equal(w.events.filter(e=>e.kind==='production-cost'&&e.intentId==='money_parent_1').reduce((n,e)=>n+e.amount,0),c.total);
 assert.deepEqual(wire(core.restore(wire(w))),wire(w));exact(w);pass('recursive producer skips physical silver and pending restart charges total once');
}
for(const reason of ['wallet','cap']){
 let w=fresh(),c=cost(w,'user','rocketAmmo');if(reason==='cap')startParent(w,c.total);phase(w);
 const admitted=reason==='cap'?core.actProducer(w,'user'):core.craft(w,'user','rocketAmmo');const p=queue(w,admitted);
 if(reason==='wallet')assert(core.burn(w,'user',actor(w).wallet-(c.total-1),'fixture-real-late-wallet-spend').ok);
 else {
  // Exercise the actual core cost API with its admitted parent context. This
  // independent accepted one-mark debit consumes allowance before completion.
  w.phaseState.completing=p;try{assert(core.burn(w,'user',1,'fixture-real-parent-spend').ok);}finally{delete w.phaseState.completing;}
 }
 const before=wire(w),a=before.agents.find(a=>a.id==='user');w=core.restore(before);core.step(w,{maxEvents:1});
 assert.equal(w.pendingActions.user,undefined);assert.equal(w.events.filter(e=>e.kind==='craft').length,0);
 assert(w.events.some(e=>e.kind==='craft-refused'&&e.reason===(reason==='wallet'?'insufficient-personal-cash':'production-intent-cash-cap')));
 const after=wire(w).agents.find(a=>a.id==='user');for(const key of ['wallet','inventory','conditions','xp','professionXp','workedMs','timeRemainingMs'])assert.deepEqual(after[key],a[key]);
 assert.deepEqual(w.activities.plots,before.activities.plots);assert.deepEqual(wire(core.restore(wire(w))),wire(w));exact(w);
 pass(`late combined ${reason} refusal retains prepaid time and accepted earlier debit`);
}
{
 const w=fresh();phase(w);const p=queue(w,core.craft(w,'user','rocketAmmo')),before=wire(w);
 const clean=core.restore(before);core.step(clean,{maxEvents:1});
 const refs={book:w.book,budget:w.budget,activities:w.activities,actor:actor(w),phase:w.phaseState,child:w.pendingActions.user,job:w.phaseState.queue[0]},native=plots.creditPayout;
 let called=false;plots.creditPayout=(...args)=>{called=true;assert(args[2]>0);throw Error('money-material-then-native-payout-fault');};
 try{assert.throws(()=>core.step(w,{maxEvents:1}),/Prevalidated pending action failed: transaction-aborted/);}finally{plots.creditPayout=native;}
 assert(called);const expected=structuredClone(before);expected.now=p.finishAt;assert.deepEqual(wire(w),expected);
 for(const [key,value]of Object.entries(refs))assert.equal(key==='actor'?actor(w):key==='child'?w.pendingActions.user:key==='job'?w.phaseState.queue[0]:key==='phase'?w.phaseState:w[key],value);
 const retry=core.restore(wire(w));core.step(retry,{maxEvents:1});assert.deepEqual(wire(retry),wire(clean));exact(retry);
 assert.equal(retry.events.filter(e=>e.kind==='craft').length,1);pass('late native payout fault rolls back material burn and all sidecars; retry exact');
}
{
 // Absent and explicit declared use current code; normalize only that option.
 // These checks prove ordinary axe success and the unchanged missing physical
 // ingredient refusal for a monetary recipe outside opt-in native plots.
 for(const sku of ['axe','rocketAmmo']){
  const r=core.recipes.get(sku),input={...options,agents:[{id:'user',role:'producer',tier:1,wallet:1000,professionTier:1,
   inventory:Object.entries(r.inputs).filter(([id])=>id!=='silver').map(([id,qty])=>({id,qty:qty*3}))}]};
  delete input.stationAccessMode;
  const implicit=core.createWorld(input),declared=core.createWorld({...input,stationAccessMode:'declared'});
  const normalized=w=>{const saved=wire(w);delete saved.options.stationAccessMode;return saved;};
  assert.deepEqual(normalized(implicit),normalized(declared));
  actor(implicit).timeRemainingMs=core.HOUR;actor(declared).timeRemainingMs=core.HOUR;
  const before=normalized(implicit),a=core.craft(implicit,'user',sku),b=core.craft(declared,'user',sku);
  assert.deepEqual(a,b);
  if(sku==='axe'){
   assert(a.ok,a.reason||a.error);assert.equal(actor(implicit).inventory.get('axe'),a.qty);
   assert.equal(actor(implicit).wallet,before.agents.find(row=>row.id==='user').wallet-a.fee);
  }else{
   assert.equal(a.ok,false);assert.equal(a.reason,'insufficient-personal-items');
   assert.deepEqual(normalized(implicit),before);
  }
  assert.deepEqual(normalized(implicit),normalized(declared));exact(implicit);exact(declared);
 }
 pass('absent and declared preserve current success and monetary missing-items refusal');
}
assert.deepEqual(runner.sourceHashes({nativePlots:true}),beforeHashes);
console.log(JSON.stringify({status:'pass',groups:groups.length,cashItemGaps:0,nativeBudgetCertified:false}));
