'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const source=fs.readFileSync(path.join(__dirname,'../server.js'),'utf8');
const start=source.indexOf('\nfunction serverMobilePartyPositions(');
assert(start>=0);const body=source.slice(start+1,source.indexOf('\n}',start)+2);
const rooms=new Map(),zones=new Map(),state={groups:new Map()};let classifications=0;
const key=(x,y)=>x+','+y;
const context=vm.createContext({rooms,Date,Map,
 serverEcologyActive:()=>true,serverEcologyState:()=>state,
 DANGER_ECOLOGY:{speciesById:{patrol:{name:'Patrol',travel:{mode:'patrol'}},
   caravan:{name:'Caravan',kind:'traveller',travel:{mode:'caravan'}},stationary:{travel:{mode:'stay'}}}},
 ZONE_RUNTIME:{isZone:id=>id.startsWith('z_'),cityOf:id=>id==='city'},
 serverEcologyRoomCell:r=>{classifications++;return {key:key(r.sx,r.sy)};},
 serverLiveSocketCount:r=>r.sockets.size,ecologyCellKey:key,serverEcologyZoneAt:(x,y)=>zones.get(key(x,y)),
 zoneLocationId:z=>z.id,serverEcologyMapLocation:id=>({id}),locationTileDims:()=>({w:160,h:160}),
 ecologyTravellerNextDirection:()=> 'east',serverEcologyTravellerPoint:()=>({tx:81,tz:79}),
 serverEcologyZoneAnchor:()=>({tx:80,tz:80}),
 tileToWorld:(tx,tz,d)=>({x:(tx-d.w/2+.5)*2,z:(tz-d.h/2+.5)*2})
});
vm.runInContext(body,context);
const actor=(id,group,x,z,dead=false)=>({id,ecologyGroupId:group,x,z,dead});
const room=(id,sx,sy,actors)=>({id,locationId:'z_'+id,sx,sy,sockets:new Set(['player']),enemies:new Map(actors.map(a=>[a.id,a]))});
zones.set(key(1,1),{id:'z_a'});zones.set(key(2,2),{id:'z_b'});zones.set(key(3,3),{id:'z_c'});zones.set(key(4,4),{id:'city',city:true});
rooms.set('one',room('one',1,1,[actor('a1','a',1,3),actor('a2','a',5,7),actor('dead','a',999,999,true),actor('b1','b',20,20)]));
rooms.set('two',room('two',1,1,[actor('a3','a',9,11)]));
rooms.set('elsewhere',room('elsewhere',2,2,[actor('foreign','a',500,500)]));
for(const g of [{id:'a',sx:1,sy:1,speciesId:'patrol',title:'A',faction:'league'},
 {id:'b',sx:1,sy:1,speciesId:'patrol'}, {id:'offline',sx:3,sy:3,speciesId:'patrol'},
 {id:'caravan',sx:3,sy:3,speciesId:'caravan'}, {id:'city',sx:4,sy:4,speciesId:'patrol'},
 {id:'missing',sx:8,sy:8,speciesId:'patrol'}, {id:'stationary',sx:1,sy:1,speciesId:'stationary'}])state.groups.set(g.id,g);
const read=()=>JSON.parse(JSON.stringify(context.serverMobilePartyPositions(10000)));
assert.deepEqual(read(),[
 {id:'a',kind:'patrol',displayName:'A',faction:'league',locationId:'z_a',u:.515625,v:.478125,x:5,z:7,active:true},
 {id:'offline',kind:'patrol',displayName:'Patrol',faction:'',locationId:'z_c',u:.503125,v:.496875,x:1,z:1,active:true},
 {id:'caravan',kind:'caravan',displayName:'Caravan',faction:'',locationId:'z_c',u:.509375,v:.503125,x:3,z:-1,active:true}
]);
rooms.get('two').enemies.get('a3').dead=true;assert(!read().some(p=>p.id==='a'),'A group missing in one occupied channel remained visible');
rooms.get('two').sockets.clear();assert.equal(read().find(p=>p.id==='a').x,3,'Disconnect did not update occupancy');
rooms.get('one').enemies.get('a1').x=21;assert.equal(read().find(p=>p.id==='a').x,13,'Live actor motion was cached across calls');
context.serverEcologyTravellerPoint=()=>({tx:1000,tz:1000});
const far=read().find(p=>p.id==='caravan');assert.equal(far.u,.98);assert.equal(far.v,.02);
rooms.clear();zones.clear();state.groups.clear();classifications=0;
for(let i=0;i<197;i++){
 zones.set(key(i,0),{id:'z_'+i});state.groups.set('g'+i,{id:'g'+i,speciesId:'patrol',sx:i,sy:0});
 rooms.set('r'+i,room('r'+i,i,0,[actor('a'+i,'g'+i,i/2,0)]));
}
assert.equal(read().length,197);assert.equal(classifications,197,'World-map sampling repeatedly classified every room for every group');
context.serverEcologyActive=()=>false;assert.deepEqual(read(),[]);
console.log('Mobile party positions PASS: exact markers, channel visibility, live movement/death/disconnect, offline placement, city exclusion, clamping; one occupancy pass for 197 groups/rooms.');
