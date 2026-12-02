'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const tier=require('../src/server/kromka-tiers');
const root=path.resolve(__dirname,'..'),catalog=tier.readTieredCatalogs(path.join(root,'data')).itemCatalog;
const index=new Map(catalog.items.map(i=>[i.id,i]));
const cities=fs.readdirSync(path.join(root,'data/locations')).filter(f=>f.endsWith('.json')).map(f=>JSON.parse(fs.readFileSync(path.join(root,'data/locations',f),'utf8'))).filter(l=>l.objects?.some(o=>o.entity?.service==='auction'));
assert.equal(cities.length,6);for(const item of catalog.items)assert(Number.isSafeInteger(item.basePrice)&&item.basePrice>=0,item.id+': invalid base price');
const saves=JSON.parse(fs.readFileSync(path.join(root,'data/saves.json'),'utf8'));
const report={readOnly:true,catalogueItems:catalog.items.length,cities:[],errors:[],seedPriceDifferences:[]};
for(const city of cities){
 const book=saves.markets?.books?.[city.id],orders=Object.values(book?.orders||{}),active=orders.filter(o=>o.expiresAt>Date.now()&&o.qty>0),sell=active.filter(o=>o.side==='sell');
 for(const order of orders){if(!index.has(order.itemId)||!Number.isSafeInteger(order.price)||order.price<1||!Number.isSafeInteger(order.qty)||order.qty<0)report.errors.push({city:city.id,itemId:order.itemId,invalid:'SKU/price/quantity'});}
 for(const order of sell.filter(o=>o.ownerCharacterId==='system_bootstrap')){const expected=Math.max(1,Math.ceil(index.get(order.itemId).basePrice*1.15));if(order.price!==expected)report.seedPriceDifferences.push({city:city.id,itemId:order.itemId,price:order.price,currentStarterPrice:expected});}
 report.cities.push({id:city.id,name:city.name,savedOrders:orders.length,activeSellOrders:sell.length,stockedItems:new Set(sell.map(o=>o.itemId)).size,minAsk:sell.length?Math.min(...sell.map(o=>o.price)):null,maxAsk:sell.length?Math.max(...sell.map(o=>o.price)):null});
}
const folder=path.join(root,'../FOnline-work-runtime/auction-review');fs.mkdirSync(folder,{recursive:true});fs.writeFileSync(path.join(folder,'saved-market-audit.json'),JSON.stringify(report,null,2)+'\n');fs.writeFileSync(path.join(folder,'item-catalogue.json'),JSON.stringify(catalog));
console.log(JSON.stringify(report));assert.equal(report.errors.length,0,'Invalid saved market rows; inspect read-only report');
