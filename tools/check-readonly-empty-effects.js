'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const instances=require('../src/server/artifact-instances'),artifacts=require('../src/server/artifact-effects');
const culinary=require('../src/server/culinary');
const catalog=instances.prepareArtifactCatalog(JSON.parse(fs.readFileSync(path.join(__dirname,'../data/artifacts.json'))));
const food=require('../src/server/kromka-tiers').readTieredCatalogs(path.join(__dirname,'../data')).culinaryConfig;
const source=fs.readFileSync(path.join(__dirname,'../server.js'),'utf8');
const start=source.indexOf('const SERVER_READONLY_EMPTY_EFFECTS ='),end=source.indexOf('\nfunction serverCarryCapacity(',start);
let calculations=0,foodExpired=0,ctx;
ctx=vm.createContext({Object,Array,Map,WeakMap,Number,String,Math,
 KROMKA_ARTIFACT_CATALOG:catalog,KROMKA_CULINARY_CATALOG:food,
 calculateArtifactEffects:(...args)=>{calculations++;return artifacts.calculateArtifactEffects(...args);},
 artifactEffectBenefitSign:instances.artifactEffectBenefitSign,
 serverCachedResidentBonuses:p=>({artifactPenaltyPct:p.penalty||0}),
 clamp:(v,a,b)=>Math.max(a,Math.min(b,v)),
 culinary:{...culinary,foodEffects:(config,p)=>culinary.foodEffects(config,p,ctx.now)},
 io:{to:()=>({emit(){}})},emitAuthoritativePlayerState:()=>foodExpired++,now:500000});
assert(start>=0&&end>start);vm.runInContext(source.slice(start,end),ctx);
const regenStart=source.indexOf('function updateServerArtifactRegeneration(');
vm.runInContext(source.slice(regenStart,source.indexOf('\n}',regenStart)+2),ctx);
const plain=value=>JSON.parse(JSON.stringify(value));
const empty={artifactSlots:[],hp:80,maxHp:100};
const shared=ctx.serverArtifactEffects(empty,true),firstCount=calculations;
for(let i=0;i<10000;i++)assert.equal(ctx.serverArtifactEffects(empty,true),shared);
assert.equal(calculations,firstCount,'Warm empty readers rebuilt artifact effects');
for(const penalty of [0,-.05,-.25,-.5,.2]){
 const p={artifactSlots:[],penalty};
 assert.deepEqual(plain(ctx.serverArtifactEffects(p,true)),plain(ctx.serverArtifactEffects(p)));
 assert.equal(ctx.serverArtifactEffects(p,true),ctx.serverArtifactEffects({...p},true));
}
assert(Object.isFrozen(shared));assert(Object.isFrozen(shared.flags));assert(Object.isFrozen(shared.caps));assert(Object.isFrozen(shared.artifactRecordIds));
assert.throws(()=>shared.resistances.ballistic=99,TypeError);
const mutable=ctx.serverArtifactEffects(empty);
mutable.resistances.ballistic=99;mutable.flags.changed=true;mutable.caps.speedPct=99;mutable.artifactRecordIds.push('foreign');
assert.equal(shared.resistances.ballistic,0);assert.equal(shared.flags.changed,undefined);assert.equal(shared.artifactRecordIds.length,0);
assert.notEqual(shared.caps.speedPct,99);
ctx.updateServerArtifactRegeneration(empty,ctx.now,shared);
assert.equal(empty.hp,80);assert.equal(empty.lastArtifactRegenAt,ctx.now);
let comparisons=0;
for(const type of catalog.types){
 const id='record_'+type.id,record={id,typeId:type.id,itemId:type.itemId,recordVersion:instances.RECORD_VERSION,
   stabilized:true,revealed:true,hot:false,tier:type.baseTier||1,seed:'empty-cache-'+type.id};
 const p={equipment:{artifactBelt:'artifactBelt4'},inventory:[{id:type.itemId,qty:1}],artifactRecords:[record],artifactSlots:[id],penalty:-.25};
 for(const mutate of [()=>{},()=>record.hot=true,()=>record.hot=false,()=>p.inventory[0].qty=0,
   ()=>p.inventory[0].qty=1,()=>record.revealed=false,()=>record.revealed=true,()=>p.artifactSlots[0]='']){
  mutate();const before=calculations,readonly=ctx.serverArtifactEffects(p,true);
  assert.equal(calculations,before+1,'Nonempty slots used an empty snapshot');
  assert.deepEqual(plain(readonly),plain(ctx.serverArtifactEffects(p)));comparisons++;
 }
 p.artifactSlots.length=0;assert.deepEqual(plain(ctx.serverArtifactEffects(p,true)),plain(ctx.serverArtifactEffects(p)));
}
const definition=culinary.mealDefinition(food,culinary.canonicalItemId(food,'meal_'+food.species[0].id));
assert(definition);
const fed={artifactSlots:[],hp:50,maxHp:100,foodBuff:{itemId:definition.itemId,consumedAt:ctx.now,expiresAt:ctx.now+definition.durationMs}};
const active=ctx.serverArtifactEffects(fed,true);assert(!Object.isFrozen(active));
assert.deepEqual(plain(active),plain(ctx.serverArtifactEffects(fed)));
ctx.now=fed.foodBuff.expiresAt+1;ctx.updateServerArtifactRegeneration(fed,ctx.now,active);
assert.equal(fed.foodBuff,null);assert.equal(foodExpired,1);
assert.deepEqual(plain(active),plain(ctx.serverArtifactEffects(fed)),'Food expiry retained old modifiers');
assert.equal(ctx.serverArtifactEffects(fed,true),shared);
for(let i=0;i<100;i++)ctx.serverArtifactEffects({artifactSlots:[],penalty:-i/200},true);
assert(vm.runInContext('SERVER_READONLY_EMPTY_EFFECTS.get(KROMKA_ARTIFACT_CATALOG).size<=16',ctx));
const mutableCatalog=JSON.parse(JSON.stringify(catalog));ctx.KROMKA_ARTIFACT_CATALOG=mutableCatalog;
const before=calculations;ctx.serverArtifactEffects(empty,true);ctx.serverArtifactEffects(empty,true);
assert.equal(calculations,before+2,'Mutable catalog reused a stale baseline');
mutableCatalog.rules.maxCarryBonusKg=17;assert.equal(ctx.serverArtifactEffects(empty,true).caps.carryKg,17);
Object.freeze(mutableCatalog);mutableCatalog.rules.maxCarryBonusKg=18;
assert.equal(ctx.serverArtifactEffects(empty,true).caps.carryKg,18,'Mutable nested rules reused a stale baseline');
console.log(`Readonly empty effects PASS: 10000 warm reads, ${comparisons} live artifact transitions, resident penalties, ownership, food expiry, mutable caller isolation, bounded variants and mutable rules.`);
