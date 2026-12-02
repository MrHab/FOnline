'use strict';
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const plots=require('../src/server/crafting-plots'),activities=require('./reward-world-activities');
const resources=require('./reward-world-resources'),budget=require('./reward-world-budget');
const ROOT=path.resolve(__dirname,'..'),frames=new WeakSet();
const enabled=w=>w.options.stationAccessMode==='native-plots';
const owner=(w,a)=>w.agents.get(typeof a==='string'?a:a?.id);
const fail=reason=>({ok:false,reason,nativePlotRefusal:true});
let native;
function declaration(source,name,constant=false){
 const start=source.indexOf(`${constant?'const':'function'} ${name}${constant?' =':'('}`);assert(start>=0,`Missing native ${name}`);
 for(let end=source.indexOf(constant?';':'}',start);end>=0;end=source.indexOf(constant?';':'}',end+1)){
  const code=source.slice(start,end+1);try{new vm.Script(code);return code;}catch(e){if(!(e instanceof SyntaxError))throw e;}
 }throw Error(`Unterminated native ${name}`);
}
function runtime(catalogs){
 if(native)return native;
 native=resources.createResourceRuntime({catalogs});
 const source=fs.readFileSync(path.join(ROOT,'server.js'),'utf8'),c=native.context;c.path=path;
 for(const name of ['SERVER_CRAFT_STATION_TOKENS','SERVER_CRAFT_STATION_MODELS','SERVER_CRAFT_STATION_MODEL_KEYS'])
  vm.runInContext(declaration(source,name,true),c);
 for(const name of ['locationObjectModelRef','serverCraftingObjectStationIds','serverCraftingObjectText','serverCraftingObjectMatchesStation','serverCityRefinesRecipe'])
  vm.runInContext(declaration(source,name),c);
 c.KROMKA_FIELD_RECIPE_INDEXES={byId:Object.fromEntries(catalogs.recipeCatalog.recipes.map(r=>[r.id,r]))};
 native.enabled=new Set(resources.enabledLocations(native).enabledLocationIds);
 return native;
}
function validateOptions(w){
 if(w.options.plotBudgetMode!==undefined&&!['legacy','native'].includes(w.options.plotBudgetMode))throw Error('Invalid plot budget mode');
 if(w.options.plotBudgetMode==='native'&&['budgetMode','stationAccessMode','progressionMode','sourceMode'].some((key,i)=>w.options[key]!==['native','native-plots','native','authored'][i]))throw Error('Native plot budget requires native costs, plots, professions and authored sources');
 if(w.options.stationAccessMode!==undefined&&!['declared','native-plots'].includes(w.options.stationAccessMode))throw Error('Invalid station access mode');
 if(enabled(w)&&w.options.sourceMode!=='authored')throw Error('Native plot crafting requires authored sources');
}
function validateRefs(w){
 for(const a of w.agents.values()){
  const refs=a.stationRefs;if(!refs||typeof refs!=='object'||Array.isArray(refs)||Object.keys(refs).length>7)throw Error('Invalid saved station refs');
  for(const [station,r]of Object.entries(refs)){
   if(!w.economy.plots.stationCosts[station]||!r||Object.keys(r).sort().join()!==['locationId','objectId','plotId'].sort().join())throw Error('Invalid station reference');
   for(const key of ['locationId','objectId','plotId'])if(typeof r[key]!=='string'||!r[key]||r[key].length>170||!/^[a-zA-Z0-9_-]+$/.test(r[key]))throw Error('Invalid station identity');
  }
 }
}
function initialize(w){
 validateOptions(w);if(!enabled(w))return;
 validateRefs(w);activities.snapshot(w);
 // The authoritative server reflects an already existing, matched object on
 // first interaction. This records T1 infrastructure, never builds a vacant lot.
 const n=runtime(w.catalogs);let openingRecords=0;
 for(const a of w.agents.values())for(const [station,ref]of Object.entries(a.stationRefs)){
  const base=n.locations[ref.locationId];
  if(!base||!n.enabled.has(ref.locationId)||w.economy.plots.excludedLocations.includes(ref.locationId)||base.privateInstance||['clanBase','personalBase','tutorial'].includes(base.kind))continue;
  const loc=n.context.ZONE_RUNTIME.cityDefinition(ref.locationId,base,[])||base;
  const object=(loc.objects||[]).find(o=>o.id===ref.objectId);
  if(!object||object.interactive?.clanModule||!n.context.serverCraftingObjectMatchesStation(object,station))continue;
  const objectId=object.interactive?.plotId||object.id;
  if(plots.plotIdFor(ref.locationId,objectId)!==ref.plotId)continue;
  const existed=!!w.activities.plots.plots[ref.plotId];
  plots.ensurePlot(w.activities.plots,w.economy.plots,{locationId:ref.locationId,objectId,station});
  if(!existed)openingRecords++;
 }
 const certified=w.options.plotBudgetMode==='native';
 if(certified)require('./reward-world-plot-budget').validateOptions(w);
 else if(w.budget)budget.invalidateScope(w,'native-plot-craft-cost-adapter-unconfirmed');
 w.coverage={...w.coverage,stationAccess:{mode:'native-plots',costCertified:certified,openingRecords,
  scope:'explicit existing native-matched objects plus paid plot stations; native fuzzy matcher is not proof of authored bench intent, reachability or line of sight; no investment policy'}};
}
// Validation only: native canonicalization and aggregate refresh run on new
// objects, never replace or repair a saved owner, price entitlement or ledger.
function validateSavedPlots(w){
 const s=w.activities,config=w.economy.plots;
 const whole=(value,label)=>{if(!Number.isSafeInteger(value)||value<0)throw Error(`Invalid saved native plot ${label}`);return value;};
 const dict=(value,label)=>{if(!value||typeof value!=='object'||Array.isArray(value))throw Error(`Invalid saved native plot ${label}`);return value;};
 const same=(value,canonical,label)=>assert.deepStrictEqual(value,canonical,`Noncanonical saved native plot ${label}`);
 const canonical=plots.normalizeCraftingPlotState(s.plots,config);
 same(s.plots,canonical,'store');
 dict(s.plots.metrics,'metrics');for(const [key,value]of Object.entries(s.plots.metrics))whole(value,`metric ${key}`);
 for(const [key,plot]of Object.entries(s.plots.plots)){
  if(!plot.locationId||!plot.objectId||plot.id!==key||plots.plotIdFor(plot.locationId,plot.objectId)!==key)throw Error('Invalid saved native plot identity');
  for(const field of ['leaseStartsAt','leaseEndsAt','auctionEndsAt','earned','upgradeFees'])whole(plot[field],field);
  if(plot.lessee&&plot.leaseEndsAt<plot.leaseStartsAt)throw Error('Invalid saved native plot lease interval');
  if(plot.bid){whole(plot.bid.amount,'bid amount');whole(plot.bid.at,'bid time');if(plot.bid.amount===0||plot.auctionEndsAt<plot.bid.at)throw Error('Invalid saved native plot bid interval');}
  for(const [id,qty]of Object.entries(plot.stationCost||{}))if(whole(qty,`station material ${id}`)===0)throw Error('Empty saved native plot material');
  for(const refund of [plot.stationRefund,...(plot.stationUpgradeRefunds||[])].filter(Boolean)){
   whole(refund.amount,'frozen refund');for(const [id,value]of Object.entries(refund.prices))whole(value,`frozen price ${id}`);
  }
  if(Object.hasOwn(plot,'stationRefund'))whole(plots.stationRefundValue(plot),'total frozen refund');
 }
 for(const amount of Object.values(s.plots.payouts))whole(amount,'payout');
 whole(s.extraIssued,'extra issued');whole(s.extraBurned,'extra burned');
 const computed=activities.snapshot({activities:structuredClone(s)});
 for(const field of ['issued','burned','transferred','custody']){whole(s.monetary?.[field],`aggregate ${field}`);whole(computed.monetary[field],`computed ${field}`);}
 dict(s.itemCustody,'item custody');for(const [id,qty]of Object.entries(s.itemCustody))whole(qty,`item custody ${id}`);
 same(s.monetary,computed.monetary,'monetary aggregate');same(s.itemCustody,computed.itemCustody,'item custody aggregate');
}

