#!/usr/bin/env node
'use strict';
const assert=require('node:assert/strict');
const core=require('./reward-world-model');
const orders=require('./reward-world-player-orders');
const budget=require('./reward-world-budget');
const operations=require('./reward-world-budget-operations');
const market=require('../src/server/faction-market');
const cities=require('../src/server/city-auctions');
const activities=require('./reward-world-activities');
const clone=value=>structuredClone(value), wire=world=>JSON.parse(JSON.stringify(core.snapshot(world)));
const adapter=orders.createAdapter(), HOUR=core.HOUR;
let cases=0;
function fixture({buyer=1000,maker=100,premium=false,resident=0,ammo=20,records=[]}={}) {
  return core.createWorld({budgetMode:'native',sourceMode:'legacy-v3',strategyMode:'maintained',seedProfile:'none',nodesPerFamilyTier:0,
    agents:[{id:'hunter',tier:1,role:'hunter',premium:false,mode:'peaceful',species:'dustling',wallet:buyer,
      inventory:[{id:'pistol',qty:1,records:[{id:'personal_A',itemRuntimeId:'personal_A',baseId:'pistol',condition:40,
        loaded:2,weaponMods:{barrel:'kept'}}]},{id:'medkit',qty:1},{id:'repairKit',qty:1}]},
    {id:'maker',tier:1,role:'producer',premium,wallet:maker,inventory:[{id:'ammo9',qty:ammo,records}],
      profile:{residentBonuses:{commonTradePricePct:resident}}}]});
}
const a=(w,id='hunter')=>w.agents.get(id);
const meta=w=>w.activities.playerOrders;
const req=(w,id,label)=>({requestId:label,sequence:(meta(w).owners[id]?.head.sequence||0)+1});
function need(w,{targetQty=3,unitPrice=40,durationMs=24*HOUR,itemId='ammo9',...extra}={}) {
  return adapter.noteNeed(w,'hunter',{hubId:'settlement',itemId,consumerId:'next_hunt_1',consumerSequence:1,
    targetQty,unitPrice,durationMs,...extra});
}
function post(w,n=3,p=40) {
  assert(need(w,{targetQty:n,unitPrice:p}).ok);
  const quote=adapter.quoteBid(w,'hunter','ammo9'); assert(quote.ok,quote.reason);
  const request=req(w,'hunter','place_1'), result=adapter.placeBid(w,'hunter',quote,request);
  assert(result.ok,result.error||result.reason); return {quote,request,result};
}
function exact(w) {
  const c=core.conservation(w); assert.equal(c.cash.difference,0); assert.equal(c.items.difference,0);
  assert.equal(c.runtimeInstances.duplicates,0); assert.equal(budget.audit(w).audit.gap,0); return c;
}
function nativeRules(w,owner) {
  const agent=a(w,owner); return cities.rulesForSeller(w.economy.auctions,{premium:agent.premium,
    residentPct:Math.min(.2,agent.profile.residentBonuses.commonTradePricePct||0)});
}
function basis(w) {
  return Object.values(w.book.budgetTelemetry.selfProvisionShards).flatMap(Object.values).find(row=>row.ownerKey==='hunter');
}

// 1. Real collateral, setup fee, native limits and no future-money borrowing.
{
  const w=fixture({buyer:122}); assert(need(w).ok);
  const before=wire(w), refs={book:w.book,owner:a(w),budget:w.budget};
  assert.equal(adapter.quoteBid(w,'hunter','ammo9').reason,'insufficient-personal-cash');
  assert.deepEqual(wire(w),before); assert.equal(w.book,refs.book); assert.equal(a(w),refs.owner); assert.equal(w.budget,refs.budget);
  const enough=fixture({buyer:123}), accepted=post(enough);
  assert.equal(a(enough).wallet,0); assert.equal(accepted.result.escrow,120); assert.equal(accepted.result.setupFee,3);
  assert.equal(accepted.result.spent,0); assert.equal(enough.auction.metrics.issued,0); assert.equal(enough.auction.metrics.burned,3);
  assert.equal(enough.auction.orders[accepted.result.orderId].escrow,120);
  assert.equal(a(enough).inventory.get('ammo9')||0,0); assert.equal(market.shelfFor(enough.auction,'hunter').items.length,0);
  const borrowed=adapter.noteNeed(enough,'maker',{hubId:'settlement',itemId:'medkit',consumerId:'later_sale',consumerSequence:1,
    targetQty:1,unitPrice:1,durationMs:24*HOUR,maxOwnCash:101});
  assert.equal(borrowed.reason,'own-cash-cap-unfunded');
  const cap=fixture(); assert(need(cap,{maxOwnCash:100}).ok);
  const partialQuote=adapter.quoteBid(cap,'hunter','ammo9',{qty:2}); assert(partialQuote.ok);
  assert(adapter.placeBid(cap,'hunter',partialQuote,req(cap,'hunter','capped_place')).ok);
  assert(adapter.fulfillBid(cap,'maker',adapter.producerBids(cap,'maker','ammo9')[0],2,req(cap,'maker','capped_fill')).ok);
  assert(adapter.claim(cap,'hunter',req(cap,'hunter','capped_claim')).ok);
  assert.equal(a(cap).wallet,918); assert.equal(meta(cap).owners.hunter.needs.ammo9.actualDebited,82);
  assert.equal(adapter.quoteBid(cap,'hunter','ammo9').reason,'insufficient-personal-cash',
    'Later placements cannot silently replenish the frozen episode cash cap');
  exact(enough); cases++;
}

