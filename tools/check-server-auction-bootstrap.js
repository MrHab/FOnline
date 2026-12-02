'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const reward=require('../src/server/reward-market'),auction=require('../src/server/faction-market'),cities=require('../src/server/city-auctions');
const bootstrap=require('../src/server/reward-auction-bootstrap'),retiredMaterialsMigration=require('../src/server/retired-materials-migration');
const {loadWorldEconomy}=require('../src/server/world-economy'),tiers=require('../src/server/kromka-tiers');
const arg=(key,fallback)=>process.argv.find(v=>v.startsWith('--'+key+'='))?.slice(key.length+3)||fallback;
const source=fs.readFileSync(arg('server',path.resolve(__dirname,'../server.js')),'utf8');
const economy=loadWorldEconomy(arg('economy',path.resolve(__dirname,'../data/kromka/economy.json')));
const items=tiers.readTieredCatalogs(path.resolve(__dirname,'../data')).itemCatalog.items;
const copy=value=>JSON.parse(JSON.stringify(value)),DAY=24*3600000,opening=b=>Object.fromEntries(Object.entries(b.itemFlows.byItem).filter(([,v])=>v.opening).map(([id,v])=>[id,v.opening]));
const quantities=rows=>{const out={};for(const row of rows)out[row.id]=(out[row.id]||0)+row.qty;return Object.fromEntries(Object.entries(out).sort(([a],[b])=>a.localeCompare(b)));};
const physical=book=>quantities(Object.values(book.orders).filter(o=>o.side==='sell').map(o=>({id:o.itemId,qty:o.qty})).concat(Object.values(book.shelves).flatMap(s=>s.items.map(r=>({id:r.itemId,qty:r.qty})))));
const difference=(next,prior)=>Object.fromEntries(Object.entries(next).map(([id,qty])=>[id,qty-(prior[id]||0)]).filter(([,qty])=>qty).sort(([a],[b])=>a.localeCompare(b)));
const record=(baseId,id)=>({id,itemRuntimeId:id,baseId,condition:100,loaded:0,weaponMods:{}});
function production(name){const a=source.indexOf('function '+name+'('),b=source.indexOf('\n}',a);assert(a>=0&&b>a,name);return source.slice(a,b+2);}
function fixture({saved,blackMarket=true,cityAuctions=true,initialize=true}={}){
 const clock={now:1000000},state=saved||{},normalized=new WeakSet(),calls={scheduled:0,recorded:0,committed:0,store:0};
 const market={...reward},cfg={...economy,worldModel:{...economy.worldModel,blackMarket,cityAuctions}};
 class TestDate extends Date{static now(){return clock.now;}}
 const context=vm.createContext({console,Object,Number,String,Array,Map,Set,WeakSet,Math,Date:TestDate,JSON,
   savesDb:state,WORLD_ECONOMY:cfg,KROMKA_ITEM_CATALOG:{items},SERVER_BLACK_MARKET_NORMALIZED:normalized,
   BLACK_MARKET_VERSION:reward.VERSION,normalizeBlackMarketState:reward.normalizeState,
   normalizeCityMarkets:cities.normalizeCityMarkets,cityBook:cities.cityBook,normalizeMarketStore:auction.normalizeMarketStore,
   marketExpireOrders:auction.expireOrders,rewardMarket:market,seedRewardAuction:bootstrap.seedAuction,
   stageRewardAuctionSeed:bootstrap.stageAuctionSeed,retiredMaterialsMigration,SERVER_WEAPONS:{},
   sanitizeServerWeaponRuntimeRecord:input=>record(input.baseId,input.id),
   serverRewardBudgetPolicyReady:false,scheduleServerPublicEventPersist:()=>{calls.scheduled++;}});
 vm.runInContext('let serverBlackMarketDirty=false;'+['serverCityMarkets','serverBlackMarketStore','serverMarkBlackMarketDirty','serverAuctionStore'].map(production).join('\n'),context);
 const currentRecord=reward.recordItemFlow,currentCommit=reward.commitTransaction;
 market.recordItemFlow=(...args)=>{calls.recorded++;return currentRecord(...args);};
 market.commitTransaction=(...args)=>{calls.committed++;return currentCommit(...args);};
 if(initialize&&blackMarket)context.serverBlackMarketStore(clock.now);
 calls.scheduled=0;calls.recorded=0;calls.committed=0;
 return {clock,state,calls,normalized,market,context,get:hub=>context.serverAuctionStore(hub||'settlement'),
   dirty:()=>vm.runInContext('serverBlackMarketDirty',context),reset(){calls.scheduled=0;calls.recorded=0;calls.committed=0;vm.runInContext('serverBlackMarketDirty=false',context);}};
}
let passed=0,index=0;const only=arg('only-group',''),from=Number(arg('from','1'));
function group(name,fn){index++;if(index<from||only&&only!==String(index)&&only!==name)return;fn();passed++;console.log('PASS '+index+' '+name);}
group('fresh actual auction source and opening flow are adopted together once',()=>{
 const f=fixture(),current=f.state.blackMarket,prior=opening(current),money=copy(current.metrics);
 const live=cities.cityBook(f.context.serverCityMarkets(),'settlement'),book=f.get();assert.equal(book,live);
 assert.notEqual(f.state.blackMarket,current);assert(f.normalized.has(f.state.blackMarket));assert(f.dirty());assert.equal(f.calls.scheduled,1);
 assert.deepEqual(difference(opening(f.state.blackMarket),prior),physical(book));
 assert.equal(physical(book).metalBar,5);assert.equal(physical(book).medicine,4);assert.equal(book.bootstrap.constructionStarter.sourceId,'auction-construction:settlement:t1-construction:v1');
 assert.deepEqual(f.state.blackMarket.metrics,money);assert.equal(book.metrics.issued,0);assert.equal(book.metrics.burned,0);
 f.reset();const state=f.state.blackMarket,snapshot=copy(f.state);assert.equal(f.get(),book);assert.equal(f.state.blackMarket,state);assert.deepEqual(copy(f.state),snapshot);assert.equal(f.calls.recorded,0);assert.equal(f.calls.committed,0);assert.equal(f.calls.scheduled,0);assert.equal(f.dirty(),false);
});
group('legacy city gains only actual starter rows and restart does not infer missing inventory',()=>{
 const f=fixture(),b=cities.cityBook(f.context.serverCityMarkets(),'settlement');bootstrap.seedAuction(b,items,economy.blackMarket,'settlement',record,f.clock.now);
 auction.creditShelfSilver(b,'system_bootstrap',37);auction.creditShelfSilver(b,'other',19);
 const current=f.state.blackMarket;reward.recordItemFlow(current,economy.blackMarket,{opening:[{id:'metalBar',qty:17}]},f.clock.now);current.itemFlows.rates.metalBar={supply:2,demand:3,supplySamples:4,demandSamples:5,sampledAt:f.clock.now};
 const oldOrders=copy(b.orders),metrics=copy(b.metrics),rates=copy(current.itemFlows.rates),prior=opening(current),book=f.get();
 assert.deepEqual(difference(opening(f.state.blackMarket),prior),{medicine:4,metalBar:5});for(const[id,o]of Object.entries(oldOrders))assert.deepEqual(copy(book.orders[id]),o);
 assert.deepEqual(copy(book.metrics),metrics);assert.deepEqual(copy(f.state.blackMarket.itemFlows.rates.metalBar),rates.metalBar);assert.equal(book.shelves.system_bootstrap.silver,37);assert.equal(book.shelves.other.silver,19);
 for(const sku of ['metalBar','medicine']){const order=Object.values(book.orders).find(o=>o.itemId===sku),fill=auction.takeSellOrder(book,order.id,'buyer',order.qty,economy.auctions.rules,f.clock.now);assert(fill.ok);}
 const saved=copy(f.state),restarted=fixture({saved}),before=copy(restarted.state);restarted.get();assert.deepEqual(copy(restarted.state),before);assert.equal(physical(restarted.get()).metalBar,undefined);assert.equal(physical(restarted.get()).medicine,undefined);assert.equal(restarted.calls.recorded,0);assert.equal(restarted.calls.scheduled,0);
});
group('actual item-flow overflow and late preparation faults leave source and flow unadopted',()=>{
 const f=fixture(),book=cities.cityBook(f.context.serverCityMarkets(),'settlement'),current=f.state.blackMarket;
 reward.recordItemFlow(current,economy.blackMarket,{opening:[{id:'metalBar',qty:Number.MAX_SAFE_INTEGER}]},f.clock.now);
 const old=copy(f.state),orders=book.orders,marker=book.bootstrap,flow=current.itemFlows;f.reset();
 assert.throws(()=>f.get(),/safe integer range/);assert.equal(f.state.blackMarket,current);assert.equal(current.itemFlows,flow);assert.equal(book.orders,orders);assert.equal(book.bootstrap,marker);assert.deepEqual(copy(f.state),old);assert.equal(f.calls.scheduled,0);assert.equal(f.dirty(),false);
 // A prepared flow that throws after the real mutation must still be private.
 current.itemFlows.byItem.metalBar.opening=0;for(const bucket of Object.values(current.itemFlows.hours))if(bucket.metalBar)bucket.metalBar.opening=0;
 const before=copy(f.state),actual=f.market.recordItemFlow;f.market.recordItemFlow=(...args)=>{actual(...args);throw Error('after-itemflow-preparation');};
 assert.throws(()=>f.get(),/after-itemflow-preparation/);assert.equal(f.state.blackMarket,current);assert.equal(current.itemFlows,flow);assert.deepEqual(copy(f.state),before);assert.equal(f.calls.scheduled,0);assert.equal(f.dirty(),false);f.market.recordItemFlow=actual;
 const commit=f.market.commitTransaction;f.market.commitTransaction=(...args)=>{commit(...args);throw Error('after-flow-commit-preparation');};
 assert.throws(()=>f.get(),/after-flow-commit-preparation/);assert.deepEqual(copy(f.state),before);assert.equal(f.state.blackMarket,current);assert.equal(f.calls.scheduled,0);assert.equal(f.dirty(),false);f.market.commitTransaction=commit;
 f.get();assert.equal(f.state.blackMarket.itemFlows.byItem.metalBar.opening,5);assert.equal(f.state.blackMarket.itemFlows.byItem.medicine.opening,4);assert.equal(f.calls.scheduled,1);const accepted=copy(f.state);f.reset();f.get();assert.deepEqual(copy(f.state),accepted);assert.equal(f.calls.recorded,0);
});
group('native expiry relists physical goods without duplicate opening or shelf-money loss',()=>{
 const f=fixture(),book=f.get(),flow=f.state.blackMarket,head=copy(flow.itemFlows),goods=physical(book);
 const gun=Object.values(book.orders).find(o=>o.records.length);assert(gun);gun.records[0].loaded=7;gun.records[0].weaponMods={scope:'held-instance-right'};
 const held=copy(Object.values(book.orders).flatMap(o=>o.records).sort((a,b)=>a.id.localeCompare(b.id)));auction.creditShelfSilver(book,'system_bootstrap',41);f.clock.now+=31*DAY;f.reset();
 f.get();assert.equal(f.state.blackMarket,flow);assert.deepEqual(copy(flow.itemFlows),head);assert.deepEqual(physical(book),goods);assert.equal(book.shelves.system_bootstrap.silver,41);assert.deepEqual(copy(Object.values(book.orders).flatMap(o=>o.records).sort((a,b)=>a.id.localeCompare(b.id))),held);assert.equal(f.calls.recorded,0);assert.equal(f.calls.committed,0);assert.equal(f.calls.scheduled,1);assert.equal(f.dirty(),false);
});
group('disabled shared reward branch remains legacy base-only and does not touch flow book',()=>{
 const f=fixture({blackMarket:false}),book=f.get();assert.equal(book.bootstrap.constructionStarter,undefined);assert.equal(f.state.blackMarket,undefined);assert.deepEqual(physical(book),quantities(reward.bootstrapRows(items,economy.blackMarket,'auction')));assert.equal(physical(book).metalBar,undefined);assert.equal(physical(book).medicine,undefined);assert.equal(f.calls.recorded,0);assert.equal(f.calls.scheduled,1);
 const old=fixture({cityAuctions:false}),flow=old.state.blackMarket,empty=old.get();assert.equal(empty,old.state.market);assert.equal(old.state.blackMarket,flow);assert.equal(empty.bootstrap?.constructionStarter,undefined);assert.equal(old.calls.scheduled,0);
});
console.log('check-server-auction-bootstrap: PASS ('+passed+' groups; actual extracted serverAuctionStore + native auction/reward modules)');
module.exports={groups:passed};
