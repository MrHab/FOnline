'use strict';
// Opt-in model strategy. Native orders/shelves retain all financial custody.
const orders=require('./reward-world-player-orders');
const market=require('../src/server/faction-market');
const SUPPLIES=new Set(['ammo9','ammoShot','ammoRifle','medkit','repairKit']);
const clone=value=>structuredClone(value), fail=reason=>({ok:false,reason});
const actor=(world,owner)=>world.agents.get(typeof owner==='string'?owner:owner?.id);
function whole(n,label,min=0) { if (!Number.isSafeInteger(n)||n<min) throw new TypeError(`Invalid demand ${label}`); return n; }
function createAdapter({api}) {
  let tradeFrame=null;
  const native=orders.createAdapter({api,onTrade:(trade,draft,kind)=>{
    if (kind==='fill'&&tradeFrame) {
      trade.bidId=tradeFrame.parent.id; tradeFrame.trade=trade;
    }
  }});
  const enabled=world=>world.options.demandMode==='funded';
  const selfSupply=world=>world.options.demandFallbackMode==='self-supply';
  const state=world=>world.activities.playerDemand;
  function validateOptions(world) {
    const o=world.options;
    if(o.demandFallbackMode!==undefined&&!['wait-only','self-supply'].includes(o.demandFallbackMode)) throw new Error('Invalid demand fallback mode');
    if(o.demandPatienceMs!==undefined) {
      if(!enabled(world)||o.demandFallbackMode===undefined)throw new Error('Declared demand patience requires funded fallback mode');
      whole(o.demandPatienceMs,'patience',1);if(o.demandPatienceMs>api.HOUR)throw new Error('Demand patience exceeds calendar horizon');
    }
    if(selfSupply(world)) {if(!enabled(world))throw new Error('Self supply requires funded demand');whole(o.demandPatienceMs,'explicit patience',1);}
    if (o.demandMode!==undefined&&!['legacy','funded'].includes(o.demandMode)) throw new Error('Invalid demandMode');
    if (!enabled(world)) return;
    for (const [key,value] of Object.entries({sourceMode:'authored',strategyMode:'maintained',budgetMode:'native',clockMode:'native',intentMode:'persistent'}))
      if (o[key]!==value) throw new Error(`Funded demand requires ${key}:${value}`);
    whole(o.demandBidDurationMs,'duration',1); whole(o.demandPollMs,'poll',1);
    if (o.demandPollMs>api.HOUR) throw new Error('Demand poll exceeds personal scheduler horizon');
    if (!world.economy.auctions.rules.durationChoicesMs.includes(o.demandBidDurationMs)) throw new Error('Unsupported native demand duration');
    if (!Number.isFinite(o.askMultiplier)||o.askMultiplier<=0) throw new Error('Invalid demand authored ask anchor');
  }
  function initialize(world) {
    validateOptions(world); if (!enabled(world)) return;
    for (const ownerId of world.agents.keys())
      if (!/^[a-zA-Z0-9_-]{1,96}$/.test(ownerId)||Object.hasOwn(Object.prototype,ownerId)) throw new Error('Unsupported funded demand owner identifier');
    const result=native.initialize(world,{hubId:'settlement'}); if (!result.ok) throw new Error(result.reason);
    world.activities.playerDemand ||= {version:1,owners:{},metrics:{blocked:0,expiredNoRenewal:0,cancelledCovered:0}};
    if(selfSupply(world)) world.activities.playerDemand.selfSupply ||= {version:1,observationComplete:true,metrics:{entered:0,initialUnfunded:0,cancelled:0,completed:0,blocked:0}};
    restore(world);
  }
  function restore(world) {
    validateOptions(world); if (!enabled(world)) return;
    native.restore(world);
    const s=state(world); if (!s||s.version!==1||!s.owners||!s.metrics) throw new Error('Missing demand state');
    for (const v of Object.values(s.metrics)) whole(v,'metric');
    if(selfSupply(world)) {
      if(s.selfSupply?.version!==1||!s.selfSupply.metrics||Object.keys(s.selfSupply).length!==3||typeof s.selfSupply.observationComplete!=='boolean') throw new Error('Missing saved self-supply scope');
      const keys=['entered','initialUnfunded','cancelled','completed','blocked'];
      if(Object.keys(s.selfSupply.metrics).sort().join()!==keys.sort().join())throw new Error('Invalid saved fallback metrics');
      for(const value of Object.values(s.selfSupply.metrics))whole(value,'fallback metric');
      if(s.selfSupply.metrics.completed>s.selfSupply.metrics.entered||s.selfSupply.metrics.initialUnfunded>s.selfSupply.metrics.entered)
        throw new Error('Invalid saved fallback outcomes');
    }
    for (const [ownerId,row] of Object.entries(s.owners)) {
      if (!world.agents.has(ownerId)||!row||Object.keys(row).length>32) throw new Error('Invalid demand owner');
      for (const [sku,entry] of Object.entries(row)) {
        if (!world.items.has(sku)||!entry||typeof entry.needId!=='string'||typeof entry.attempted!=='boolean') throw new Error('Invalid demand episode');
        whole(entry.expiresAt,'expiry');
        if (entry.blockedReason!==null&&typeof entry.blockedReason!=='string') throw new Error('Invalid demand blocker');
        if(entry.currentRequired!==undefined) {
          if(!selfSupply(world))throw new Error('Saved requirement outside self-supply scope');
          whole(entry.currentRequired,'current requirement');
        }
        if(entry.fallback!==undefined) {
          const f=entry.fallback,need=world.activities.playerOrders.owners[ownerId]?.needs[sku];
          if(!selfSupply(world)||!f||Object.keys(f).sort().join()!==['enteredAt','reason','completed','lastReason'].sort().join()
            ||!['patience-elapsed','unfunded-initial-bid'].includes(f.reason)||typeof f.completed!=='boolean'
            ||f.lastReason!==null&&(typeof f.lastReason!=='string'||f.lastReason.length>120))throw new Error('Invalid saved fallback marker');
          whole(f.enteredAt,'fallback time');
          if(!need||need.id!==entry.needId||f.enteredAt<need.createdAt||f.enteredAt>world.now)throw new Error('Invalid saved fallback episode');
          if(f.reason==='patience-elapsed'&&f.enteredAt<need.createdAt+world.options.demandPatienceMs
            ||f.reason==='unfunded-initial-bid'&&entry.attempted)throw new Error('Invalid saved fallback admission');
        }
      }
    }
  }
  function request(world,owner,action) {
    const seq=(world.activities.playerOrders.owners[owner]?.head.sequence||0)+1;
    return {sequence:seq,requestId:`demand_${owner}_${action}_${seq}`};
  }
  function reconcile(world) {
    if (!enabled(world)) return;
    // Metadata-only COW: no financial native operation can be rolled back here.
    const current=world.activities.playerOrders, next=clone(current), ds=clone(state(world));
    for (const [ownerId,row] of Object.entries(next.owners)) for (const need of Object.values(row.needs)) {
      const a=world.agents.get(ownerId); if (!a) throw new Error('Missing demand owner');
      const entry=ds.owners[ownerId]?.[need.itemId], order=need.orderId&&Object.hasOwn(world.auction.orders,need.orderId)?world.auction.orders[need.orderId]:null;
      const bag=a.inventory.get(need.itemId)||0;
      const shelved=market.shelfFor(world.auction,ownerId).items.filter(r=>r.itemId===need.itemId).reduce((n,r)=>n+r.qty,0);
      let status=need.status;
      if (bag>=need.targetQty) status='completed';
      else if (bag+shelved>=need.targetQty) status='awaiting-claim';
      else if (order&&order.expiresAt>world.now) status='posted';
      else if (entry?.attempted&&entry.expiresAt&&world.now>=entry.expiresAt) status='expired';
      // Closed episodes never automatically reopen after a later use.
      if (!['cancelled','expired'].includes(need.status)) need.status=status;
    }
    world.activities={...world.activities,playerOrders:next,playerDemand:ds};
  }
  function runClock(world,runNative) {
    const previous={book:world.book,budget:world.budget,clock:world.clock,auction:world.auction,activities:world.activities};
    const expiring=Object.values(world.auction.orders).filter(order=>order.side==='buy'&&order.expiresAt<=world.now
      &&world.activities.playerOrders.owners[order.ownerCharacterId]?.needs[order.itemId]?.orderId===order.id);
    try {
      const result=runNative(); reconcile(world);
      const accepted=expiring.filter(order=>!Object.hasOwn(world.auction.orders,order.id));
      if (accepted.length) {
        const metadata=clone(world.activities.playerOrders);
        metadata.metrics.expired=whole(metadata.metrics.expired+accepted.length,'accepted expiry count');
        metadata.metrics.refundToShelf=whole(metadata.metrics.refundToShelf+accepted.reduce((n,order)=>whole(n+order.escrow,'accepted escrow return'),0),'accepted refund metric');
        world.activities={...world.activities,playerOrders:metadata};
      }
      return result;
    }
    catch (error) {
      Object.assign(world,previous); require('./reward-world-budget-operations').rebind(world); throw error;
    }
  }
  function claim(world,owner,rawClaim) {
    if (!enabled(world)) return fail('demand-disabled');
    const a=actor(world,owner); if (!a) return fail('unknown-agent');
    // Generic core claim retains its established full-shelf runtime/condition
    // behavior. This layer adds demand metadata and never narrows its contents.
    if (!rawClaim) return api.claim(world,owner);
    const shelf=market.shelfFor(world.auction,a.id);
    if (!shelf.silver&&!shelf.items.length) { reconcile(world); return {ok:true,silver:0,items:[]}; }
    const result=api.transaction(world,draft=>{
      const actual=rawClaim(draft,a.id); if (!actual.ok) return actual;
      const claimed=new Map();
      for (const row of actual.items) {
        const sku=row.itemId||row.id, need=draft.activities.playerOrders.owners[a.id]?.needs[sku];
        if (!need||!orders.eligible(draft,sku)||row.records?.length||row.condition!==undefined&&row.condition!==100) continue;
        claimed.set(sku,whole((claimed.get(sku)||0)+row.qty,'claimed demand quantity',1));
      }
      const claimRows=[...claimed].slice(0,32).map(([id,qty])=>({id,qty}));
      const metadata=clone(draft.activities.playerOrders);
      metadata.metrics.claimedQty=whole(metadata.metrics.claimedQty+claimRows.reduce((n,r)=>n+r.qty,0),'claim metric');
      metadata.metrics.claimedSilver=whole(metadata.metrics.claimedSilver+actual.silver,'silver claim metric');
      draft.activities={...draft.activities,playerOrders:metadata};
      const sequence=whole(draft.sequence+1,'claim event sequence',1); draft.sequence=sequence;
      const event={id:`world_tx_${sequence}`,txnId:`world_tx_${sequence}`,at:draft.now,hour:draft.hour,
        kind:'player-demand',action:'claim',agentId:a.id,silver:actual.silver,items:claimRows.map(item=>{
          const need=draft.activities.playerOrders.owners[a.id]?.needs[item.id];
          return {...item,needId:need?.id||null,bidId:need?.orderId||null,consumerId:need?.consumerId||null};
        }),scope:'actual-native-claim; SKU association is not origin proof'};
      if (draft.events.length<draft.options.maxEventsPerHour) draft.events.push(event); else draft.eventsDropped++;
      reconcile(draft); return actual;
    });
    return result.reason==='nothing-supported-to-claim'?{ok:true,silver:0,items:[],retainedUnsupported:true}:result;
  }
  function fallbackEvent(world,input) {
    const sequence=whole(world.sequence+1,'fallback event sequence',1);world.sequence=sequence;
    const event={id:`world_tx_${sequence}`,txnId:`world_tx_${sequence}`,at:world.now,hour:world.hour,kind:'player-demand-fallback',...input};
    if(world.events.length<world.options.maxEventsPerHour)world.events.push(event);else world.eventsDropped++;
  }
  function requirement(world,owner,sku,n) {
    whole(n,'current requirement');const next=clone(state(world)),entry=next.owners[owner]?.[sku];
    if(entry) {entry.currentRequired=n;world.activities={...world.activities,playerDemand:next};}
  }
  function completeFallback(world,owner,sku,n) {
    const next=clone(state(world)),entry=next.owners[owner]?.[sku];
    if(entry?.fallback&&!entry.fallback.completed&&(actor(world,owner).inventory.get(sku)||0)>=n) {
      entry.fallback.completed=true;next.selfSupply.metrics.completed++;
      world.activities={...world.activities,playerDemand:next};
      const need=world.activities.playerOrders.owners[owner].needs[sku];
      fallbackEvent(world,{action:'completed',agentId:owner,itemId:sku,needId:need.id,consumerId:need.consumerId,currentRequired:n});
    }
  }
  function enterFallback(world,owner,sku,n,reason) {
    const expected=world.activities.playerOrders.owners[owner]?.needs[sku]?.id;
    return api.transaction(world,draft=>{
      const a=actor(draft,owner),need=draft.activities.playerOrders.owners[owner]?.needs[sku];
      if(!need||need.id!==expected||need.consumerId!==`next_hunt_${a.huntHead+1}`)return fail('fallback-episode-changed');
      requirement(draft,owner,sku,n);
      let cancelled=null;
      if(need.orderId&&Object.hasOwn(draft.auction.orders,need.orderId)) {
        const order=draft.auction.orders[need.orderId];
        if(order.side!=='buy'||order.ownerCharacterId!==owner||order.itemId!==sku)return fail('fallback-order-owner-unconfirmed');
        cancelled=native.cancelBid(draft,owner,sku,request(draft,owner,'fallback_cancel'));if(!cancelled.ok)return cancelled;
      }
      const actual=claim(draft,owner);if(!actual.ok)return actual;
      let next=clone(state(draft)),entry=next.owners[owner][sku];
      const fresh=!entry.fallback;
      if(fresh) {
        entry.fallback={enteredAt:draft.now,reason,completed:false,lastReason:null};next.selfSupply.metrics.entered++;
        if(reason==='unfunded-initial-bid')next.selfSupply.metrics.initialUnfunded++;
      }
      if(cancelled)next.selfSupply.metrics.cancelled++;
      draft.activities={...draft.activities,playerDemand:next};
      if(cancelled)fallbackEvent(draft,{action:'cancelled',agentId:owner,itemId:sku,needId:need.id,consumerId:need.consumerId,
        currentRequired:n,orderId:cancelled.orderId,refundToShelf:cancelled.refundedToShelf});
      if(fresh)fallbackEvent(draft,{action:'entered',agentId:owner,itemId:sku,needId:need.id,consumerId:need.consumerId,
        currentRequired:n,reason,calendarAgeMs:draft.now-need.createdAt,claimedSilver:actual.silver,claimedItemsComplete:(actual.items||[]).length<=32,
        claimedItems:(actual.items||[]).slice(0,32).map(r=>({id:r.itemId||r.id,qty:r.qty}))});
      const missing=Math.max(0,n-(actor(draft,owner).inventory.get(sku)||0));
      if(!missing)completeFallback(draft,owner,sku,n);
      return {ok:true,selfSupply:missing>0,needId:need.id,currentRequired:n,missing};
    });
  }
  function observeFallback(world,owner,sku,result,beforeInventory) {
    if(!selfSupply(world))return;
    const a=actor(world,owner),next=clone(state(world)),entry=next.owners[a.id]?.[sku];if(!entry?.fallback)return;
    const reason=result.reason?String(result.reason).slice(0,120):null;
    if(result.ok===false&&!result.pending&&entry.fallback.lastReason!==reason)next.selfSupply.metrics.blocked++;
    entry.fallback.lastReason=reason;world.activities={...world.activities,playerDemand:next};
    const before=new Map(beforeInventory),items=[...a.inventory].flatMap(([id,qty])=>qty>(before.get(id)||0)?[{id,qty:qty-(before.get(id)||0)}]:[]);
    const need=world.activities.playerOrders.owners[a.id].needs[sku],pending=world.pendingActions[a.id];
    fallbackEvent(world,{action:'obtain',agentId:a.id,itemId:sku,needId:need.id,consumerId:need.consumerId,currentRequired:entry.currentRequired,
      outcome:result.pending?'pending':result.ok?'accepted':'rejected',reason,items:items.slice(0,32),itemsComplete:items.length<=32,
      ...(pending?{pendingKind:pending.kind,finishAt:pending.finishAt}:{})});
    if(result.ok)completeFallback(world,a.id,sku,entry.currentRequired);
  }
  function fallbackObservationFailed(world) {
    if(!selfSupply(world))return;
    const next=clone(state(world));next.selfSupply.observationComplete=false;
    world.activities={...world.activities,playerDemand:next};
  }
  function covered(world,owner,sku,currentRequired) {
    const a=actor(world,owner); if (!a) return fail('unknown-agent');
    const need=world.activities.playerOrders.owners[a.id]?.needs[sku];
    if(selfSupply(world)&&need&&currentRequired!==undefined) {
      whole(currentRequired,'current requirement');
      if((a.inventory.get(sku)||0)<currentRequired)return {ok:true};
      const entry=state(world).owners[a.id]?.[sku];
      if((!need.orderId||!world.auction.orders[need.orderId])&&entry?.currentRequired===currentRequired
        &&(!entry.fallback||entry.fallback.completed===true))return {ok:true};
      return api.transaction(world,draft=>{
        requirement(draft,a.id,sku,currentRequired);
        const order=need.orderId&&draft.auction.orders[need.orderId];
        if(order) {
          if(order.ownerCharacterId!==a.id||order.itemId!==sku||order.side!=='buy')return fail('fallback-order-owner-unconfirmed');
          const cancelled=native.cancelBid(draft,a.id,sku,request(draft,a.id,'covered'));if(!cancelled.ok)return cancelled;
          const next=clone(state(draft));next.metrics.cancelledCovered++;
          draft.activities={...draft.activities,playerDemand:next};
          fallbackEvent(draft,{action:'cancelled',agentId:a.id,itemId:sku,needId:need.id,consumerId:need.consumerId,
            currentRequired,reason:'current-requirement-covered',orderId:cancelled.orderId,refundToShelf:cancelled.refundedToShelf});
          const actual=claim(draft,a.id);if(!actual.ok)return actual;
        }
        completeFallback(draft,a.id,sku,currentRequired);return {ok:true};
      });
    }
    if (!need||!need.orderId||!world.auction.orders[need.orderId]||(a.inventory.get(sku)||0)<need.targetQty) return {ok:true};
    const result=native.cancelBid(world,a.id,sku,request(world,a.id,'covered'));
    if (result.ok) {
      const next=clone(state(world)); next.metrics.cancelledCovered++; world.activities={...world.activities,playerDemand:next};
      claim(world,a.id); reconcile(world);
    }
    return result;
  }
  function block(world,owner,sku,reason) {
    const next=clone(state(world)), entry=next.owners[owner][sku];
    if (entry.blockedReason!==reason) {
      next.metrics.blocked++; if (reason==='expired-no-auto-renewal') next.metrics.expiredNoRenewal++;
      entry.blockedReason=reason; world.activities={...world.activities,playerDemand:next};
    }
    return fail(reason);
  }
  function shortage(world,owner,sku,targetQty) {
    const a=actor(world,owner); if (!a) return fail('unknown-agent');
    if (!enabled(world)||a.role!=='hunter') return fail('not-demand-hunter');
    if (!orders.eligible(world,sku)||(!SUPPLIES.has(sku)&&world.items.get(sku)?.category!=='ammo')) return fail('unsupported-demand-SKU');
    whole(targetQty,'absolute hunt target',1);
    const claimed=claim(world,a.id); if (!claimed.ok) return claimed;
    if ((a.inventory.get(sku)||0)>=targetQty) return covered(world,a.id,sku,selfSupply(world)?targetQty:undefined);
    const consumerId=`next_hunt_${a.huntHead+1}`;
    let need=world.activities.playerOrders.owners[a.id]?.needs[sku];
    if (!need||need.consumerId!==consumerId) {
      const maxOwnCash=a.wallet, unitPrice=whole(Math.ceil(world.items.get(sku).basePrice*world.options.askMultiplier),'price',1);
      const result=native.noteNeed(world,a.id,{hubId:'settlement',itemId:sku,consumerId,consumerSequence:(need?.consumerSequence||0)+1,
        targetQty,unitPrice,durationMs:world.options.demandBidDurationMs,maxOwnCash});
      if (!result.ok) return result;
      need=world.activities.playerOrders.owners[a.id].needs[sku];
      const next=clone(state(world)); next.owners[a.id]||={}; next.owners[a.id][sku]={needId:need.id,attempted:false,expiresAt:0,blockedReason:null};
      world.activities={...world.activities,playerDemand:next};
    }
    const entry=state(world).owners[a.id][sku];
    if(selfSupply(world)) {
      requirement(world,a.id,sku,targetQty);
      if(entry.fallback)return enterFallback(world,a.id,sku,targetQty,entry.fallback.reason);
      if(world.now>=need.createdAt+world.options.demandPatienceMs)return enterFallback(world,a.id,sku,targetQty,'patience-elapsed');
    }
    const waiting=()=>({...fail('player-order-awaiting-delivery'),retryAt:whole(selfSupply(world)
      ?Math.min(world.now+world.options.demandPollMs,need.createdAt+world.options.demandPatienceMs)
      :world.now+world.options.demandPollMs,'poll at',1)});
    if (entry.attempted) {
      if(selfSupply(world))return waiting();
      if (need.status==='expired') return block(world,a.id,sku,'expired-no-auto-renewal');
      if (['completed','cancelled'].includes(need.status)) return block(world,a.id,sku,'closed-demand-episode');
      return waiting();
    }
    const quote=native.quoteBid(world,a.id,sku); if (!quote.ok) {
      if(selfSupply(world)&&quote.reason==='insufficient-personal-cash')return enterFallback(world,a.id,sku,targetQty,'unfunded-initial-bid');
      const refused=block(world,a.id,sku,quote.reason);return selfSupply(world)?{...refused,retryAt:waiting().retryAt}:refused;
    }
    const result=native.placeBid(world,a.id,quote,request(world,a.id,'place')); if (!result.ok) return result;
    const next=clone(state(world)), accepted=next.owners[a.id][sku]; accepted.attempted=true;
    accepted.expiresAt=result.orderId?world.auction.orders[result.orderId]?.expiresAt||0:0;
    world.activities={...world.activities,playerDemand:next};
    const received=claim(world,a.id); if (!received.ok) return received;
    if ((a.inventory.get(sku)||0)>=targetQty) return {ok:true};
    return waiting();
  }
  function producerBids(world,owner,itemId=null) {
    if (!enabled(world)) return [];
    return native.producerBids(world,owner,itemId).filter(row=>SUPPLIES.has(row.itemId)||world.items.get(row.itemId)?.category==='ammo');
  }
  function fulfill(world,owner,parent,qty,accept) {
    return api.transaction(world,draft=>{
      const previous=tradeFrame, frame={parent,trade:null}; let result;
      tradeFrame=frame;
      try { result=native.fulfillBid(draft,owner,parent,qty,request(draft,typeof owner==='string'?owner:owner.id,'fill')); }
      finally { tradeFrame=previous; }
      if (!result.ok) return result;
      const trade=frame.trade; if (!trade) throw new Error('Native player fill settlement callback missing');
      trade.proceeds=result.proceeds;
      const accepted=accept(draft,result,trade); if (!accepted?.ok) return accepted;
      reconcile(draft); return result;
    });
  }
  function summary(world) {
    if (!enabled(world)) return {applicable:false,mode:'legacy',scope:'No funded consumer strategy exercised'};
    const needs={open:0,posted:0,awaitingClaim:0,expired:0,completed:0,cancelled:0};
    for (const row of Object.values(world.activities.playerOrders.owners)) for (const need of Object.values(row.needs))
      needs[need.status==='awaiting-claim'?'awaitingClaim':need.status]++;
    return {applicable:true,mode:'funded',metrics:{...clone(world.activities.playerOrders.metrics),...clone(state(world).metrics)},needs,
      ...(selfSupply(world)?{fallback:{mode:'self-supply',patienceMs:world.options.demandPatienceMs,...clone(state(world).selfSupply.metrics),
        observationComplete:state(world).selfSupply.observationComplete,activeWaitMs:null,
        capScope:'Original bid gross funding cap remains fixed; self-supply uses ordinary actual-wallet native gates',
        waitScope:'Calendar patience is not attributed active wait; only the existing scheduler charges actual online retry waits',noBackfill:true}}:{}),
      interpretation:'Fixed authored ask caps and first blocking next-hunt need; no endogenous prices or profit/retention claim',
      scope:{consumer:'ordinary hunters ammo/medkit/repairKit',producer:'one persistent native gated parent; funded-first fungible supplies',
        price:'ceil(basePrice*askMultiplier) frozen per episode',idlePollScope:'hunters awaiting bids and producers without backed demand; scheduler charges actual wait once',
        noAutoRenewal:true,itemBasis:'unknown through native shelf/claim',fullServerCoverage:false}};
  }
  return {validateOptions,initialize,restore,claim,reconcile,runClock,covered,shortage,observeFallback,fallbackObservationFailed,producerBids,fulfill,summary};
}
function sourceFiles() { return [...new Set(['tools/reward-world-player-demand.js',...orders.sourceFiles()])]; }
module.exports={createAdapter,sourceFiles};