// 2. Actual seller tax, partial delivery, pending shelf, and unknown basis.
for (const [premium,resident] of [[false,0],[true,0],[true,.2]]) {
  const w=fixture({premium,resident}), placed=post(w,4), parent=adapter.producerBids(w,'maker','ammo9')[0];
  const makerWallet=a(w,'maker').wallet, beforeFlows=clone(w.book.itemFlows), beforeBody=clone(a(w).conditions.get('pistol'));
  const result=adapter.fulfillBid(w,'maker',parent,2,req(w,'maker','fill_1'));
  const expectedTax=market.saleTax(80,nativeRules(w,'maker'));
  assert(result.ok,result.error||result.reason); assert.equal(result.tax,expectedTax); assert.equal(result.proceeds,80-expectedTax);
  assert.equal(a(w,'maker').wallet,makerWallet+80-expectedTax);
  assert.equal(w.auction.orders[placed.result.orderId].escrow,80); assert.equal(w.auction.orders[placed.result.orderId].qty,2);
  assert.equal(a(w).inventory.get('ammo9')||0,0); assert.equal(market.shelfFor(w.auction,'hunter').items[0].qty,2);
  assert.deepEqual(w.book.itemFlows,beforeFlows,'P2P moves must not create or consume goods');
  const query=wire(w); adapter.producerBids(w,'maker'); adapter.quoteBid(w,'hunter','ammo9'); adapter.snapshot(w); assert.deepEqual(wire(w),query);
  const partial=adapter.claim(w,'hunter',req(w,'hunter','claim_1'),{maxQty:1}); assert(partial.ok); assert(partial.partial);
  assert.equal(a(w).inventory.get('ammo9'),1); assert.equal(market.shelfFor(w.auction,'hunter').items[0].qty,1);
  assert.deepEqual(a(w).conditions.get('pistol'),beforeBody,'A fungible trade must preserve the actual personal instance');
  assert.equal(basis(w).pending.usedQty,0,'No use proof is created by funding or delivery');
  assert(core.consumeItems(w,'hunter',[{id:'ammo9',qty:1}],'actual-use').ok);
  assert.equal(basis(w).pending.resources.ammo9.unknownQty,1); assert.equal(basis(w).pending.resources.ammo9.knownQty,0);
  assert.equal(adapter.coverage().fullServerCoverage,false); exact(w);
}
cases++;

// 3. Crossing price improvement plus remainder must never become paid bag basis.
{
  const w=fixture({buyer:123});
  const sale=core.list(w,'maker','ammo9',2,37); assert(sale.ok); const old=clone(sale.order);
  const {result}=post(w); assert.equal(result.boughtQty,2); assert.equal(result.restingQty,1);
  assert.equal(result.spent,74); assert.equal(result.escrow,40); assert.equal(result.setupFee,3); assert.equal(result.debited,117);
  assert.equal(a(w).wallet,6); assert.equal(a(w).inventory.get('ammo9')||0,0);
  const shelf=market.shelfFor(w.auction,'hunter'); assert.equal(shelf.items[0].qty,2);
  assert.equal(market.shelfFor(w.auction,'maker').silver,74-market.orderSaleTax(old,74,nativeRules(w,'maker')));
  assert.equal(basis(w).pending.usedQty,0);
  const claim=adapter.claim(w,'hunter',req(w,'hunter','cross_claim')); assert(claim.ok);
  assert(core.consumeItems(w,'hunter',[{id:'ammo9',qty:1}],'actual-use').ok);
  assert.equal(basis(w).pending.knownQty,0); assert.equal(basis(w).pending.unknownQty,1);
  exact(w); cases++;
}

