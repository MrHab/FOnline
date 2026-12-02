'use strict';
const assert=require('node:assert/strict');
const core=require('./reward-world-model');
const sources=require('./reward-world-sources');
const bootstrap=require('../src/server/reward-auction-bootstrap');
function run(){
 const graph=sources.graph();
 const rows=Object.values(graph.sources).filter(row=>row.id.startsWith('bootstrap:construction:'));
 const expected=bootstrap.constructionStarterRows(core.catalogs.itemCatalog.items,core.economy.blackMarket,'world');
 assert.deepEqual(rows.flatMap(row=>row.yieldRows),expected);
 assert.equal(rows.length,2);
 for(const row of rows){
  assert.equal(row.kind,'bootstrap');assert.equal(row.classification,'finiteBootstrap');
  const target=graph.byItem[row.yieldRows[0].id];
  assert(target.roots.finiteBootstrap.includes(row.id));
  assert(!target.roots.renewableEnabled.includes(row.id));
 }
 const options={sourceMode:'authored',resourceLocationIds:[],seedProfile:'finite',population:1,premiumShare:0};
 const world=core.createWorld(options);
 for(const row of expected)assert.equal(Object.values(world.auction.orders).filter(order=>order.itemId===row.id).reduce((n,order)=>n+order.qty,0),row.qty);
 const before=core.snapshot(world);const restored=core.restore(JSON.parse(JSON.stringify(before)));
 assert.deepEqual(core.snapshot(restored),before);
 const identity=world.auction.bootstrap.constructionStarter.sourceId;
 const replay=bootstrap.stageAuctionSeed(world.auction,core.catalogs.itemCatalog.items,world.config,'world',()=>{throw Error('Unexpected record recreation');},world.now);
 assert.equal(replay.changed,false);assert.deepEqual(replay.openingRows,[]);
 assert.equal(restored.auction.bootstrap.constructionStarter.sourceId,identity);
 for(const candidate of [world,restored]){
  const reconciled=core.conservation(candidate);
  assert.equal(reconciled.cash.difference,0);assert.equal(reconciled.items.difference,0);assert.equal(reconciled.runtimeInstances.duplicates,0);
 }
 const none=core.createWorld({...options,seedProfile:'none'});
 assert.equal(none.auction.bootstrap?.constructionStarter,undefined);
 assert.equal(Object.values(none.auction.orders).length,0);
 console.log('PASS: finite construction source graph, one-book issuance, exact restart, no reseeding, none profile, conservation');
}
if(require.main===module)run();module.exports={run};
