'use strict';
process.env.NODE_ENV='test';process.env.KROMKA_TEST_TRAVEL='1';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const h=require('./check-combat-runtime'),walk=require('./lib/zone-walk');
const catalogue=require('../src/server/kromka-tiers').readTieredCatalogs(path.resolve('data')).itemCatalog;
const items=new Map(catalogue.items.map(i=>[i.id,i]));
const cities=['caravanCamp','relayStation','scrapTown','secondHaven','settlement','sluiceCity'];
const folder=path.resolve('../FOnline-work-runtime/auction-review');let account;
(async()=>{try{
 fs.mkdirSync(folder,{recursive:true});await h.startServer();assert.equal((await h.request('/health')).statusCode,200);
 account=await h.registerAccount('auctionaudit',Date.now().toString(36));await h.connectAndJoin(account);h.closeSocket(account);await h.stopServer();
 const users=JSON.parse(fs.readFileSync(path.join(h.DATA_DIR,'users.json'))),saveFile=path.join(h.DATA_DIR,'saves.json'),saves=JSON.parse(fs.readFileSync(saveFile));
 const state=saves.characters[users.users[account.login].id][account.characterId].state;state.kromkaOnboarding={version:2,phase:'complete',tutorialCompleted:true,missionCompleted:true};fs.writeFileSync(saveFile,JSON.stringify(saves));
 await h.startServer();await h.connectAndJoin(account);let first;const report=[];
 for(const city of cities){
  const loc=walk.cityDefinition(city),npc=loc.objects.find(o=>o.entity?.service==='auction');assert(npc,city+': auctioneer missing');let reply;
  for(const [dx,dz] of [[1.4,1.4],[0,0],[-1.4,-1.4],[2,0],[-2,0],[0,2],[0,-2]]){
   const travel=await h.socketAck(account.socket,'qaTravel',{to:city,x:npc.position.x+dx,z:npc.position.z+dz});assert(travel.ok,city+': cannot reach city');
   reply=await h.socketAck(account.socket,'auctionAction',{action:'state'});if(reply.ok)break;
  }
  assert(reply?.ok,city+': '+reply?.error);const market=reply.auction;assert.equal(market.marketId,city);
  const ids=market.items.map(i=>i.itemId).sort();assert(ids.length>500);if(first)assert.deepEqual(ids,first,city+': catalogue differs');else first=ids;
  for(const row of market.items){assert(items.has(row.itemId),city+': unknown SKU');const asks=market.orders.filter(o=>o.side==='sell'&&o.itemId===row.itemId);if(asks.length){assert.equal(row.sellPrice,Math.min(...asks.map(o=>o.price)));assert.equal(row.sellQty,asks.reduce((n,o)=>n+o.qty,0));}}
  for(const o of market.orders){assert(Number.isSafeInteger(o.price)&&o.price>0&&o.qty>0);if(o.ownerName==='Стартовый запас')assert.equal(o.price,Math.max(1,Math.ceil(items.get(o.itemId).basePrice*1.15)));}
  fs.writeFileSync(path.join(folder,'live-state-'+city+'.json'),JSON.stringify(market,null,2));
  report.push({city,catalogue:ids.length,orders:market.orders.length,tax:market.taxPct,setupFee:market.setupFeePct});
 }
 fs.writeFileSync(path.join(folder,'network.json'),JSON.stringify({status:'PASS',health:200,socketIO:true,cities:report},null,2));console.log(JSON.stringify({status:'PASS',cities:report}));
}finally{if(account)h.closeSocket(account);await h.stopServer();}})().catch(e=>{console.error(e.stack);process.exitCode=1;});