// 4. Bounded need identity, replay, stateful refusal and activities coexistence.
{
  let w=fixture(); const placed=post(w), before=wire(w), counter=w.auction.counter;
  assert(adapter.placeBid(w,'hunter',placed.quote,placed.request).replay); assert.deepEqual(wire(w),before);
  assert(need(w).replay); assert.equal(w.auction.counter,counter); assert.equal(meta(w).metrics.needs,1); assert.equal(meta(w).metrics.bids,1);
  const personal=clone(a(w).conditions.get('pistol'));
  assert.equal(need(w,{itemId:'pistol'}).reason,'item-not-fungible-tradeable'); assert.deepEqual(a(w).conditions.get('pistol'),personal);
  const money=clone(w.activities.monetary), custody=clone(w.activities.itemCustody), savedMeta=adapter.snapshot(w);
  const activitySnapshot=activities.snapshot(w); activities.restart(w,activitySnapshot);
  assert.deepEqual(adapter.snapshot(w),savedMeta); assert.deepEqual(w.activities.monetary,money); assert.deepEqual(w.activities.itemCustody,custody);
  const saved=wire(w); w=core.restore(saved); adapter.restore(w);
  assert.deepEqual(wire(w),saved); assert.equal(typeof w.book._moneyBudgetPolicy,'function');
  assert(adapter.placeBid(w,'hunter',placed.quote,placed.request).replay); assert.deepEqual(wire(w),saved);
  const unusual=fixture({ammo:1,records:[{id:'stateless_with_record',condition:100}]}); post(unusual);
  const unusualBefore=wire(unusual), parent=adapter.producerBids(unusual,'maker','ammo9')[0];
  assert.equal(adapter.fulfillBid(unusual,'maker',parent,1,req(unusual,'maker','invalid_record')).reason,'item-state-unconfirmed');
  assert.deepEqual(wire(unusual),unusualBefore);
  const bounded=fixture(), skus=[...bounded.items.values()].filter(row=>orders.eligible(bounded,row.id)).slice(0,orders.MAX_SKUS+1);
  for (const row of skus.slice(0,orders.MAX_SKUS)) assert(need(bounded,{itemId:row.id,targetQty:1,unitPrice:1}).ok);
  assert.equal(need(bounded,{itemId:skus.at(-1).id,targetQty:1,unitPrice:1}).reason,'need-SKU-limit');
  assert.equal(Object.keys(meta(bounded).owners.hunter.needs).length,orders.MAX_SKUS);
  exact(w); cases++;
}

// 5. Stale competing parent, remaining escrow cancel/expiry, replay and restart.
{
  let w=fixture(); post(w); const oldParent=adapter.producerBids(w,'maker','ammo9')[0];
  assert(adapter.fulfillBid(w,'maker',oldParent,1,req(w,'maker','partial_fill')).ok);
  const stale=wire(w); assert.equal(adapter.fulfillBid(w,'maker',oldParent,1,req(w,'maker','stale_fill')).reason,'stale-parent-bid');
  assert.deepEqual(wire(w),stale);
  const cancelRequest=req(w,'hunter','cancel_remaining'), cancelled=adapter.cancelBid(w,'hunter','ammo9',cancelRequest);
  assert(cancelled.ok); assert.equal(cancelled.refundedToShelf,80); assert.equal(market.shelfFor(w.auction,'hunter').silver,80);
  const cancelledState=wire(w); assert(adapter.cancelBid(w,'hunter','ammo9',cancelRequest).replay); assert.deepEqual(wire(w),cancelledState);
  w=core.restore(cancelledState); adapter.restore(w); assert.deepEqual(wire(w),cancelledState);
  const claimRequest=req(w,'hunter','after_cancel_claim'), claimed=adapter.claim(w,'hunter',claimRequest); assert(claimed.ok);
  assert.equal(claimed.silver,80); assert.equal(a(w).inventory.get('ammo9'),1);
  const claimedState=wire(w); assert(adapter.claim(w,'hunter',claimRequest).replay); assert.deepEqual(wire(w),claimedState);
  const expired=fixture(); post(expired); const wallet=a(expired).wallet; expired.now+=24*HOUR;
  assert.equal(adapter.expire(expired).expired,1); assert.equal(a(expired).wallet,wallet);
  assert.equal(market.shelfFor(expired.auction,'hunter').silver,120); assert.equal(adapter.expire(expired).expired,0);
  assert.equal(meta(expired).metrics.refundToShelf,120); assert.equal(expired.auction.metrics.burned,3);
  assert(adapter.claim(expired,'hunter',req(expired,'hunter','expiry_claim')).ok); assert.equal(a(expired).wallet,997);
  exact(expired); exact(w); cases++;
}

