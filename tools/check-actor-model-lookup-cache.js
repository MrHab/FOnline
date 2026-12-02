'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const source=fs.readFileSync(path.join(__dirname,'../server.js'),'utf8');
const start=source.indexOf('const SERVER_ENEMY_MODEL_KEY_BY_VISUAL');
const end=source.indexOf('\nconst SERVER_ENEMY_FACTION_BY_LOOT_TIER',start);
assert(start>=0&&end>start);
class UncachedMap extends Map { get(){return undefined;} set(){return this;} }
function runtime(MapType=Map){
 const ctx=vm.createContext({Map:MapType,lairPresentation:require('../src/server/lair-presentation')});
 vm.runInContext(source.slice(start,end)+'\nthis.explicit=serverModelKeyForExplicitRef;this.identity=serverEnemyModelKeyForIdentity;this.visual=serverEnemyModelKeyForVisual;',ctx);
 return ctx;
}
const cached=runtime(),uncached=runtime(UncachedMap);
const keys=vm.runInContext('[...Object.keys(SERVER_MODEL_FILE_BY_KEY),...Object.keys(SERVER_ENEMY_MODEL_KEY_BY_VISUAL)]',cached);
const values=['',null,undefined,0,false,'enemyGhoul','enemy_fire_gecko','kromkaLantern','Радскорпион','brahmin','constructor','toString','__proto__','%not-a-uri'];
for(const key of keys)values.push(key,' '+key+' ',key+'.glb','/assets/models/wasteland/'+key+'.glb?v=1#actor',encodeURIComponent(key+'.glb'));
for(let i=0;i<1400;i++)values.push('unknown_'+i);
values.push('x'.repeat(10000),'/assets/'+('long/'.repeat(100))+'npc_ash_wolf.glb');
let comparisons=0;
for(const value of values){
 for(const name of ['explicit','visual']){
  const expected=uncached[name](value);assert.equal(cached[name](value),expected);assert.equal(cached[name](value),expected);comparisons++;
 }
 for(const field of ['modelKey','model','visual']){
  const actor={[field]:value,role:'guard',faction:'old_klim'};
  assert.equal(cached.identity(actor),uncached.identity(actor));comparisons++;
 }
}
for(const invalid of ['constructor','toString','__proto__'])assert.equal(cached.explicit(invalid),'','Inherited object properties became actor models');
assert.equal(cached.explicit('enemyGhoul'),'kromkaBurned');assert.equal(cached.explicit('kromkaLantern'),'kromkaLantern');
const actor={modelKey:'enemyGhoul',role:'guard',faction:'old_klim'};
assert.equal(cached.identity(actor),'kromkaBurned');actor.modelKey='kromkaLantern';assert.equal(cached.identity(actor),'kromkaLantern');
actor.modelKey='';assert.equal(cached.identity(actor),'klimPatrolGuard');actor.faction='neutral';assert.equal(cached.identity(actor),'caravanGuard');
for(const ctx of [cached,uncached])vm.runInContext(`
 SERVER_VISUAL_MODEL_CACHE.clear(); SERVER_EXPLICIT_MODEL_CACHE.clear();
 this.replacements=0; const originalReplace=String.prototype.replace;
 String.prototype.replace=function(...args){replacements++;return Reflect.apply(originalReplace,this,args);};
`,ctx);
for(let i=0;i<10000;i++){
 assert.equal(cached.identity({modelKey:'enemyGhoul'}),'kromkaBurned');
 assert.equal(uncached.identity({modelKey:'enemyGhoul'}),'kromkaBurned');
}
assert(cached.replacements<20,'Warm model lookup still parses the same reference');
assert(uncached.replacements>=10000,'The uncached comparison did not exercise the parser');
const warmReplacements={cached:cached.replacements,uncached:uncached.replacements};
for(let i=0;i<2000;i++){cached.explicit('evict_'+i);cached.visual('evict_'+i);}
assert(vm.runInContext('SERVER_VISUAL_MODEL_CACHE.size<=512&&SERVER_EXPLICIT_MODEL_CACHE.size<=512',cached));
const before=vm.runInContext('SERVER_EXPLICIT_MODEL_CACHE.size',cached);cached.explicit('long'.repeat(1000));
assert.equal(vm.runInContext('SERVER_EXPLICIT_MODEL_CACHE.size',cached),before,'Long references grew the cache');
console.log(`Actor model cache PASS: ${comparisons} uncached parity cases, current/legacy refs, live identity changes, bounded negative lookups; 10000 warm resolutions use ${warmReplacements.cached} regex replacements versus ${warmReplacements.uncached}.`);
