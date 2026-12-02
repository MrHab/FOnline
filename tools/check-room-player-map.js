'use strict';
const assert=require('node:assert/strict');
const {RoomPlayerMap}=require('../src/server/room-player-map');
const players=new RoomPlayerMap(),reference=new Map(),live=new Set();
const rooms=Array.from({length:197},(_,i)=>({id:'r'+i,sockets:new Set()}));
for(let i=0;i<1000;i++){
 const player={id:'p'+i,roomId:rooms[i%rooms.length].id,dead:i%9===0};
 assert.equal(players.set(player.id,player),players);reference.set(player.id,player);
 if(i%17!==0)live.add(player.id);
 rooms[i%rooms.length].sockets.add(player.id);
}
for(const room of rooms)room.sockets=new Set([...room.sockets].reverse());
let probes=0;
const isLive=id=>{probes++;return live.has(id);};
const check=room=>{
 probes=0;const actual=players.liveInRoom(room,isLive);
 const expected=[...reference.values()].filter(p=>p.roomId===room.id&&live.has(p.id));
 assert.deepEqual(actual,expected,'Room membership/order changed');
 assert(probes<=room.sockets.size,'Lookup scanned other rooms');
};
// A global values() scan must be impossible on the indexed path.
players.values=()=>{throw new Error('Global player scan');};
for(const room of rooms)check(room);
const moved=players.get('p10');rooms[10].sockets.delete(moved.id);moved.roomId=rooms[1].id;rooms[1].sockets.add(moved.id);check(rooms[1]);check(rooms[10]);
rooms[1].sockets.add('unknown');rooms[1].sockets.add('p9');check(rooms[1]);
const replacement={id:'p1',roomId:rooms[1].id};players.set('p1',replacement);reference.set('p1',replacement);check(rooms[1]);
assert.equal(players.delete('p1'),reference.delete('p1'));players.set('p1',replacement);reference.set('p1',replacement);check(rooms[1]);
live.delete('p10');check(rooms[1]);live.add('p10');check(rooms[1]);
delete players.values;
assert.deepEqual([...players.entries()],[...reference.entries()]);assert.deepEqual(Object.keys(new RoomPlayerMap()),[]);
assert.deepEqual(players.liveInRoom({id:'r1'},id=>live.has(id)),[...reference.values()].filter(p=>p.roomId==='r1'&&live.has(p.id)));
const copy=new RoomPlayerMap(reference);assert.deepEqual([...copy],[...reference]);
assert.equal(players.delete('missing'),false);players.clear();reference.clear();check(rooms[1]);
console.log('Room player map PASS: 1000 players/197 rooms without global scans, exact Map ordering, transitions, stale membership, disconnects, replacement/reinsert, clear and native Map API.');