// 6. Actual native domain mutation and late budget/cash denials roll back together.
{
  for (const kind of ['place','fill','cancel','claim','expire']) {
    const w=fixture(); assert(need(w).ok);
    let invoke;
    if (kind==='place') {
      const quote=adapter.quoteBid(w,'hunter','ammo9'); invoke=failed=>failed.placeBid(w,'hunter',quote,req(w,'hunter','fault_place'));
    } else {
      const quote=adapter.quoteBid(w,'hunter','ammo9'); assert(adapter.placeBid(w,'hunter',quote,req(w,'hunter','place')).ok);
      if (kind==='fill') invoke=failed=>failed.fulfillBid(w,'maker',adapter.producerBids(w,'maker','ammo9')[0],1,req(w,'maker','fault_fill'));
      if (kind==='cancel') invoke=failed=>failed.cancelBid(w,'hunter','ammo9',req(w,'hunter','fault_cancel'));
      if (kind==='claim') {
        assert(adapter.fulfillBid(w,'maker',adapter.producerBids(w,'maker','ammo9')[0],1,req(w,'maker','fill')).ok);
        invoke=failed=>failed.claim(w,'hunter',req(w,'hunter','fault_claim'));
      }
      if (kind==='expire') { w.now+=24*HOUR; invoke=failed=>failed.expire(w); }
    }
    const before=wire(w), refs={actor:a(w),maker:a(w,'maker'),book:w.book,auction:w.auction,budget:w.budget};
    const failed=orders.createAdapter({onStage:stage=>{if(stage===`after-native-${kind}`) throw new Error(`Injected ${kind}`);}});
    const rejected=invoke(failed); assert.equal(rejected.ok,false); assert.equal(rejected.reason,'transaction-aborted');
    assert.deepEqual(wire(w),before,`${kind}: all accepted sidecars/domain must roll back`);
    for (const [key,value] of Object.entries(refs)) assert.equal(key==='actor'?a(w):key==='maker'?a(w,'maker'):w[key],value);
    assert(invoke(adapter).ok,kind); exact(w);
  }
  const late=fixture(); assert(need(late).ok); const quote=adapter.quoteBid(late,'hunter','ammo9'), before=wire(late);
  const denied=orders.createAdapter({api:{...core,debit:()=>({ok:false,reason:'late-native-cap-denial'})}});
  assert.equal(denied.placeBid(late,'hunter',quote,req(late,'hunter','late_deny')).ok,false); assert.deepEqual(wire(late),before);
  const final=orders.createAdapter({onStage:stage=>{if(stage==='after-budget') throw new Error('Injected budget publication');}});
  assert.equal(final.placeBid(late,'hunter',quote,req(late,'hunter','late_budget')).ok,false); assert.deepEqual(wire(late),before);
  const payout=fixture(); post(payout); const parent=adapter.producerBids(payout,'maker','ammo9')[0], beforePayout=wire(payout);
  const refusedPayout=orders.createAdapter({api:{...core,credit:()=>({ok:false,reason:'late-seller-wallet-denial'})}});
  assert.equal(refusedPayout.fulfillBid(payout,'maker',parent,1,req(payout,'maker','late_payout')).ok,false);
  assert.deepEqual(wire(payout),beforePayout);
  assert(adapter.fulfillBid(payout,'maker',parent,1,req(payout,'maker','real_payout')).ok);
  const beforeGrant=wire(payout), refusedGrant=orders.createAdapter({api:{...core,grantItems:()=>({ok:false,reason:'late-grant-denial'})}});
  assert.equal(refusedGrant.claim(payout,'hunter',req(payout,'hunter','late_grant')).ok,false);
  assert.deepEqual(wire(payout),beforeGrant);
  exact(late); cases++;
}
// 7. Actual same-key native arrivals must never delete an unselected identity.
{
  const w=core.createWorld({budgetMode:'native',sourceMode:'legacy-v3',seedProfile:'none',nodesPerFamilyTier:0,
    agents:[{id:'buyer',wallet:1000,inventory:[]},
      {id:'record_seller',wallet:100,inventory:[{id:'ammo9',qty:1,records:[{id:'unique_ammo_fixture',
        itemRuntimeId:'unique_ammo_fixture',baseId:'ammo9',condition:100}]}]},
      {id:'plain_seller',wallet:100,inventory:[{id:'ammo9',qty:1}]}]});
  assert(core.list(w,'record_seller','ammo9',1,37).ok); assert(core.list(w,'plain_seller','ammo9',1,38).ok);
  assert(adapter.noteNeed(w,'buyer',{hubId:'settlement',itemId:'ammo9',consumerId:'shot_supply',consumerSequence:1,
    targetQty:2,unitPrice:40,durationMs:24*HOUR}).ok);
  assert(adapter.placeBid(w,'buyer',adapter.quoteBid(w,'buyer','ammo9'),req(w,'buyer','identity_place')).ok);
  const shelf=market.shelfFor(w.auction,'buyer');
  assert.equal(shelf.items.length,2); assert.equal(shelf.items[0].at,shelf.items[1].at);
  assert.equal(shelf.items[0].records[0].id,'unique_ammo_fixture'); assert.equal(shelf.items[1].records.length,0);
  const before=wire(w), flows=clone(w.book.itemFlows), issued=core.conservation(w).cash.issued;
  const refs={book:w.book,auction:w.auction,budget:w.budget,owner:a(w,'buyer')};
  const request=req(w,'buyer','ambiguous_claim');
  const rejected=adapter.claim(w,'buyer',request,{maxQty:1});
  assert.equal(rejected.reason,'ambiguous-native-claim-key'); assert.deepEqual(wire(w),before);
  assert.equal(w.book,refs.book); assert.equal(w.auction,refs.auction); assert.equal(w.budget,refs.budget); assert.equal(a(w,'buyer'),refs.owner);
  assert.equal(core.conservation(w).runtimeInstances.uniqueHeldIds,1);
  // A separate runtime-aware native claim explicitly takes the first record,
  // then an actual core transfer moves that instance off the buyer's stack.
  // This is fixture resolution, not a new generic claim capability.
  assert(core.transaction(w,draft=>operations.run(draft,'buyer','claim',()=>{
    const owner=a(draft,'buyer'), first=market.shelfFor(draft.auction,'buyer').items[0];
    assert.equal(first.records[0].id,'unique_ammo_fixture');
    assert(core.grantItems(draft,owner,[{id:first.itemId,qty:1}],{source:null,
      drawn:{itemRuntimeRecords:{[first.itemId]:first.records}}}).ok);
    market.commitShelfClaim(draft.auction,'buyer',{silver:0,items:[{...first,qty:1}]}); return {ok:true};
  },{auction:true})).ok);
  assert(core.transferItems(w,'buyer','record_seller',[{id:'ammo9',qty:1}]).ok);
  const normal=adapter.claim(w,'buyer',request,{maxQty:1}); assert(normal.ok,normal.error||normal.reason);
  assert.deepEqual(normal.items,[{id:'ammo9',qty:1}]); assert.equal(market.shelfFor(w.auction,'buyer').items.length,0);
  assert.equal(a(w,'record_seller').conditions.get('ammo9')[0].record.id,'unique_ammo_fixture');
  assert.equal(core.conservation(w).runtimeInstances.uniqueHeldIds,1); assert.equal(core.conservation(w).cash.issued,issued);
  assert.deepEqual(w.book.itemFlows,flows); exact(w); cases++;
}

