'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const bootstrap=require('../src/server/reward-auction-bootstrap'),auction=require('../src/server/faction-market'),reward=require('../src/server/reward-market');
const tiers=require('../src/server/kromka-tiers');
const economyPath=process.argv.find(arg=>arg.startsWith('--economy='))?.slice(10)||path.resolve(__dirname,'../data/kromka/economy.json');
const raw=JSON.parse(fs.readFileSync(economyPath,'utf8')),config=reward.normalizeConfig(raw.rewardMarket),items=tiers.readTieredCatalogs(path.resolve(__dirname,'../data')).itemCatalog.items;
const index=new Map(items.map(row=>[row.id,row])),now=1000,DAY=24*3600000,clone=value=>Array.isArray(value)?value.map(clone):value&&typeof value==='object'?Object.assign(Object.create(Object.getPrototypeOf(value)),Object.fromEntries(Object.entries(value).map(([key,child])=>[key,clone(child)]))):value;
const record=(baseId,id)=>({id,itemRuntimeId:id,baseId,condition:100,loaded:0,weaponMods:{}});
const stage=(book,hub='settlement',at=now,make=record,cfg=config)=>bootstrap.stageAuctionSeed(book,items,cfg,hub,make,at);
const physical=book=>{const n=new Map();for(const o of Object.values(book.orders))if(o.side==='sell')n.set(o.itemId,(n.get(o.itemId)||0)+o.qty);for(const shelf of Object.values(book.shelves))for(const row of shelf.items)n.set(row.itemId,(n.get(row.itemId)||0)+row.qty);return Object.fromEntries([...n].sort(([a],[b])=>a.localeCompare(b)));};
const rows=input=>{const n=new Map();for(const row of input)n.set(row.id,(n.get(row.id)||0)+row.qty);return Object.fromEntries([...n].sort(([a],[b])=>a.localeCompare(b)));};
function legacy(){const b=auction.normalizeMarketStore();assert(bootstrap.seedAuction(b,items,config,'settlement',record,now));return b;}
function source(result){return result.sources.find(row=>row.kind==='construction');}
let groups=0,groupIndex=0;const from=Number(process.argv.find(arg=>arg.startsWith('--from='))?.slice(7)||1),only=process.argv.find(arg=>arg.startsWith('--only-group='))?.slice(13);
function group(name,fn){if(++groupIndex<from||only&&only!==String(groupIndex)&&only!==name)return;fn();groups++;}