function restore(w){
 validateOptions(w);if(!enabled(w))return;
 validateRefs(w);if(w.activities?.version!==1||!w.activities.plots?.plots)throw Error('Missing native plot store');
 validateSavedPlots(w);
 if(w.options.plotBudgetMode==='native'){
  require('./reward-world-plot-budget').validateOptions(w);
  if(!w.budget?.manifest.plotBudget)throw Error('Missing native-plot budget policy identity');
 }else if(w.budget&&!w.budget.manifest.unresolved.includes('native-plot-craft-cost-adapter-unconfirmed'))throw Error('Unconfirmed native-plot budget scope');
}
function resolve(w,a,recipe){
 const who=owner(w,a),ref=who?.stationRefs?.[recipe.station];if(!ref)return fail('station-reference-missing');
 const n=runtime(w.catalogs),base=n.locations[ref.locationId];
 if(!base||!n.enabled.has(ref.locationId)||w.economy.plots.excludedLocations.includes(ref.locationId)||base.privateInstance||['clanBase','personalBase','tutorial'].includes(base.kind))return fail('station-location-unavailable');
 const plot=w.activities?.plots?.plots?.[ref.plotId];if(!plot)return fail('station-plot-missing');
 if(plot.id!==ref.plotId||plot.locationId!==ref.locationId||plots.plotIdFor(ref.locationId,plot.objectId)!==ref.plotId||plot.station!==recipe.station)return fail('station-plot-mismatch');
 if(plot.bid&&plot.auctionEndsAt<=w.now)return fail('station-settlement-due');
 const built=Object.values(w.activities.plots.plots).filter(p=>p.locationId===ref.locationId&&p.station).map(p=>({plotId:p.objectId,station:p.station}));
 const loc=n.context.ZONE_RUNTIME.cityDefinition(ref.locationId,base,built)||base;
 const object=(loc.objects||[]).find(o=>o.id===ref.objectId);
 if(!object||!n.context.serverCraftingObjectMatchesStation(object,recipe.station))return fail('station-object-missing-or-wrong');
 if((object.interactive?.plotId||object.id)!==plot.objectId)return fail('station-object-plot-mismatch');
 if(object.interactive?.clanModule)return fail('station-clan-access-unmodeled');
 const effects=plots.stationEffects(plot),craftMaxTier=effects.craftMaxTier||1;
 if(require('../src/server/kromka-tiers').requiredStationTier(w.catalogs.config,recipe)>craftMaxTier)return fail('station-tier-locked');
 const quote=plots.plotCraftFee(plot,w.economy.plots,who.id,w.items.get(recipe.output.id).basePrice*recipe.output.qty,recipe.silverFee,w.now);
 return {ok:true,plotId:plot.id,locationId:ref.locationId,objectId:ref.objectId,station:recipe.station,craftMaxTier,
  buildingTier:plot.buildingTier,quote,specialized:n.context.serverCityRefinesRecipe(ref.locationId,recipe.id)};
}
function stationObjects(w,locationId){
 const n=runtime(w.catalogs),base=n.locations[locationId];if(!base||!n.enabled.has(locationId))return [];
 const built=Object.values(w.activities?.plots?.plots||{}).filter(p=>p.locationId===locationId&&p.station).map(p=>({plotId:p.objectId,station:p.station}));
 return (n.context.ZONE_RUNTIME.cityDefinition(locationId,base,built)||base).objects||[];
}
function cityIds(catalogs){
 const n=runtime(catalogs);
 return [...new Set(n.context.ZONE_RUNTIME.cities().map(city=>city.locationId)
  .filter(id=>n.enabled.has(id)&&n.locations[id]))].sort();
}
function budgetLocation(w,locationId){
 const n=runtime(w.catalogs),base=n.locations[locationId];
 if(!base||!cityIds(w.catalogs).includes(locationId)||w.economy.plots.excludedLocations.includes(locationId)
  ||base.privateInstance||['clanBase','personalBase','tutorial'].includes(base.kind))return null;
 const built=Object.values(w.activities?.plots?.plots||{}).filter(p=>p.locationId===locationId&&p.station)
  .map(p=>({plotId:p.objectId,station:p.station}));
 return n.context.ZONE_RUNTIME.cityDefinition(locationId,base,built)||base;
}
function matchesStation(catalogs,object,stationId){
 return runtime(catalogs).context.serverCraftingObjectMatchesStation(object,stationId);
}
function createAdapter({api}){
 function wrap(w,a,id,options,mutate){
  let outcome;const accepted=api.transaction(w,draft=>{
   frames.add(draft);try{outcome=mutate(draft);}finally{frames.delete(draft);}
   return outcome?.ok===false&&!outcome.pending?outcome:{ok:true};
  });return accepted.ok?outcome:accepted;
 }
 function payFee(w,a,resolved,amount){
  if(!amount)return;
  const actor=owner(w,a),s=w.activities,plot=s.plots.plots[resolved.plotId];
  if(resolved.quote.payee){
   const paid=api.debit(w,actor,amount,{kind:'transfer',id:'station-craft',from:'world-activities'});if(!paid.ok)throw Error(paid.reason);
   plots.creditPayout(s.plots,resolved.quote.payee,amount);plot.earned+=amount;
  }else{
   const paid=api.burn(w,actor,amount,{kind:'issue',id:'station-craft',from:'world-activities'});if(!paid.ok)throw Error(paid.reason);
   plots.recordUnleasedCraftFee(s.plots,amount);
  }
  activities.snapshot(w);
  if(resolved.quote.payee&&w.options.plotBudgetMode==='native')require('./reward-world-plot-budget').deliverPayout(w,
   {payeeId:resolved.quote.payee,payerId:actor.id,trigger:'craft-fee'},api);
 }
 return {wrap,payFee};
}
function sourceFiles(catalogs){const n=runtime(catalogs);return [...new Set([module.exports.candidateSourceFile||__filename,...n.files,
 path.join(ROOT,'src/server/crafting-plots.js'),path.join(ROOT,'src/server/building-tiers.js'),path.join(ROOT,'data/kromka/building-tiers.json'),path.join(ROOT,'tools/reward-world-activities.js'),path.join(ROOT,'tools/reward-world-plot-budget.js'),path.join(ROOT,'tools/reward-world-station-budget-view.js'),path.join(ROOT,'tools/reward-world-station-investment.js')])].sort();}
module.exports={enabled,active:w=>frames.has(w),validateOptions,initialize,restore,resolve,createAdapter,sourceFiles,
 stationObjects,cityIds,budgetLocation,matchesStation,
 // Read-only references for focused fixtures: no ensure/build/payment occurs.
 location:(catalogs,id)=>runtime(catalogs).locations[id],candidateSourceFile:null};
