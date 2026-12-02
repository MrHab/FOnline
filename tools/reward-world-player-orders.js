'use strict';

// Native funded-order adapter used by the opt-in model demand strategy.
// Native orders/shelves own all custody; this bounded sidecar is metadata only.
const crypto = require('node:crypto');
const market = require('../src/server/faction-market');
const cities = require('../src/server/city-auctions');
const operations = require('./reward-world-budget-operations');
const VERSION = 1, MAX_SKUS = 32;
const clone = value => structuredClone(value);
const hash = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const own = (value, key) => Object.hasOwn(value || {}, key) ? value[key] : undefined;
function put(value, key, row) { Object.defineProperty(value, key, {value:row,writable:true,enumerable:true,configurable:true}); }
function whole(value, label, min = 0) {
  if (!Number.isSafeInteger(value) || value < min) throw new TypeError(`Invalid player order ${label}`);
  return value;
}
function id(value, label, max = 96) {
  if (typeof value !== 'string' || !new RegExp(`^[a-zA-Z0-9_-]{1,${max}}$`).test(value)
    || Object.hasOwn(Object.prototype, value)) throw new TypeError(`Unsupported player order ${label}`);
  return value;
}
const fail = reason => ({ok:false,reason});
const actor = (world, owner) => world.agents.get(typeof owner === 'string' ? owner : owner?.id);
const total = (a,b) => whole(a + b,'total');
function validateResult(result) {
  if (!result || result.ok!==true || Array.isArray(result)) throw new Error('Invalid player order result');
  const numeric=new Set(['boughtQty','restingQty','spent','escrow','setupFee','debited','qty','value','tax','proceeds','refundedToShelf','silver']);
  for (const [key,value] of Object.entries(result)) {
    if (numeric.has(key)) whole(value,`result ${key}`);
    else if (key==='ok') { if (value!==true) throw new Error('Invalid player order result status'); }
    else if (key==='orderId') { if (value!==null) id(value,'result native order',64); }
    else if (key==='needId') id(value,'result need');
    else if (key==='basis') { if (!['unknown','unknown-shelf-custody'].includes(value)) throw new Error('Invalid player order result basis'); }
    else if (key==='partial') { if (typeof value!=='boolean') throw new Error('Invalid player order partial result'); }
    else if (key==='items') {
      if (!Array.isArray(value) || value.length>MAX_SKUS) throw new Error('Unbounded player order result items');
      const seen=new Set();
      for (const row of value) {
        if (!row || Object.keys(row).length!==2 || !Object.hasOwn(row,'id') || !Object.hasOwn(row,'qty'))
          throw new Error('Invalid player order result item');
        id(row.id,'result SKU',64); whole(row.qty,'result quantity',1);
        if (seen.has(row.id)) throw new Error('Duplicate player order result SKU'); seen.add(row.id);
      }
    } else throw new Error('Unsupported player order result field');
  }
}
function empty(hubId) {
  return {version:VERSION,hubId,owners:{},metrics:{needs:0,requestedQty:0,bids:0,fills:0,filledQty:0,
    claimedQty:0,claimedSilver:0,setupBurned:0,taxBurned:0,escrowPosted:0,refundToShelf:0,cancelled:0,expired:0}};
}
function state(world) { return world.activities?.playerOrders; }
function ownerState(value, ownerId, create = false) {
  let row = own(value.owners,ownerId);
  if (!row && create) { row={needs:{},head:{sequence:0,id:null,digest:null,result:null}}; put(value.owners,ownerId,row); }
  return row;
}
function needOf(world, ownerId, itemId) { return own(ownerState(state(world) || {owners:{}},ownerId)?.needs,itemId); }
function validate(raw) {
  if (!raw || raw.version !== VERSION) throw new Error('Unsupported player order snapshot');
  id(raw.hubId,'hub');
  if (!raw.owners || Array.isArray(raw.owners) || !raw.metrics) throw new Error('Invalid player order metadata');
  for (const value of Object.values(raw.metrics)) whole(value,'metric');
  for (const [ownerId,row] of Object.entries(raw.owners)) {
    id(ownerId,'owner');
    if (!row.needs || Object.keys(row.needs).length > MAX_SKUS) throw new Error('Unbounded player order needs');
    whole(row.head?.sequence,'request head');
    if (!row.head || Object.keys(row.head).some(key=>!['sequence','id','digest','result'].includes(key))) throw new Error('Invalid player order request head');
    if (row.head.sequence) {
      id(row.head.id,'request'); if (!/^[a-f0-9]{64}$/.test(row.head.digest)) throw new Error('Invalid player order request hash');
      validateResult(row.head.result);
    } else if (row.head.id!==null || row.head.digest!==null || row.head.result!==null) throw new Error('Unconfirmed player order request result');
    for (const [sku,need] of Object.entries(row.needs)) {
      id(sku,'SKU'); id(need.id,'need'); id(need.consumerId,'consumer',160);
      if (need.ownerId !== ownerId || need.itemId !== sku || need.hubId !== raw.hubId) throw new Error('Foreign player order need');
      for (const key of ['consumerSequence','targetQty','unitPrice','durationMs']) whole(need[key],key,1);
      for (const key of ['createdAt','maxOwnCash','actualDebited']) whole(need[key],key);
      if (need.actualDebited>need.maxOwnCash) throw new Error('Player order exceeded its explicit own cash cap');
      if (!['open','posted','awaiting-claim','completed','cancelled','expired'].includes(need.status)
        || !/^[a-f0-9]{64}$/.test(need.selectionHash)) throw new Error('Invalid player order need state');
      if (need.orderId !== null) id(need.orderId,'native order',64);
    }
  }
  return raw;
}
function eligible(world, sku) {
  const item=world.items.get(sku);
  return !!item && item.conditionMode === 'none' && item.category !== 'artifacts'
    && !['silver','fists',world.economy?.accountSin?.itemId].includes(sku)
    && !/(?:^|_)(?:quest|story|key)(?:_|$)/i.test(sku);
}
function rules(world, owner) {
  const config=world.economy?.auctions;
  if (!config?.rules) throw new Error('Native city auction rules unavailable');
  const resident=Number(owner.profile?.residentBonuses?.commonTradePricePct || 0);
  if (!Number.isFinite(resident)) throw new Error('Unconfirmed resident trade profile');
  return cities.rulesForSeller(config,{premium:owner.premium === true,residentPct:Math.max(0,Math.min(.2,resident))});
}
function supportedStack(world, owner, sku) {
  if (!eligible(world,sku)) return false;
  return !(owner.conditions.get(sku)?.length);
}
function covered(order) {
  whole(order.qty,'native order quantity',1); whole(order.price,'native order price',1); whole(order.escrow,'native escrow');
  return Math.min(order.qty,Number(BigInt(order.escrow)/BigInt(order.price)));
}
function available(world, owner, sku) {
  const bag=whole(owner.inventory.get(sku)||0,'owned quantity');
  const shelf=market.shelfFor(world.auction,owner.id).items.filter(row=>row.itemId===sku).reduce((n,row)=>total(n,row.qty),0);
  const funded=market.bookSide(world.auction,sku,'buy',world.now).filter(row=>row.ownerCharacterId===owner.id)
    .reduce((n,row)=>total(n,covered(row)),0);
  return {bag,shelf,funded};
}
function refresh(world, value) {
  for (const [ownerId,row] of Object.entries(value.owners)) for (const need of Object.values(row.needs)) {
    if (['completed','cancelled','expired'].includes(need.status)) continue;
    const a=actor(world,ownerId); if (!a) throw new Error('Player order owner disappeared');
    const holdings=available(world,a,need.itemId), order=need.orderId ? own(world.auction.orders,need.orderId) : null;
    if (holdings.bag >= need.targetQty) need.status='completed';
    else if (holdings.bag + holdings.shelf >= need.targetQty) need.status='awaiting-claim';
    else if (order && order.expiresAt > world.now && covered(order)) need.status='posted';
    else if (need.orderId) need.status=need.status === 'posted' && world.now >= need.createdAt + need.durationMs ? 'expired' : 'open';
  }
}
function receipt(value, ownerId, request, payload) {
  const row=ownerState(value,ownerId) || {head:{sequence:0,id:null,digest:null,result:null}};
  const sequence=whole(request?.sequence,'request sequence',1), requestId=id(request?.requestId,'request');
  const digest=hash(payload), head=row.head;
  if (sequence===head.sequence) return head.id===requestId && head.digest===digest
    ? {...clone(head.result),replay:true} : fail('request-replay-conflict');
  if (sequence!==head.sequence+1) return fail(sequence<head.sequence ? 'stale-request':'request-sequence-gap');
  return {ok:true,sequence,requestId,digest};
}
function appendEvent(world,row) {
  const txnId=`world_tx_${whole(world.sequence+1,'event sequence',1)}`; world.sequence++;
  const event={id:txnId,txnId,at:world.now,hour:world.hour,...row};
  if (world.events.length < world.options.maxEventsPerHour) world.events.push(event); else world.eventsDropped++;
  return event;
}
function createAdapter({api=require('./reward-world-model'),onStage=()=>{},onTrade=()=>{}}={}) {
  function initialize(world,{hubId}={}) {
    id(hubId,'hub');
    if (state(world)) { validate(state(world)); return state(world).hubId===hubId ? {ok:true,replay:true} : fail('hub-book-mismatch'); }
    // Use the existing activities schema so its store/refresh/restart keeps
    // this metadata and does not interpret it as an unsupported custody store.
    require('./reward-world-activities').snapshot(world);
    world.activities.playerOrders=empty(hubId); return {ok:true};
  }
  function noteNeed(world,owner,input={}) {
    return api.transaction(world,draft=>{
      const a=actor(draft,owner); if (!a) return fail('unknown-agent'); id(a.id,'owner');
      const hubId=id(input.hubId,'hub'), sku=id(input.itemId,'SKU');
      if (!eligible(draft,sku)) return fail('item-not-fungible-tradeable');
      const initialized=initialize(draft,{hubId}); if (!initialized.ok) return initialized;
      const value=state(draft), row=ownerState(value,a.id,true), old=own(row.needs,sku);
      const consumerId=id(input.consumerId,'consumer',160), consumerSequence=whole(input.consumerSequence,'consumer sequence',1);
      const targetQty=whole(input.targetQty,'need target',1), unitPrice=whole(input.unitPrice,'explicit price',1);
      const durationMs=whole(input.durationMs,'explicit horizon',1), maxOwnCash=whole(input.maxOwnCash
        ?? (old?.consumerSequence===consumerSequence ? old.maxOwnCash : a.wallet),'own cash cap');
      const native=rules(draft,a);
      if (!native.durationChoicesMs.includes(durationMs)) return fail('unsupported-native-duration');
      if (unitPrice<native.minPrice || unitPrice>native.maxPrice) return fail('native-price-limit');
      const selectionHash=hash([a.id,hubId,sku,consumerId,consumerSequence,targetQty,unitPrice,durationMs,maxOwnCash]);
      if (old && consumerSequence===old.consumerSequence) return old.selectionHash===selectionHash
        ? {ok:true,replay:true,need:clone(old)} : fail('need-replay-conflict');
      if (maxOwnCash>a.wallet) return fail('own-cash-cap-unfunded');
      if (consumerSequence!==(old?.consumerSequence||0)+1) return fail('stale-or-gapped-consumer');
      if (old && !['completed','cancelled','expired'].includes(old.status)) return fail('active-need');
      if (old?.orderId && own(draft.auction.orders,old.orderId)) return fail('prior-bid-unresolved');
      if (old?.consumerId===consumerId) return fail('consumer-id-reused');
      if (!old && Object.keys(row.needs).length>=MAX_SKUS) return fail('need-SKU-limit');
      const need={id:`need_${selectionHash.slice(0,32)}`,ownerId:a.id,hubId,itemId:sku,consumerId,consumerSequence,
        targetQty,unitPrice,durationMs,maxOwnCash,actualDebited:0,selectionHash,createdAt:draft.now,status:'open',orderId:null};
      put(row.needs,sku,need); value.metrics.needs=total(value.metrics.needs,1); value.metrics.requestedQty=total(value.metrics.requestedQty,targetQty);
      return {ok:true,need:clone(need)};
    });
  }
  function quoteBid(world,owner,itemId,{qty}={}) {
    const a=actor(world,owner), value=state(world);
    if (!a || !value) return fail('unknown-owner-or-scope'); validate(value);
    const need=needOf(world,a.id,itemId); if (!need) return fail('need-unavailable');
    if (['completed','cancelled','expired'].includes(need.status)) return fail('need-closed');
    if (!supportedStack(world,a,itemId)) return fail('item-state-unconfirmed');
    if (need.orderId && own(world.auction.orders,need.orderId)?.expiresAt>world.now) return fail('bid-already-posted');
    const holdings=available(world,a,itemId), uncovered=Math.max(0,need.targetQty-holdings.bag-holdings.shelf-holdings.funded);
    if (!uncovered) return fail('need-covered');
    const n=whole(qty ?? uncovered,'bid quantity',1), native=rules(world,a);
    if (n>uncovered || n>native.maxQtyPerOrder) return fail('native-or-needed-quantity-limit');
    const face=whole(n*need.unitPrice,'bid value'), setupFee=whole(market.setupFeeFor(n,need.unitPrice,native),'setup fee');
    const worstCaseDebit=total(face,setupFee);
    if (worstCaseDebit>Math.min(a.wallet,Math.max(0,need.maxOwnCash-need.actualDebited))) return fail('insufficient-personal-cash');
    if (market.ordersOf(world.auction,a.id,world.now).length>=native.maxOrdersPerTrader
      || market.activeOrders(world.auction,world.now).length>=native.maxOrders) return fail('native-order-limit');
    const plan={hubId:value.hubId,ownerId:a.id,itemId,needId:need.id,qty:n,price:need.unitPrice,durationMs:need.durationMs,
      setupFee,worstCaseDebit};
    plan.quoteId=hash([plan,a.wallet,need.selectionHash,need.actualDebited,world.now,Object.values(world.auction.orders),
      market.shelfFor(world.auction,a.id),native]);
    return {ok:true,...plan};
  }
  function atomic(world,owner,kind,request,payload,mutate) {
    const a=actor(world,owner); if (!a || !state(world)) return fail('unknown-owner-or-scope');
    id(a.id,'owner');
    validate(state(world));
    const pre=receipt(state(world),a.id,request,[kind,payload]); if (!pre.ok || pre.replay) return pre;
    return api.transaction(world,draft=>{
      const checked=receipt(state(draft),a.id,request,[kind,payload]); if (!checked.ok || checked.replay) return checked;
      const result=operations.run(draft,a.id,'player-order',()=>mutate(draft,()=>actor(draft,a.id)),{auction:true});
      if (!result?.ok) return result;
      onStage('after-budget',draft,kind);
      validateResult(result);
      ownerState(state(draft),a.id,true).head={sequence:checked.sequence,id:checked.requestId,digest:checked.digest,result:clone(result)};
      return result;
    });
  }
  function placeBid(world,owner,quote,request) {
    return atomic(world,owner,'place',request,quote,draft=>{
      const a=actor(draft,owner), current=quoteBid(draft,a,quote.itemId,{qty:quote.qty});
      if (!current.ok) return current;
      if (current.quoteId!==quote.quoteId) return fail('stale-bid-quote');
      whole(draft.auction.counter+1,'native order counter',1);
      const result=market.placeBuyOrder(draft.auction,{ownerCharacterId:a.id,ownerName:a.id,itemId:quote.itemId,
        category:draft.items.get(quote.itemId).category,qty:quote.qty,price:quote.price,durationMs:quote.durationMs},rules(draft,a),draft.now);
      if (!result.ok) return fail(result.error);
      onStage('after-native-place',draft,'place');
      const debit=total(total(result.spent,result.escrow),result.setupFee);
      const paid=api.debit(draft,a,debit,{kind:'transfer',id:'player-bid-funding',from:'auction'});
      if (!paid.ok) throw new Error(paid.reason);
      for (const bought of result.bought) market.creditShelfItems(draft.auction,a.id,[{...bought,reason:'bought'}],draft.now);
      const value=state(draft), need=needOf(draft,a.id,quote.itemId); need.orderId=result.order?.id||null;
      need.actualDebited=total(need.actualDebited,debit);
      need.status=result.order ? 'posted':'awaiting-claim';
      value.metrics.bids=total(value.metrics.bids,1); value.metrics.setupBurned=total(value.metrics.setupBurned,result.setupFee);
      value.metrics.escrowPosted=total(value.metrics.escrowPosted,result.escrow);
      for (const fill of result.fills) {
        value.metrics.fills=total(value.metrics.fills,1); value.metrics.filledQty=total(value.metrics.filledQty,fill.qty);
        value.metrics.taxBurned=total(value.metrics.taxBurned,fill.tax);
        appendEvent(draft,{kind:'trade',source:'auction',buyerId:a.id,sellerId:fill.sellerCharacterId,
          buyerAccountId:a.accountId,sellerAccountId:actor(draft,fill.sellerCharacterId)?.accountId||fill.sellerCharacterId,
          itemId:quote.itemId,qty:fill.qty,unitPrice:fill.price,tax:fill.tax,fee:0,condition:100,
          system:fill.sellerCharacterId.startsWith('system_')});
      }
      appendEvent(draft,{kind:'player-buy-order',agentId:a.id,needId:need.id,orderId:need.orderId,
        itemId:quote.itemId,qty:quote.qty,price:quote.price,setupFee:result.setupFee,escrow:result.escrow,spent:result.spent});
      return {ok:true,orderId:need.orderId,needId:need.id,boughtQty:result.boughtQty,restingQty:result.restingQty,
        spent:result.spent,escrow:result.escrow,setupFee:result.setupFee,debited:debit,basis:'unknown-shelf-custody'};
    });
  }
  function producerBids(world,owner,itemId=null) {
    const a=actor(world,owner), value=state(world); if (!a || !value) return []; validate(value);
    const rows=itemId ? market.bookSide(world.auction,itemId,'buy',world.now) : market.activeOrders(world.auction,world.now).filter(row=>row.side==='buy');
    return rows.filter(row=>row.ownerCharacterId!==a.id && actor(world,row.ownerCharacterId) && eligible(world,row.itemId))
      .flatMap(row=>covered(row)>0 ? [{kind:'auction-buy',id:row.id,hubId:value.hubId,itemId:row.itemId,buyerId:row.ownerCharacterId,
        unitPrice:row.price,coveredQty:covered(row),expectedQty:row.qty,expiresAt:row.expiresAt}] : []).map(clone);
  }
  function fulfillBid(world,owner,parent,qty,request) {
    whole(qty,'fill quantity',1);
    return atomic(world,owner,'fill',request,{parent,qty},(draft,getActor)=>{
      const a=getActor(), order=own(draft.auction.orders,parent.id);
      if (!order || order.side!=='buy' || order.expiresAt<=draft.now) return fail('bid-unavailable');
      if (parent.hubId!==state(draft).hubId || parent.itemId!==order.itemId || parent.unitPrice!==order.price
        || parent.expectedQty!==order.qty || parent.buyerId!==order.ownerCharacterId) return fail('stale-parent-bid');
      if (order.ownerCharacterId===a.id) return fail('self-trade');
      if (!actor(draft,order.ownerCharacterId)) return fail('buyer-outside-exercised-scope');
      if (!supportedStack(draft,a,order.itemId)) return fail('item-state-unconfirmed');
      const owned=whole(a.inventory.get(order.itemId)||0,'owned fill quantity');
      if (owned<qty) return fail('insufficient-personal-items');
      if (qty>covered(order)) return fail('bid-coverage-reduced');
      const result=market.takeBuyOrder(draft.auction,order.id,a.id,qty,[],rules(draft,a),draft.now);
      if (!result.ok) return fail(result.error);
      onStage('after-native-fill',draft,'fill');
      // Core's private removeItems has no exported transfer-to-shelf primitive.
      // Only stateless stacks are admitted, so this exact decrement moves
      // custody without fabricating a consumed or newly-created item flow.
      const remaining=owned-result.qty;
      if (remaining) a.inventory.set(order.itemId,remaining); else a.inventory.delete(order.itemId);
      const paid=api.credit(draft,a,result.proceeds,{kind:'transfer',id:'player-bid-sale',from:'auction'});
      if (!paid.ok) throw new Error(paid.reason);
      const value=state(draft); value.metrics.fills=total(value.metrics.fills,1); value.metrics.filledQty=total(value.metrics.filledQty,result.qty);
      value.metrics.taxBurned=total(value.metrics.taxBurned,result.tax); refresh(draft,value);
      const settlement=appendEvent(draft,{kind:'trade',source:'auction',buyerId:order.ownerCharacterId,sellerId:a.id,
        buyerAccountId:actor(draft,order.ownerCharacterId).accountId,sellerAccountId:a.accountId,
        itemId:order.itemId,qty:result.qty,unitPrice:result.price,tax:result.tax,fee:0,condition:100});
      // The accepted settlement exists even when the diagnostic log is full.
      // A synchronous parent may bind evidence to this exact native frame.
      onTrade(settlement,draft,'fill');
      return {ok:true,orderId:parent.id,qty:result.qty,value:result.value,tax:result.tax,proceeds:result.proceeds,basis:'unknown-shelf-custody'};
    });
  }
  function cancelBid(world,owner,itemId,request) {
    return atomic(world,owner,'cancel',request,{itemId},draft=>{
      const a=actor(draft,owner), need=needOf(draft,a.id,itemId), order=need?.orderId && own(draft.auction.orders,need.orderId);
      if (!order || order.side!=='buy') return fail('bid-unavailable');
      const returned=order.escrow, result=market.cancelOrder(draft.auction,order.id,a.id,draft.now);
      if (!result.ok) return fail(result.error);
      onStage('after-native-cancel',draft,'cancel');
      const value=state(draft); need.status='cancelled'; value.metrics.cancelled=total(value.metrics.cancelled,1);
      value.metrics.refundToShelf=total(value.metrics.refundToShelf,returned);
      return {ok:true,orderId:order.id,refundedToShelf:returned};
    });
  }
  function expire(world) {
    if (!state(world)) return fail('scope-unavailable');
    return api.transaction(world,draft=>{
      const resolved=market.expireOrders(draft.auction,draft.economy.auctions.rules,draft.now);
      onStage('after-native-expire',draft,'expire');
      const value=state(draft);
      for (const order of resolved) {
        value.metrics.expired=total(value.metrics.expired,1);
        if (order.side==='buy') value.metrics.refundToShelf=total(value.metrics.refundToShelf,order.escrow);
      }
      refresh(draft,value); return {ok:true,expired:resolved.length};
    });
  }
  function claim(world,owner,request,{maxQty=Number.MAX_SAFE_INTEGER,maxSilver=Number.MAX_SAFE_INTEGER,itemId=null}={}) {
    whole(maxQty,'claim quantity'); whole(maxSilver,'claim silver');
    return atomic(world,owner,'claim',request,{maxQty,maxSilver,itemId},(draft,getActor)=>{
      const a=getActor(), shelf=market.shelfFor(draft.auction,a.id), rows=[], claimed=new Map(); let left=maxQty;
      const supported=row=>eligible(draft,row.itemId) && !row.records.length && (row.condition===undefined || row.condition===100);
      // shelfFor has already applied native shelfItemCondition validation.
      // commitShelfClaim matches this exact key, without runtime identity.
      const nativeKey=row=>JSON.stringify([row.itemId,row.at,row.condition??null]), groups=new Map();
      for (const row of shelf.items) {
        const key=nativeKey(row), group=groups.get(key)||[]; group.push(row); groups.set(key,group);
      }
      for (const row of shelf.items) {
        if (!left || itemId && row.itemId!==itemId || !supported(row)) continue;
        if (!claimed.has(row.itemId) && claimed.size>=MAX_SKUS) continue;
        if (groups.get(nativeKey(row)).some(sibling=>!supported(sibling))) return fail('ambiguous-native-claim-key');
        if (!supportedStack(draft,a,row.itemId)) return fail('item-state-unconfirmed');
        const take=Math.min(left,row.qty); rows.push({...row,qty:take}); left-=take;
        claimed.set(row.itemId,total(claimed.get(row.itemId)||0,take));
      }
      const aggregate=[...claimed].map(([id,qty])=>({id,qty}));
      const silver=Math.min(shelf.silver,maxSilver);
      if (!silver && !rows.length) return fail('nothing-supported-to-claim');
      whole(a.wallet+silver,'claimed wallet');
      for (const row of aggregate) whole((a.inventory.get(row.id)||0)+row.qty,'claimed inventory');
      const paid=api.credit(draft,a,silver,{kind:'transfer',id:'player-order-claim',from:'auction'});
      if (!paid.ok) throw new Error(paid.reason);
      for (const row of aggregate) {
        const granted=api.grantItems(draft,a,[row],{source:null});
        if (!granted.ok) throw new Error(granted.reason);
      }
      market.commitShelfClaim(draft.auction,a.id,{silver,items:rows}); onStage('after-native-claim',draft,'claim');
      const value=state(draft), quantity=rows.reduce((n,row)=>total(n,row.qty),0);
      value.metrics.claimedQty=total(value.metrics.claimedQty,quantity); value.metrics.claimedSilver=total(value.metrics.claimedSilver,silver);
      refresh(draft,value);
      return {ok:true,silver,items:aggregate,basis:'unknown',partial:silver<shelf.silver||quantity<shelf.items.reduce((n,row)=>n+row.qty,0)};
    });
  }
  function snapshot(world) { return state(world) ? clone(validate(state(world))) : null; }
  function restore(world,raw=state(world)) {
    if (!raw) return {ok:true}; validate(raw);
    for (const [ownerId,row] of Object.entries(raw.owners)) {
      if (!actor(world,ownerId)) throw new Error('Restored player order owner unavailable');
      for (const need of Object.values(row.needs)) if (need.createdAt>world.now) throw new Error('Player order need time moved backwards');
    }
    if (raw!==state(world)) { world.activities ||= {}; world.activities.playerOrders=clone(raw); }
    return {ok:true};
  }
  return {initialize,noteNeed,quoteBid,placeBid,producerBids,fulfillBid,cancelBid,expire,claim,snapshot,restore,rebind:restore,
    coverage:()=>({version:VERSION,scope:'standalone-exercised-player-orders',actorIntegration:false,fullServerCoverage:false,
      pricePolicy:'Explicit caller cap/horizon only; no price discovery or profitability claim',
      itemBasis:'Unknown through shelf-first delivery and claim; no fabricated same-frame purchase debit',
      limitations:['Single explicitly named modeled hub, no geography/carry/slots','No actor demand generation or production-parent integration',
        'No paid shelf-to-bag provenance bridge','Only fungible stacks without condition/runtime metadata; other shelf rows are retained',
        'Module sourceFiles is a dependency hint, not runner source-closure certification']} )};
}
function sourceFiles() { return ['tools/reward-world-player-orders.js','src/server/faction-market.js','src/server/city-auctions.js','tools/reward-world-activities.js',
  'tools/reward-world-budget-operations.js','tools/reward-world-budget.js','tools/reward-world-model.js']; }
module.exports={VERSION,MAX_SKUS,createAdapter,eligible,sourceFiles};
