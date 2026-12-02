'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
const source=fs.readFileSync(path.join(__dirname,'../server.js'),'utf8');
const production=name=>{
 const start=source.indexOf('\nfunction '+name+'(');assert(start>=0);
 const firstLine=source.slice(start+1,source.indexOf('\n',start+1));
 return firstLine.endsWith('}')?firstLine:source.slice(start+1,source.indexOf('\n}',start)+2);
};
let now=10000,searches=0,directSteps=0,recover=false,found=null,blockers=[];
const context=vm.createContext({Math:Object.assign(Object.create(Math),{random:()=>0}),Date:{now:()=>now},
 ENEMY_PATH_FAILURES:new WeakMap(),
 npcPathPlanner:{invalidate(){}},
 roomTileDims:()=>({w:160,h:160}),worldToTile:(x,z)=>({tx:Math.floor(x),tz:Math.floor(z)}),
 tileToWorld:(x,z)=>({x,z}),findNearestWalkablePathTile:(room,tx,tz)=>({tx,tz}),
 findEnemyGridPath:()=>{searches++;return found;},roomStaticCollisionObjects:()=>blockers,
 moveEnemyDirectStep:()=>{directSteps++;return {dist:10,moved:false};},
 noteNpcMovementProgress:()=>recover,clearEnemyTacticalGoal:()=>{},
 nearestOpenPathTile:(fn,tx,tz)=>fn(tx,tz)?{tx,tz}:null,isEnemyPathTileOpen:()=>true,isEnemyStepOpen:()=>true
});
vm.runInContext(production('enemyPathKey')+'\n'+production('invalidateEnemyPath')+'\n'+production('moveEnemyTowards'),context);
const room={id:'room',map:[]},enemy={id:'npc',x:0,z:0};
const move=(x=10)=>context.moveEnemyTowards(room,enemy,x,0,2,.2);
move();assert.equal(searches,1);
for(const delta of [100,100,100,140]){now+=delta;move();}
assert.equal(searches,1,'Failed A* was repeated before its retry deadline');
assert.equal(directSteps,5,'A cached failure must still attempt authoritative direct movement');
now=10521;move();assert.equal(searches,2,'Failed path was never retried');
move(12);assert.equal(searches,3,'A new goal reused an unrelated failed search');
enemy.x=1.1;move(12);assert.equal(searches,4,'Movement into another tile retained a failed start');
room.map=[];move(12);assert.equal(searches,5,'A replaced room map retained a failed path');
blockers=[];move(12);assert.equal(searches,6,'Changed authored blockers retained a failed path');
context.invalidateEnemyPath(enemy);move(12);assert.equal(searches,7,'Explicit path invalidation ignored the failure cache');
recover=true;move(12);assert.equal(searches,8,'Navigation recovery must recalculate immediately');recover=false;
context.invalidateEnemyPath(enemy);found=[{tx:5,tz:0,x:5,z:0}];move(12);assert.equal(searches,9);
now+=100;move(12);assert.equal(searches,9,'An active valid path was rebuilt early');
enemy.pathIndex=1;move(12);assert.equal(searches,10,'An exhausted successful path was not rebuilt');
console.log('Enemy path retries PASS: failed search cooldown, direct movement every step, goal/start/map/blocker invalidation, recovery and successful-path refresh.');