group('legacy boolean API remains base-only and exact finite quantities',()=>{
 const b=legacy(),before=clone(b);assert.equal(bootstrap.seedAuction(b,items,config,'settlement',record,now+1),false);assert.deepEqual(b,before);
 assert.equal(b.bootstrap.constructionStarter,undefined);assert.equal(physical(b).metalBar,undefined);assert.equal(physical(b).medicine,undefined);
 assert.deepEqual(physical(b),rows(reward.bootstrapRows(items,config,'auction')));
});
group('fresh COW base+construction sources report actual added goods and current native asks',()=>{
 const original=auction.normalizeMarketStore(),before=clone(original),r=stage(original);assert(r.changed);assert.notEqual(r.book,original);assert.deepEqual(original,before);
 assert.equal(r.sources.length,2);assert.equal(source(r).sourceId,'auction-construction:settlement:t1-construction:v1');assert.deepEqual(rows(source(r).rows),{medicine:4,metalBar:5});
 assert.deepEqual(rows(r.openingRows),physical(r.book));assert.deepEqual(rows(r.sources.flatMap(row=>row.rows)),physical(r.book));assert.deepEqual(r.relistedRows,[]);
 const bars=Object.values(r.book.orders).find(o=>o.itemId==='metalBar'),medicine=Object.values(r.book.orders).find(o=>o.itemId==='medicine');assert.equal(bars.qty,5);assert.equal(bars.price,13);assert.equal(medicine.qty,4);assert.equal(medicine.price,21);
 assert.equal(index.get('metalBar').basePrice,11);assert.equal(index.get('medicine').basePrice,18);assert.equal(r.book.metrics.issued,0);assert.equal(r.book.metrics.burned,0);
 const disabled=reward.normalizeConfig({...raw.rewardMarket,bootstrap:{...raw.rewardMarket.bootstrap,constructionStarter:null}}),empty=auction.normalizeMarketStore();
 const regular=stage(empty,'settlement',now,record,disabled);assert.deepEqual(regular.book,legacy());assert.equal(regular.sources.length,1);
});
group('legacy base stock, escrow, shelf cash, receipts and unrelated heads survive one explicit source',()=>{
 const b=legacy();auction.creditShelfSilver(b,'system_bootstrap',37);auction.creditShelfSilver(b,'other',29);
 auction.creditShelfItems(b,'other',[{itemId:'ore',qty:2,condition:100}],now);
 const bid=auction.placeBuyOrder(b,{ownerCharacterId:'other_buyer',ownerName:'Other',itemId:'culinaryHerbs',qty:2,price:1,durationMs:24*3600000},auction.normalizeMarketRules(),now);assert(bid.ok,bid.error);
 b.bootstrap.unrelated={at:17};b.receipts={old:{cash:123}};b.itemFlows={opening:{ore:'123.25'},world:{ore:'33.75'}};
 const before=clone(b),r=stage(b);assert.deepEqual(b,before);assert.equal(r.sources.length,1);assert.deepEqual(rows(r.openingRows),{medicine:4,metalBar:5});assert.deepEqual(r.relistedRows,[]);
 for(const [id,order]of Object.entries(before.orders))assert.deepEqual(r.book.orders[id],order);
 for(const key of ['metrics','systemBurned','history','activity','referenceTrades','receipts','itemFlows','shelves'])assert.deepEqual(r.book[key],before[key]);
 assert.deepEqual(r.book.bootstrap.unrelated,before.bootstrap.unrelated);assert.equal(r.book.bootstrap.rewardMarket,before.bootstrap.rewardMarket);
 const seeded=auction.normalizeMarketStore(JSON.parse(JSON.stringify(r.book))),repeat=stage(seeded);assert.equal(repeat.changed,false);assert.equal(repeat.book,seeded);assert.deepEqual(repeat.openingRows,[]);
});
group('actual native system purchases burn149 and absence of bought goods never authorizes refill',()=>{
 const r=stage(auction.normalizeMarketStore());let b=r.book,wallet=149;const bag={};
 for(const sku of ['metalBar','medicine']){const order=Object.values(b.orders).find(o=>o.itemId===sku);const fill=auction.takeSellOrder(b,order.id,'buyer',order.qty,auction.normalizeMarketRules(),now);assert(fill.ok,fill.error);wallet-=fill.cost;bag[sku]=fill.qty;}
 assert.equal(wallet,0);assert.deepEqual(bag,{metalBar:5,medicine:4});assert.equal(b.systemBurned,149);assert.equal(b.metrics.burned,149);assert.equal(b.metrics.issued,0);assert.equal(b.metrics.transferred,0);
 b=auction.normalizeMarketStore(JSON.parse(JSON.stringify(b)));const before=clone(b),again=stage(b,'settlement',now+1);assert.equal(again.changed,false);assert.deepEqual(b,before);assert.equal(physical(b).metalBar,undefined);assert.equal(physical(b).medicine,undefined);
 // Unchanged reads inspect markers/shelf only, never clone or scan orders.
 const readOnly={bootstrap:clone(b.bootstrap),shelves:clone(b.shelves)};Object.defineProperty(readOnly,'orders',{enumerable:true,get(){throw Error('unchanged-book-rescan');}});
 assert.equal(stage(readOnly).book,readOnly);assert.equal(stage(readOnly).changed,false);
});
group('native expiry/relist relocates exact units and runtime records without new source or cash loss',()=>{
 let b=stage(auction.normalizeMarketStore()).book;const originalGun=Object.values(b.orders).find(o=>o.records.length);originalGun.records[0].loaded=7;originalGun.records[0].weaponMods={scope:'old-right'};
 const oldRecords=Object.values(b.orders).flatMap(o=>o.records).sort((a,b)=>a.id.localeCompare(b.id)),quantities=physical(b),later=now+31*DAY;
 auction.creditShelfSilver(b,'system_bootstrap',41);auction.expireOrders(b,undefined,later);const before=clone(b),metrics=clone(b.metrics),r=stage(b,'settlement',later,()=>{throw Error('relist-created-runtime');});
 assert(r.changed);assert.deepEqual(b,before);assert.deepEqual(r.openingRows,[]);assert.deepEqual(r.sources,[]);assert.deepEqual(rows(r.relistedRows),quantities);assert.deepEqual(physical(r.book),quantities);
 assert.deepEqual(Object.values(r.book.orders).flatMap(o=>o.records).sort((a,b)=>a.id.localeCompare(b.id)),oldRecords);assert.deepEqual(r.book.metrics,metrics);assert.equal(r.book.shelves.system_bootstrap.silver,41);
 assert.deepEqual(r.book.bootstrap,b.bootstrap);assert.equal(stage(auction.normalizeMarketStore(JSON.parse(JSON.stringify(r.book))),'settlement',later+1).changed,false);
});
group('two actual city books and model one-book source identities are independent once only',()=>{
 const ids=[];for(const hub of ['settlement','caravanCamp','world']){const r=stage(auction.normalizeMarketStore(),hub);ids.push(source(r).sourceId);assert.deepEqual(rows(source(r).rows),{medicine:4,metalBar:5});assert.equal(stage(r.book,hub).changed,false);assert.throws(()=>stage(r.book,hub==='world'?'settlement':'world'),/Conflicting/);}
 assert.equal(new Set(ids).size,3);
});
group('malformed policy/marker/SKU/price/counter rejects without publishing a partial source',()=>{
 function rejected(cfg,b=legacy(),at=now,make=record){const before=clone(b),refs={orders:b.orders,shelves:b.shelves,bootstrap:b.bootstrap};assert.throws(()=>stage(b,'settlement',at,make,cfg));assert.deepEqual(b,before);for(const key of Object.keys(refs))assert.equal(b[key],refs[key]);}
 const input=clone(raw.rewardMarket);
 for(const change of [p=>p.items.metalBar=.5,p=>p.items.metalBar=0,p=>p.items.metalBar=Infinity,p=>p.items.water=1,p=>p.items.pistol=1,p=>p.version=2,p=>p.id='../bad',p=>p.extra=true]){const value=clone(input);change(value.bootstrap.constructionStarter);rejected(reward.normalizeConfig(value));}
 const marked=stage(legacy()).book;
 for(const change of [m=>m.items.metalBar=4,m=>m.sourceId='other',m=>m.policyHash='0'.repeat(64),m=>m.at=-1,m=>m.version=2,m=>m.extra=true]){const b=clone(marked);change(b.bootstrap.constructionStarter);rejected(config,b);}
 const conflict=clone(input);conflict.bootstrap.constructionStarter.items.metalBar=6;rejected(reward.normalizeConfig(conflict),marked);
 const count=legacy();count.counter=Number.MAX_SAFE_INTEGER;rejected(config,count);
 const unknown=legacy();auction.creditShelfItems(unknown,'system_bootstrap',[{itemId:'missing_saved_sku',qty:1}],now);rejected(config,unknown);
 const missing=legacy();auction.creditShelfItems(missing,'system_bootstrap',[{itemId:'pistol',qty:1,records:[]}],now);rejected(config,missing);
 const partial=auction.normalizeMarketStore(),before=clone(partial);let calls=0;assert.throws(()=>stage(partial,'settlement',now,(...args)=>{if(++calls===3)throw Error('factory-partial-fault');return record(...args);}),/factory-partial-fault/);assert(calls>=3);assert.deepEqual(partial,before);
});
group('actual reward item-flow COW joins adoption; rejected staged source retry records exactly once',()=>{
 const original=legacy(),baseRows=Object.values(original.orders).map(o=>({id:o.itemId,qty:o.qty}));
 const book=reward.attachCatalog(reward.normalizeState({},config,now),items);reward.recordItemFlow(book,config,{opening:baseRows},now);
 book.itemFlows.rates.medicine={supply:7,demand:2,supplySamples:3,demandSamples:4,sampledAt:now};
 const w={auction:original,book},before={auction:clone(original),book:JSON.parse(JSON.stringify(book))},refs={...w};
 function joint(fault){const proposed=stage(w.auction),staged=reward.stageTransaction(w.book,[]);if(proposed.openingRows.length)reward.recordItemFlow(staged,config,{opening:proposed.openingRows},now);if(fault)throw Error('joint-before-adoption');w.auction=proposed.book;w.book=reward.commitTransaction(staged);return proposed;}
 assert.throws(()=>joint(true),/joint-before-adoption/);assert.equal(w.auction,refs.auction);assert.equal(w.book,refs.book);assert.deepEqual(w.auction,before.auction);assert.deepEqual(JSON.parse(JSON.stringify(w.book)),before.book);
 const r=joint(false);assert.deepEqual(rows(r.openingRows),{medicine:4,metalBar:5});assert.equal(w.book.itemFlows.byItem.metalBar.opening,5);assert.equal(w.book.itemFlows.byItem.medicine.opening,4);assert.deepEqual(w.book.itemFlows.rates.medicine,before.book.itemFlows.rates.medicine);
 const heads=clone(w.book.itemFlows),again=joint(false);assert.equal(again.changed,false);assert.deepEqual(w.book.itemFlows,heads);
 for(const [sku,qty]of Object.entries(physical(w.auction)))assert.equal(w.book.itemFlows.byItem[sku].opening,qty);
});
group('malformed fast-path containers, unsafe catalog price/value and order collision fail pure',()=>{
 const original=stage(legacy()).book;
 function rejects(book,catalog=items,cfg=config,at=now){const before=clone(book),refs={orders:book.orders,shelves:book.shelves,bootstrap:book.bootstrap};assert.throws(()=>bootstrap.stageAuctionSeed(book,catalog,cfg,'settlement',record,at));assert.deepEqual(book,before);for(const key of Object.keys(refs))assert.equal(book[key],refs[key]);}
 for(const key of ['bootstrap','shelves']){const b=clone(original);b[key]=[];rejects(b);}
 const inherited=clone(original);inherited.bootstrap=Object.create({rewardMarket:now,constructionStarter:clone(original.bootstrap.constructionStarter)});rejects(inherited);
 const malformed=clone(original);malformed.shelves.system_bootstrap=[];rejects(malformed);
 const badPrice=items.map(item=>item.id==='metalBar'?{...item,basePrice:NaN}:item);rejects(legacy(),badPrice);
 const unsafe=clone(raw.rewardMarket);unsafe.bootstrap.constructionStarter.items.metalBar=Number.MAX_SAFE_INTEGER;rejects(legacy(),items,reward.normalizeConfig(unsafe));
 const collided=legacy();collided.orders[`seed_settlement_${collided.counter+1}`]={...Object.values(collided.orders)[0],id:`seed_settlement_${collided.counter+1}`};rejects(collided);
 rejects(legacy(),items,config,Number.MAX_SAFE_INTEGER);
 const repeated=stage(original);assert.equal(repeated.changed,false);assert.equal(repeated.book,original);
});
group('read-only declared source helper returns fresh validated rows without emission',()=>{
 const before=clone(config),a=bootstrap.constructionStarterRows(items,config),b=bootstrap.constructionStarterRows(items,config,'settlement');
 assert.deepEqual(rows(a),{medicine:4,metalBar:5});assert.deepEqual(a,b);assert.notEqual(a,b);assert.notEqual(a[0],b[0]);
 a[0].qty=999;a.push({id:'ore',qty:9});assert.deepEqual(rows(bootstrap.constructionStarterRows(items,config)),{medicine:4,metalBar:5});assert.deepEqual(config,before);
 const unknown=clone(raw.rewardMarket);unknown.bootstrap.constructionStarter.items.missing_sku=1;assert.throws(()=>bootstrap.constructionStarterRows(items,reward.normalizeConfig(unknown)),/Unsupported/);
 const disabled=reward.normalizeConfig({...raw.rewardMarket,bootstrap:{...raw.rewardMarket.bootstrap,constructionStarter:null}});assert.deepEqual(bootstrap.constructionStarterRows(items,disabled),[]);
 assert.throws(()=>bootstrap.constructionStarterRows(items,config,'../invalid'),/identity/);
});
console.log(`check-native-construction-bootstrap: PASS (${groups} behavioral groups; staged source9 per book, buyer burn149)`);
