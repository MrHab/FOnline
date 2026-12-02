'use strict';
// Evidence capabilities for the named native plot adapter. They never own cash
// or items, and JSON snapshots/receipts cannot recreate a live capability.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const plots=require('../src/server/crafting-plots'),building=require('../src/server/building-tiers');
const sourceGuard=require('./reward-world-source-guard');
const VERSION=1,MICRO=1000000,ROOT=path.resolve(__dirname,'..');
const activityKinds=new Set(['plotBid','plotBuild','plotUpgrade','plotDemolish','plotFee','plotPayout','settlement']);
const capabilities=new WeakMap(),activityFrames=new WeakSet(),runtimeCache=new WeakMap();
const clone=value=>structuredClone(value),hash=value=>crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const stations=()=>require('./reward-world-station-plots'),activities=()=>require('./reward-world-activities');
const enabled=w=>w.options?.plotBudgetMode==='native';
function whole(n,label='quantity'){if(!Number.isSafeInteger(n)||n<0)throw new Error(`Invalid plot capability ${label}`);return n;}
function add(a,b){return whole(whole(a)+whole(b),'total');}
function same(a,b,label){assert.deepStrictEqual(a,b,`Native plot capability mismatch: ${label}`);}
function actorOf(w,a){const actor=w.agents.get(typeof a==='string'?a:a?.id);if(!actor||typeof a==='object'&&actor!==a)throw Error('Noncanonical plot capability actor');return actor;}
function validateOptions(w){
 if(w.options?.plotBudgetMode!==undefined&&!['legacy','native'].includes(w.options.plotBudgetMode))throw Error('Invalid plot budget mode');
 if(!enabled(w))return false;
 if(w.options.sourceMode!=='authored'||w.options.budgetMode!=='native'||w.options.stationAccessMode!=='native-plots'||w.options.progressionMode!=='native')throw Error('Native plot capability requires authored/native-budget/native-plots/native-progression');
 const hub=w.options.budgetMarketHubLocationId;
 if(typeof hub!=='string'||!stations().cityIds(w.catalogs).includes(hub)||!stations().budgetLocation(w,hub))throw Error('Native plot capability requires an explicit enabled city hub');
 return true;
}
function sourceFiles(w){
 const files=['tools/reward-world-plot-budget.js','tools/reward-world-activities.js','tools/reward-world-station-plots.js','tools/reward-world-model.js',
  'tools/reward-world-budget-operations.js','tools/reward-world-budget.js','tools/reward-world-source-guard.js','tools/reward-world-runtime.js','server.js','src/server/crafting-plots.js',
  'src/server/building-tiers.js','src/server/economic-item-flows.js','src/server/kromka-tiers.js','data/kromka/building-tiers.json','data/kromka/economy.json',
  'data/kromka/items.json','data/kromka/field-recipes.json','data/kromka/tiers.json','data/kromka/apocalypse-weapons.json','data/kromka/culinary.json'];
 if(w?.options?.budgetMarketHubLocationId)files.push(`data/locations/${w.options.budgetMarketHubLocationId}.json`);
 return files.map(file=>file==='tools/reward-world-plot-budget.js'&&module.exports.candidateSourceFile?module.exports.candidateSourceFile:path.join(ROOT,file)).sort();
}
function descriptor(w){
 validateOptions(w);if(!enabled(w))return null;
 const files=sourceFiles(w);
 // Physical pinned scopes cannot borrow a canonical hash for an aliased candidate.
 if(module.exports.candidateSourceFile&&sourceGuard.lookup([])!==null)throw Error('Pinned plot descriptor does not support candidate source aliases');
 const pinned=sourceGuard.lookup(files.map(file=>path.relative(ROOT,file).replaceAll(path.sep,'/')).sort((a,b)=>a.localeCompare(b)));
 const sourceHashes=pinned??Object.fromEntries(files.map(file=>[file===module.exports.candidateSourceFile?'tools/reward-world-plot-budget.js':path.relative(ROOT,file).replaceAll(path.sep,'/'),crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex')]).sort(([a],[b])=>a.localeCompare(b)));
 const body={version:VERSION,scope:'exercised-cohorts/native-plots',payoutVersion:1,hubLocationId:w.options.budgetMarketHubLocationId,operations:['craft',...activityKinds].sort(),sourceHashes};
 return Object.freeze({...body,operations:Object.freeze(body.operations),sourceHashes:Object.freeze(sourceHashes),descriptorHash:hash(body)});
}
function actorRow(a){return {wallet:whole(a.wallet,'wallet'),inventory:[...a.inventory].sort(([a],[b])=>a.localeCompare(b)),conditions:clone([...a.conditions].sort(([a],[b])=>a.localeCompare(b)))};}
function heads(w){return {cash:{issued:w.cash.externalIssued,burned:w.cash.externalBurned,transferred:w.cash.externalTransferred},
 book:clone(w.book.metrics),treasury:w.book.treasury,supplyReserve:clone(w.book.supplyReserve),stock:clone(w.book.stock),auction:clone(w.auction)};}
function flowHeads(w){return clone(w.book.itemFlows.byItem);}
function otherCustody(s){return clone({pending:s.pending,bases:s.bases,groups:s.groups,artifacts:s.artifacts,completions:s.completions,clanStore:s.clanStore});}
function current(w,allActors=false){return {plots:clone(w.activities.plots),extraIssued:w.activities.extraIssued,extraBurned:w.activities.extraBurned,
 monetary:clone(w.activities.monetary),itemCustody:clone(w.activities.itemCustody),other:otherCustody(w.activities),heads:heads(w),flows:flowHeads(w),
 instanceSequence:w.instanceSequence,actors:allActors?Object.fromEntries([...w.agents].map(([id,a])=>[id,actorRow(a)])):null};}
function requireFrame(w,cap,kind){const entry=capabilities.get(cap);if(!entry||entry.world!==w||entry.kind!==kind||entry.used)throw Error('Untrusted, restored or consumed plot capability');return entry;}
function ensureHub(w,snapshot){for(const p of Object.values(snapshot.plots.plots)){
 const loc=stations().budgetLocation(w,p.locationId);
 if(!loc||p.id!==plots.plotIdFor(p.locationId,p.objectId))throw Error('Plot capability cannot cover an unknown/private plot identity');
 const planned=(loc.cityPlan?.plots||[]).some(row=>row.id===p.objectId&&row.open);
 const object=(loc.objects||[]).find(row=>(row.interactive?.plotId||row.id)===p.objectId);
 const station=p.station||object?.craftingStation||object?.interactive?.station;
 if(!planned&&(!object||!w.economy.plots.stationCosts[station]||!stations().matchesStation(w.catalogs,object,station)))
  throw Error('Plot capability cannot cover a missing native object');
 }}
function refundReady(p){
 if(p.station&&p.stationOwner&&p.stationCost){
  if(!Object.hasOwn(p,'stationRefund')||p.stationRefund.invalid||(p.stationUpgradeRefunds||[]).some(r=>r.invalid))throw Error('Unresolved legacy plot compensation cannot be certified');
  whole(plots.stationRefundValue(p),'frozen compensation');
 }
}
function online(w,id){const a=w.agents.get(id);return !!a&&a.active===true&&Array.isArray(w.phaseState?.activeIds)&&w.phaseState.activeIds.includes(id);}
function payoutRoom(w,a){
 const cap=w.items.get('silver')?.stackLimit;whole(cap,'authored currency cap');if(!cap)throw Error('Missing authored currency cap');
 return Math.max(0,Math.min(cap,Number.MAX_SAFE_INTEGER)-whole(a.wallet,'payout wallet'));
}
function expectedPayout(w,expected,id){
 if(!online(w,id))return 0;
 const a=expected.actors[id],live=actorOf(w,id);if(!a)throw Error('Missing payout owner snapshot');
 // Use the expected wallet for repeated targeted legs in the same frame.
 const amount=plots.takePayout(expected.plots,id,payoutRoom(w,{...live,wallet:a.wallet}));
 a.wallet=add(a.wallet,amount);return amount;
}
function settleExpected(w,expected){
 for(const p of Object.values(expected.plots.plots))if(p.bid&&p.auctionEndsAt<=w.now)refundReady(p);
 plots.settleCraftingPlots(expected.plots,w.economy.plots,w.now); // no price callback/refreeze
 // Native periodic settlement only creates liabilities. Delivery requires a
 // specific online fee/refund recipient or an explicit payout trigger.
}
function findPlot(w,expected,event){
 if(event.plotId)return expected.plots.plots[event.plotId];
 const loc=stations().budgetLocation(w,event.locationId);if(!loc)throw Error('Unavailable native plot hub');
 if((loc.cityPlan?.plots||[]).some(p=>p.id===event.objectId&&p.open))return plots.ensurePlot(expected.plots,w.economy.plots,{locationId:loc.id,objectId:event.objectId,station:''});
 const object=(loc.objects||[]).find(o=>o.id===event.objectId),station=object?.craftingStation||object?.interactive?.station||'';
 if(!object||!w.economy.plots.stationCosts[station])return null;
 return plots.ensurePlot(expected.plots,w.economy.plots,{locationId:loc.id,objectId:object.id,station:''});
}
function materialCost(w,expected,id,cost){
 const a=expected.actors[id];if(!a)throw Error('Missing plot cost actor');const inv=new Map(a.inventory);
 for(const [sku,n]of Object.entries(cost)){whole(n,'material cost');if(sku==='silver'){if(a.wallet<n)throw Error('Unaffordable expected plot cost');a.wallet-=n;expected.extraBurned=add(expected.extraBurned,n);continue;}
  if(w.items.get(sku)?.conditionMode!=='none'||(inv.get(sku)||0)<n)throw Error('Unsupported or unavailable native plot material');
  const left=inv.get(sku)-n;if(left)inv.set(sku,left);else inv.delete(sku);
  const row=expected.flows[sku]||Object.fromEntries(['opening','world','crafted','recycled','consumed','destroyed','systemConsumed'].map(k=>[k,0]));
  expected.flows[sku]={...row,consumed:add(row.consumed,n)};
 }a.inventory=[...inv].sort(([a],[b])=>a.localeCompare(b));
}
function expectedActivity(w,before,event,kind){
 const e=clone(before);if(kind==='settlement'){settleExpected(w,e);return e;}
 const a=e.actors[event.agentId];if(!a)throw Error('Unknown plot activity actor');
 if(kind==='plotPayout'){
  const actor=actorOf(w,event.agentId);
  if(!online(w,actor.id)||actor.dead||!(actor.hp>0)||!stations().budgetLocation(w,event.locationId))throw Error('Unavailable targeted plot payout caller/location');
  expectedPayout(w,e,actor.id);return e;
 }
 const p=findPlot(w,e,event);if(!p)throw Error('Unknown authored plot');
 if(!stations().budgetLocation(w,p.locationId))throw Error('Unavailable native public plot city');
 const person={characterId:event.agentId,name:event.agentId},priceOf=id=>w.items.get(id)?.basePrice||0;
 if(kind==='plotBid'){
  if(a.wallet<event.amount)throw Error('Unaffordable plot bid');const result=plots.placePlotBid(e.plots,w.economy.plots,p.id,person,event.amount,w.now);if(!result.ok)throw Error(result.error);
  a.wallet-=event.amount;if(result.refunded)expectedPayout(w,e,result.refunded.characterId);
 }else{
  if(!plots.leaseActive(p,w.now)||p.lessee.characterId!==event.agentId)throw Error('Unavailable plot lease');
  if(kind==='plotBuild'){
   const cost=plots.stationBuildCost(w.economy.plots,event.station);if(p.station||!cost)throw Error('Unavailable station build');materialCost(w,e,event.agentId,cost);
   Object.assign(p,{station:event.station,stationOwner:person,stationCost:clone(cost)},building.normalizeBuildingState({}));
   plots.freezeStationRefund(p,w.economy.plots,priceOf,`build:${event.id}`);
  }else if(kind==='plotUpgrade'){
   refundReady(p);const quote=building.previewUpgrade(p,{scope:'city',typeId:p.station,expectedFromTier:event.expectedFromTier});if(!quote.ok)throw Error(quote.reason);
   const applied=plots.applyStationUpgrade(p,quote,{paidCost:quote.cost,config:w.economy.plots,priceOf,generation:`upgrade:${event.id}`,payer:person});if(!applied.ok)throw Error(applied.reason);
   materialCost(w,e,event.agentId,quote.cost);e.plots.plots[p.id]=applied.next;
  }else if(kind==='plotDemolish'){
   if(p.stationOwner?.characterId!==event.agentId)throw Error('Unavailable station owner');refundReady(p);
   plots.creditPayout(e.plots,event.agentId,plots.stationRefundValue(p),{kind:'issued'});
   p.station='';p.stationOwner=null;p.stationCost=null;delete p.stationRefund;delete p.stationUpgradeRefunds;
  }else if(kind==='plotFee'){
   const result=plots.setPlotFee(e.plots,w.economy.plots,p.id,event.agentId,event.feePct,w.now);if(!result.ok)throw Error(result.error);
  }else throw Error('Unsupported native plot operation');
 }
 // Production's successful plot-action reply can claim its own backlog. This
 // does not run a second lease settlement or claim an unrelated actor.
 expectedPayout(w,e,event.agentId);return e;
}
function aggregateExpected(w,e){const s=clone(w.activities);s.plots=e.plots;s.extraIssued=e.extraIssued;s.extraBurned=e.extraBurned;
 const derived=activities().snapshot({activities:s});e.monetary=derived.monetary;e.itemCustody=derived.itemCustody;return e;}
function beginActivity(w,spec){
 validateOptions(w);if(!enabled(w))return null;if(!activityFrames.has(w)||!activityKinds.has(spec?.kind))throw Error('Plot activity requires a private native frame');
 const before=current(w,true);ensureHub(w,before);
 const replay=spec.kind!=='plotPayout'&&spec.event&&Object.hasOwn(w.activities.receipts,`event:${spec.event.id}`);
 // All native previews run on disposable copies BEFORE the actual invocation.
 // Missing frozen legacy liability therefore cannot trigger a current-price freeze.
 const expected=replay?clone(before):aggregateExpected(w,expectedActivity(w,before,spec.event,spec.kind));
 const cap=Object.freeze({});capabilities.set(cap,{kind:'activity',world:w,at:w.now,spec:clone(spec),before,expected,replay,used:false,status:'pending'});return cap;
}
function commitActivity(w,cap,result){
 const e=requireFrame(w,cap,'activity');if(!activityFrames.has(w)||w.now!==e.at)throw Error('Changed plot activity frame/clock');
 if(result?.ok===false){e.used=true;e.status='refused';return cap;}
 const after=current(w,true);
 if(result?.replay||e.replay){if(!result?.replay)throw Error('Changed native plot replay');same(after,e.before,'replayed plot event');e.used=true;e.status='replay';return cap;}
 same(after,e.expected,'actual plot activity legs');e.used=true;e.status='accepted';return cap;
}
function runActivity(w,spec,mutate){
 if(!enabled(w))return mutate();if(activityFrames.has(w))throw Error('Nested plot activity frame');
 activityFrames.add(w);try{const cap=beginActivity(w,spec);return require('./reward-world-budget-operations').plotActivity(w,cap,()=>{
  const result=mutate();commitActivity(w,cap,result);return result;
 });}finally{activityFrames.delete(w);}
}
function assertParent(w,cap){
 const e=capabilities.get(cap);
 if(!e||e.world!==w||e.used||e.status!=='pending'||e.at!==w.now||!['craft','activity'].includes(e.kind)
  ||e.kind==='craft'&&!stations().active(w)||e.kind==='activity'&&!activityFrames.has(w))throw Error('Untrusted plot payout parent');
 return true;
}
function beginPayout(w,parent,spec){
 assertParent(w,parent);const e=capabilities.get(parent),id=spec.payeeId;
 if(typeof id!=='string'||!id)throw Error('Invalid plot payout payee');
 let allowed=false;
 if(e.kind==='craft')allowed=spec.trigger==='craft-fee'&&spec.payerId===e.actorId&&e.resolved?.quote.payee===id&&e.resolved.quote.fee*e.batches>0;
 if(e.kind==='activity'){
  const event=e.spec.event;
  if(spec.trigger==='plot-reply')allowed=event?.agentId===id&&spec.payerId===event.agentId&&e.spec.kind!=='settlement';
  if(spec.trigger==='outbid-refund'&&e.spec.kind==='plotBid'){
   const p=e.before.plots.plots[event.plotId||plots.plotIdFor(event.locationId,event.objectId)];
   allowed=spec.payerId===event.agentId&&p?.bid?.characterId===id&&id!==event.agentId;
  }
 }
 if(!allowed)throw Error('Unconfirmed targeted plot payout trigger');
 e.deliveries||=new Set();const key=JSON.stringify([spec.trigger,id]);if(e.deliveries.has(key))throw Error('Plot payout trigger already used');e.deliveries.add(key);
 const before=current(w,true),expected=clone(before),amount=expectedPayout(w,expected,id);aggregateExpected(w,expected);
 const cap=Object.freeze({});capabilities.set(cap,{kind:'payout',world:w,parent,spec:clone(spec),at:w.now,before,expected,amount,
  payee:amount?actorOf(w,id):null,online:online(w,id),used:false,status:'pending'});return cap;
}
function payoutActor(w,cap,parent){const e=requireFrame(w,cap,'payout');assertParent(w,e.parent);if(e.parent!==parent)throw Error('Changed payout parent');return e.payee;}
function commitPayout(w,cap,result){
 const e=requireFrame(w,cap,'payout');assertParent(w,e.parent);
 if(w.now!==e.at||online(w,e.spec.payeeId)!==e.online||result?.ok!==true||result.amount!==e.amount)throw Error('Changed plot payout delivery');
 same(current(w,true),e.expected,'targeted native payout legs');e.used=true;e.status='accepted';return cap;
}
function deliverPayout(w,spec,api){
 const operations=require('./reward-world-budget-operations'),cap=beginPayout(w,operations.plotParentCapability(w),spec),e=capabilities.get(cap);
 return operations.payout(w,cap,()=>{
  if(!e.amount)return {ok:true,amount:0};
  const amount=plots.takePayout(w.activities.plots,spec.payeeId,payoutRoom(w,e.payee));
  if(amount!==e.amount)throw Error('Prevalidated plot payout changed');
  const credited=api.credit(w,e.payee,amount,{kind:'transfer',id:'plot-payout',from:'world-activities'});
  if(credited?.ok!==true)throw Error(`Plot payout wallet credit rejected: ${credited?.reason||'unknown'}`);
  activities().snapshot(w);return {ok:true,amount};
 });
}
function runtime(w){if(!runtimeCache.has(w.catalogs)){
 const raw=JSON.parse(fs.readFileSync(path.join(ROOT,'data/kromka/economy.json')));runtimeCache.set(w.catalogs,require('./reward-world-runtime').createRuntime(w.catalogs,w.economy,raw));
 }return runtimeCache.get(w.catalogs);}
function beginCraft(w,owner,{operationToken,itemId,batches=1}={}){
 validateOptions(w);if(!enabled(w))return null;if(!stations().active(w)||!operationToken||typeof operationToken!=='object')throw Error('Craft capability requires native COW frame and generic operation token');
 const a=actorOf(w,owner),recipe=w.recipes.get(itemId);whole(batches,'batches');if(!batches)throw Error('Empty craft capability batch');
 const resolved=recipe?stations().resolve(w,a,recipe):null,before=current(w,true),cap=Object.freeze({});ensureHub(w,before);
 capabilities.set(cap,{kind:'craft',world:w,actor:a,actorId:a.id,operationToken,itemId,batches,recipe:clone(recipe),resolved:clone(resolved),
  before,actorBefore:actorRow(a),at:w.now,used:false,status:'pending'});return cap;
}
function unchangedCraft(w,e){const before=clone(e.before),after=current(w,true);same(after,before,'unchanged craft heads');same(actorRow(actorOf(w,e.actorId)),e.actorBefore,'unchanged craft owner');}
function commitCraft(w,cap,result){
 const e=requireFrame(w,cap,'craft');if(e.status!=='pending')throw Error('Craft capability already committed');if(!stations().active(w)||w.now!==e.at||actorOf(w,e.actorId)!==e.actor)throw Error('Changed native craft frame/actor/clock');
 if(result?.ok===false||result?.replay){unchangedCraft(w,e);e.used=true;e.status=result.pending?'pending':'refused';return cap;}
 if(!e.recipe||!e.resolved?.ok||!stations().budgetLocation(w,e.resolved.locationId))throw Error('Unproved native craft access');
 const currentStation=stations().resolve(w,e.actor,e.recipe);if(!currentStation.ok||currentStation.quote.fee!==e.resolved.quote.fee||currentStation.plotId!==e.resolved.plotId)throw Error('Changed native craft quote');
 const r=runtime(w),outputQty=whole(r.outputQty(e.recipe,e.actor.profile)*e.batches,'craft output'),condition=r.outputCondition(e.itemId,e.actor.profile);
 const M=whole((e.recipe.inputs.silver||0)*e.batches,'material marks'),F=whole(e.resolved.quote.fee*e.batches,'station fee'),cost=add(M,F);
 const expected=clone(e.before),expectedActor=clone(e.actorBefore),inventory=new Map(expectedActor.inventory),returned=new Map();
 for(const row of result.returned||[]){if(!Array.isArray(row)||row.length!==2||returned.has(row[0]))throw Error('Invalid native material return');returned.set(row[0],whole(row[1],'return'));}
 const rate=plots.plotReturnRate(w.economy.plots,e.resolved.locationId,e.recipe.station,false,e.resolved.specialized),inputs=[];
 for(const [id,n]of Object.entries(e.recipe.inputs))if(id!=='silver'){
  if(w.items.get(id)?.conditionMode!=='none')throw Error('Conditioned craft input is not certified');const gross=whole(n*e.batches,'gross material'),back=returned.get(id)||0;
  const minimum=Math.floor(n*rate)*e.batches,maximum=(Math.floor(n*rate)+(n*rate%1?1:0))*e.batches;
  if(back<minimum||back>maximum||back>gross)throw Error('Native material return outside bounds');returned.delete(id);
  const net=gross-back,left=(inventory.get(id)||0)-net;if(left<0)throw Error('Missing observed native material');if(left)inventory.set(id,left);else inventory.delete(id);
  if(net)inputs.push({id,qty:net,slot:'bag'});
  const previous=expected.flows[id]||Object.fromEntries(['opening','world','crafted','recycled','consumed','destroyed','systemConsumed'].map(k=>[k,0]));
  if(net)expected.flows[id]={...previous,consumed:add(previous.consumed,net)};
 }
 if(returned.size)throw Error('Unexpected native returned item');inventory.set(e.itemId,add(inventory.get(e.itemId)||0,outputQty));
 expectedActor.wallet-=cost;expectedActor.inventory=[...inventory].sort(([a],[b])=>a.localeCompare(b));
 const conditions=new Map(expectedActor.conditions),lots=conditions.get(e.itemId)||[],mode=w.items.get(e.itemId).conditionMode;
 if(mode!=='none')for(let i=0;i<outputQty;i++){
  if(mode==='runtime'){const id=`ui_world_${++expected.instanceSequence}`;lots.push({qty:1,c:condition,record:{id,itemRuntimeId:id,baseId:e.itemId,condition,weaponMods:{}}});}
  else{const last=lots.at(-1);if(last&&last.c===condition&&!last.record)last.qty++;else lots.push({qty:1,c:condition});}
 }
 if(mode!=='none')conditions.set(e.itemId,lots);expectedActor.conditions=[...conditions].sort(([a],[b])=>a.localeCompare(b));
 const output=expected.flows[e.itemId]||Object.fromEntries(['opening','world','crafted','recycled','consumed','destroyed','systemConsumed'].map(k=>[k,0]));expected.flows[e.itemId]={...output,crafted:add(output.crafted,outputQty)};
 expected.heads.cash.burned=add(expected.heads.cash.burned,M);
 if(F){const p=expected.plots.plots[e.resolved.plotId];if(e.resolved.quote.payee){plots.creditPayout(expected.plots,e.resolved.quote.payee,F);p.earned=add(p.earned,F);}else plots.recordUnleasedCraftFee(expected.plots,F);}
 expected.actors[e.actorId]=expectedActor;
 if(F&&e.resolved.quote.payee)expectedPayout(w,expected,e.resolved.quote.payee);
 aggregateExpected(w,expected);same(current(w,true),expected,'actual native craft heads/fee legs/receiver');same(actorRow(e.actor),expectedActor,'actual native craft owner');
 e.status='accepted';e.evidence=Object.freeze({basisAction:{kind:'craft',inputs,output:{id:e.itemId,qty:outputQty,slot:'bag'},cashFeeMicros:whole(cost*MICRO,'paid basis')},
  source:'native-plot-cost',scope:'modeled-native-plot-operation',materialMarks:M,stationFee:F});return cap;
}
function cancelCraft(w,cap){const e=requireFrame(w,cap,'craft');if(e.status!=='pending')throw Error('Craft capability already committed');unchangedCraft(w,e);e.used=true;e.status='canceled';}
function takeCraftEvidence(w,cap,operationToken,owner){const e=requireFrame(w,cap,'craft'),a=actorOf(w,owner);
 if(e.status!=='accepted'||e.operationToken!==operationToken||e.actor!==a||!stations().active(w))throw Error('Untrusted craft evidence consumer');
 e.used=true;return clone(e.evidence);
}
module.exports={VERSION,enabled,validateOptions,descriptor,sourceFiles,beginCraft,commitCraft,cancelCraft,takeCraftEvidence,
 beginActivity,commitActivity,runActivity,assertParent,beginPayout,payoutActor,commitPayout,deliverPayout,
 isSupportedActivity:kind=>activityKinds.has(kind),candidateSourceFile:null};