// 8. Many real arrival rows aggregate in a bounded receipt, with partial SKU cap.
{
  const count=40, w=core.createWorld({budgetMode:'native',sourceMode:'legacy-v3',seedProfile:'none',nodesPerFamilyTier:0,
    agents:[{id:'buyer',wallet:1000,inventory:[]},...Array.from({length:count},(_,i)=>({id:`seller_${i}`,wallet:100,
      inventory:[{id:'ammo9',qty:1}]}))]});
  for (let i=0;i<count;i++) assert(core.list(w,`seller_${i}`,'ammo9',1,1).ok);
  assert(adapter.noteNeed(w,'buyer',{hubId:'settlement',itemId:'ammo9',consumerId:'bulk_supply',consumerSequence:1,
    targetQty:count,unitPrice:1,durationMs:24*HOUR}).ok);
  assert(adapter.placeBid(w,'buyer',adapter.quoteBid(w,'buyer','ammo9'),req(w,'buyer','bulk_place')).ok);
  assert.equal(market.shelfFor(w.auction,'buyer').items.length,count);
  const claim=adapter.claim(w,'buyer',req(w,'buyer','bulk_claim')); assert(claim.ok);
  assert.deepEqual(claim.items,[{id:'ammo9',qty:count}]);
  assert.deepEqual(adapter.snapshot(w).owners.buyer.head.result.items,claim.items);
  const saved=wire(w); assert.deepEqual(wire(core.restore(saved)),saved);
  const malformed=adapter.snapshot(w);
  malformed.owners.buyer.head.result.items=Array.from({length:orders.MAX_SKUS+1},(_,i)=>({id:`invalid_${i}`,qty:1}));
  const rawBefore=clone(malformed);
  assert.throws(()=>adapter.restore(w,malformed),/Unbounded player order result items/);
  assert.deepEqual(malformed,rawBefore); assert.deepEqual(wire(w),saved);
  const nested=adapter.snapshot(w); nested.owners.buyer.head.result.arbitrary={rows:[{unbounded:true}]};
  assert.throws(()=>adapter.restore(w,nested),/Unsupported player order result field/); assert.deepEqual(wire(w),saved);
  exact(w);

  const skus=[...core.items.values()].filter(row=>orders.eligible(w,row.id)).slice(0,orders.MAX_SKUS+1).map(row=>row.id);
  const cap=core.createWorld({budgetMode:'native',sourceMode:'legacy-v3',seedProfile:'none',nodesPerFamilyTier:0,
    agents:[{id:'buyer',wallet:1000,inventory:[]},...skus.map((sku,i)=>({id:`sku_seller_${i}`,wallet:100,inventory:[{id:sku,qty:1}]}))]});
  assert(adapter.noteNeed(cap,'buyer',{hubId:'settlement',itemId:skus[0],consumerId:'external_shelf',consumerSequence:1,
    targetQty:1,unitPrice:1,durationMs:24*HOUR}).ok);
  for (const [i,sku] of skus.entries()) {
    assert(core.list(cap,`sku_seller_${i}`,sku,1,1).ok);
    // Real native crossing purchases outside this adapter may also reach the
    // same owner shelf; their arrival count is not bounded by need metadata.
    assert(core.transaction(cap,draft=>{
      const bought=market.placeBuyOrder(draft.auction,{ownerCharacterId:'buyer',itemId:sku,qty:1,price:1,
        durationMs:24*HOUR},nativeRules(draft,'buyer'),draft.now); assert(bought.ok);
      assert(core.debit(draft,'buyer',bought.spent+bought.escrow+bought.setupFee,
        {kind:'transfer',id:'native-fixture-bid',from:'auction'}).ok);
      for (const row of bought.bought) market.creditShelfItems(draft.auction,'buyer',[row],draft.now);
      return {ok:true};
    }).ok);
  }
  const first=adapter.claim(cap,'buyer',req(cap,'buyer','cap_claim')); assert(first.ok); assert(first.partial);
  assert.equal(first.items.length,orders.MAX_SKUS); assert.equal(new Set(first.items.map(row=>row.id)).size,orders.MAX_SKUS);
  assert.equal(market.shelfFor(cap.auction,'buyer').items.length,1);
  const last=adapter.claim(cap,'buyer',req(cap,'buyer','last_claim')); assert(last.ok); assert.equal(last.items.length,1); assert.equal(last.partial,false);
  assert.equal(market.shelfFor(cap.auction,'buyer').items.length,0); exact(cap); cases++;
}
console.log(`Player order adapter OK: ${cases} behavioral groups; native funded bids/fees/tax, shelf-first partial/cross fills, unknown basis, bounded replay/receipts, ambiguous identity refusal, activities+JSON restart, cancel/expiry, exact financial/publication rollback. Standalone only; no actor integration or full source certification.`);
