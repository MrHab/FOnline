'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { KROMKA_DAMAGE_TYPES: types } = require('../src/server/kromka-combat-contract');
const source = fs.readFileSync(require.resolve('../server'), 'utf8');
function declaration(name) {
  const start = source.indexOf(`function ${name}(`);
  const end = source.indexOf('\nfunction ', start + 1);
  if (start < 0 || end < 0) throw new Error(`Missing function ${name}`);
  return source.slice(start, end);
}
let effectsCalls = 0, statCalls = 0, trainingCalls = 0;
const context = vm.createContext({
  DAMAGE_TYPES: types, WORLD_ECONOMY: {},
  SERVER_ARMOR_ITEMS: {
    coat: { protection: Object.fromEntries(types.map((t,i)=>[t,.07*i])), thresholds: Object.fromEntries(types.map((t,i)=>[t,i+1])) },
    helmet: { protection: { ballistic: .3 }, thresholds: { ballistic: 3 } }
  },
  clamp: (v,a,b)=>Math.max(a,Math.min(b,v)), conditionIsBroken: (_,condition)=>condition<15,
  serverTalentLevel: p=>{trainingCalls++; return p.training||0;},
  serverStatValue: p=>{statCalls++; return p.endurance||5;},
  serverArtifactEffects: p=>{effectsCalls++; return {resistances:p.resistances||{}};},
  serverNpcArmorProfile: (_,type)=>({type,threshold:2,protection:.1,resistance:.2})
});
vm.runInContext(declaration('serverArmorProfile')+'\n'+declaration('serverPublicCombatProtection'),context);
const plain = value => JSON.parse(JSON.stringify(value));
const player = { equipment:{armor:'coat',helmet:'helmet'},itemConditions:{},training:3,endurance:8,resistances:{ballistic:.1,toxic:-.2} };
let checked = 0;
for (const change of [
  ()=>{}, ()=>{player.itemConditions.coat=0;}, ()=>{player.equipment.helmet='';},
  ()=>{player.resistances={ballistic:-.4,fire:3};}, ()=>{player.training=10;player.endurance=12;},
  ()=>{player.equipment={};}, ()=>{player.itemConditions.coat=100;player.equipment={armor:'coat'};},
  ()=>{player.resistances={};player.training=0;player.endurance=5;}
]) {
  change();
  const expected = {};
  for (const type of types) {
    const profile = context.serverArmorProfile(player,type);
    expected[type] = Object.fromEntries(['threshold','protection','resistance'].map(key=>[key,Number(Number(profile[key]||0).toFixed(key==='threshold'?2:4))]));
  }
  effectsCalls=statCalls=trainingCalls=0;
  assert.deepEqual(plain(context.serverPublicCombatProtection(player,false)),expected);
  assert.equal(effectsCalls,1,'One publication recalculated artifact/food/resident effects per damage type');
  assert.equal(statCalls,1);
  assert.equal(trainingCalls,player.equipment.armor||player.equipment.helmet?1:0);
  checked+=types.length;
}
effectsCalls=statCalls=trainingCalls=0;
assert.deepEqual(plain(context.serverPublicCombatProtection({},true)),Object.fromEntries(types.map(type=>[type,{threshold:2,protection:.1,resistance:.2}])));
assert.equal(effectsCalls+statCalls+trainingCalls,0,'NPC publication used player equipment rules');
console.log(`Combat protection snapshot OK: ${checked} profiles, equipment/breakage/food/stat changes and NPC isolation.`);
