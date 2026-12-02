'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../server'),'utf8');
let queries=0;
const c=vm.createContext({serverArtifactEffects:p=>{queries++;return {...p.effects};},
  serverCachedResidentBonuses:()=>({}),serverStatValue:(p,k)=>p.special[k],serverTalentLevel:(p,k)=>p.talents?.[k]||0,
  serverHasTrait:(p,k)=>p.traits?.includes(k),ARTIFACT_RADIATION:{effectiveMaxHp:(hp,r)=>hp-(r||0)},
  clamp:(v,a,b)=>Math.max(a,Math.min(b,v)),clampPlayerHp:(hp,max)=>Math.max(0,Math.min(max,hp))});
for(const name of ['serverPlayerMaxHp','serverPlayerMaxAp','serverApplyDerivedVitals']){
  const start=source.indexOf('function '+name+'(');vm.runInContext(source.slice(start,source.indexOf('\n}',start)+2),c);
}
const p={special:{end:5,agi:6},level:2,hp:200,ap:100,effects:{maxHpFlat:20,maxApPct:.25}};
c.serverApplyDerivedVitals(p);assert.equal(queries,1);assert.equal(p.maxHp,132);assert.equal(p.maxAp,10);assert.equal(p.hp,132);assert.equal(p.ap,10);
p.effects={maxHpFlat:-10,maxApPct:0};p.radiation=7;c.serverApplyDerivedVitals(p);
assert.equal(queries,2);assert.equal(p.maxHp,95);assert.equal(p.maxAp,8);assert.equal(p.hp,95);
p.hp=0;c.serverApplyDerivedVitals(p);assert.equal(p.hp,0,'Reusing a single calculation resurrected a dead character');
assert.equal(c.serverPlayerMaxHp(p),95);assert.equal(c.serverPlayerMaxAp(p),8);
const shared={maxHpFlat:4,maxApPct:0},queryCount=queries;
c.serverApplyDerivedVitals(p,shared);assert.equal(queries,queryCount);assert.equal(p.maxHp,109);
const stats=vm.createContext({sanitizeSpecial:s=>s,SERVER_SPECIAL_MIN:1,SERVER_SPECIAL_EFFECTIVE_MAX:20,
  serverSpecialStatSnapshot:require('../src/server/special-stat-snapshot').createSpecialStatSnapshot(
    ['str','per','end','cha','int','agi','luck'],s=>({...s})),
  serverTalentLevel:(player,id)=>player.talents[id]||0,culinary:{foodEffects:()=>({perception:2})},KROMKA_CULINARY_CATALOG:{},
  clamp:(v,a,b)=>Math.max(a,Math.min(b,v))});
const start=source.indexOf('const SERVER_SPECIAL_TALENTS ='),end=source.indexOf('\n}',source.indexOf('function serverStatValue(',start))+2;
vm.runInContext(source.slice(start,end),stats);
const character={special:{str:5,per:5,end:5,cha:5,int:5,agi:5,luck:5},talents:{specialStr:1,specialPer:2,specialEnd:3,specialCha:4,specialInt:5,specialAgi:6,specialLuck:7}};
for(const [key,expected] of Object.entries({str:6,per:9,end:8,cha:9,int:10,agi:11,luck:12,unknown:5}))
  assert.equal(stats.serverStatValue(character,key),expected);
character.talents.specialStr=3;assert.equal(stats.serverStatValue(character,'str'),8,'Talent changes were cached');
let rateQueries=0;
const regen=vm.createContext({clamp:(v,a,b)=>Math.max(a,Math.min(b,v)),serverCombatApRegenRate:()=>{rateQueries++;return 4;}});
for(const name of ['serverEnsureCombatState','serverRegenPlayerAp']){
  const begin=source.indexOf('function '+name+'(');vm.runInContext(source.slice(begin,source.indexOf('\n}',begin)+2),regen);
}
const full={ap:10,maxAp:10,serverCombat:{lastApAt:1000,weapons:{},spentTokens:{}}};
assert.equal(regen.serverRegenPlayerAp(full,5000),10);assert.equal(rateQueries,0);assert.equal(full.serverCombat.lastApAt,5000);
full.ap=7;assert.equal(regen.serverRegenPlayerAp(full,5050),7.2);assert.equal(rateQueries,1);
full.ap=9.9;assert.equal(regen.serverRegenPlayerAp(full,10000),10);assert.equal(rateQueries,2);
assert.equal(regen.serverRegenPlayerAp(full,11000),10);assert.equal(rateQueries,2);
full.ap=NaN;assert.equal(regen.serverRegenPlayerAp(full,12000),10);assert.equal(rateQueries,2);
full.maxAp=0;assert.equal(regen.serverRegenPlayerAp(full,13000),0);assert.equal(rateQueries,2);
full.maxAp=6;assert.equal(regen.serverRegenPlayerAp(full,13010),.04);assert.equal(rateQueries,3);
let effectQueries=0,expiredEmits=0;
const healing=vm.createContext({serverArtifactEffects:()=>{effectQueries++;return {speedPct:0,regenHpPerSecond:0,lowHealthHeal:0};},
  culinary:{sanitizeFoodBuff:()=>null,foodEffects:()=>({})},KROMKA_CULINARY_CATALOG:{},
  emitAuthoritativePlayerState:()=>expiredEmits++,clamp:(v,a,b)=>Math.max(a,Math.min(b,v))});
const healingStart=source.indexOf('function updateServerArtifactRegeneration(');
vm.runInContext(source.slice(healingStart,source.indexOf('\n}',healingStart)+2),healing);
const healthy={hp:100,maxHp:100},ownedEffects={speedPct:.1,regenHpPerSecond:0,lowHealthHeal:0};
healing.updateServerArtifactRegeneration(healthy,5000,ownedEffects);assert.equal(effectQueries,0);
healthy.foodBuff={};healing.updateServerArtifactRegeneration(healthy,6000,ownedEffects);
assert.equal(effectQueries,1);assert.equal(expiredEmits,1);assert.equal(healthy.foodBuff,null);assert.equal(ownedEffects.speedPct,0);
console.log('Derived vitals OK: one calculation per update, live effects/radiation, HP/AP clamping, zero HP, full AP bypass and no retroactive idle regeneration.');
