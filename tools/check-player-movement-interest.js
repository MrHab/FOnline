'use strict';
const assert = require('node:assert/strict');
const { PlayerMovementInterest } = require('../src/server/player-movement-interest');
const row = (id, seq, x, moving=1) => [id,seq,x,0,1,0,0,moving];
const viewers = [{id:'near',x:0,z:0},{id:'far',x:200,z:0}];
const room = { sockets: new Set(['near','far','actor']) }, interest = new PlayerMovementInterest();
const forViewer = (groups,id) => groups.filter(group=>group.viewers.some(p=>p.id===id)).flatMap(group=>group.rows);
let result = interest.group(room,[row('actor',1,1)],viewers,1000);
assert.equal(forViewer(result,'far')[0][1],1);
for (let seq=2;seq<=4;seq++) {
  result=interest.group(room,[row('actor',seq,1)],viewers,1000+(seq-1)*50);
  assert.equal(forViewer(result,'near')[0][1],seq,'Nearby motion was throttled');
  assert.equal(forViewer(result,'far').length,0);
}
// A partial next frame must not lose a different actor still waiting far away.
result=interest.group(room,[row('near',1,0)],viewers,1200);
assert(forViewer(result,'far').some(row=>row[0]==='actor'&&row[1]===4));
interest.group(room,[row('actor',5,1)],viewers,1250);
result=interest.group(room,[row('actor',6,1,0)],viewers,1260,true);
assert.equal(forViewer(result,'far')[0][7],0,'Far stop was delayed');
result=interest.group(room,[row('near',2,0)],viewers,1400);
assert(!forViewer(result,'far').some(row=>row[0]==='actor'&&row[1]<6),'Older motion survived reliable stop');
interest.group(room,[row('actor',7,1)],viewers,1450);
room.sockets.delete('actor');
result=interest.group(room,[row('near',3,0)],viewers,1600);
assert(!result.some(group=>group.rows.some(row=>row[0]==='actor')),'Departed actor leaked from far pending');
// Dense crowds share one frame and retain every 20 Hz update at cell edges.
const dense = new PlayerMovementInterest(), denseRoom={sockets:new Set(['a','b'])};
const denseViewers=[{id:'a',x:-.1,z:0},{id:'b',x:.1,z:0}];
for(let n=1;n<=20;n++) {
  const rows=[row('a',n,-.1),row('b',n,.1)],groups=dense.group(denseRoom,rows,denseViewers,n*50);
  assert.equal(groups.length,1); assert.equal(groups[0].rows,rows); assert.equal(groups[0].viewers.length,2);
}
// Moving into another cell refreshes the latest far position immediately.
const fresh = new PlayerMovementInterest(); room.sockets.add('actor');
fresh.group(room,[row('actor',1,1)],viewers,1000);
fresh.group(room,[row('actor',2,1)],viewers,1050);
result=fresh.group(room,[row('near',1,0)],[viewers[0],{...viewers[1],x:190}],1100);
assert(forViewer(result,'far').some(row=>row[0]==='actor'&&row[1]===2));
console.log('Movement interest PASS: nearby cadence, 5 Hz far refresh, latest partial rows, immediate reliable stops, departed/dead filtering, dense shared frames and cell-entry refresh.');
