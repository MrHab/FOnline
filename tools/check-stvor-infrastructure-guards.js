'use strict';
const assert=require('node:assert/strict');
const {build}=require('./lib/stvor-population');
const city=require('../data/locations/sluiceCity.json');
const infrastructure={locationId:city.id,guards:[
 {id:'stvor_guard_north',x:16,z:68,yaw:0},
 {id:'stvor_guard_south',x:12,z:-68,yaw:180},
 {id:'stvor_guard_east',x:68,z:-10,yaw:90},
 {id:'stvor_guard_west',x:-69,z:-10,yaw:270}
]};
const original=structuredClone(city),next=build(city,{infrastructure});
assert.deepEqual(city,original,'Guard preparation must not mutate live authored city data.');
if(city.infrastructureArchitecture){
 assert.deepEqual(build(city),city,'The actual saved native city must survive a default producer rebuild exactly.');
 assert.equal(JSON.stringify(build(city).objects),JSON.stringify(city.objects),
  'The actual saved native object order, TRS, collider and entity serialization must remain exact.');
}
const changed=new Set(infrastructure.guards.map(row=>row.id));
for(const previous of city.objects){
 const actual=next.objects.find(row=>row.id===previous.id);
 if(!changed.has(previous.id))assert.deepEqual(actual,previous,'Civic building, service, resident or station changed: '+previous.id);
}
assert.deepEqual(next.cityPlan,city.cityPlan,'Plot layout and six public workshops must remain exact.');
for(const placement of infrastructure.guards){
 const row=next.objects.find(row=>row.id===placement.id);
 assert.deepEqual([row.position.x,row.position.z],[placement.x,placement.z]);
 assert.equal(row.entity.canDialogue,false);assert.equal(row.entity.tradeEnabled,false);
 assert.equal(row.entity.stationary,true);assert.equal(row.entity.hostileToPlayer,false);
 if(row.entity.guardPost)assert.deepEqual([row.entity.guardPost.x,row.entity.guardPost.z],[placement.x,placement.z]);
 else assert.equal(city.objects.find(o=>o.id===row.id).entity.guardPost,undefined,
  'An omitted native guardPost must not be synthesized for an unchanged placement.');
 // A measured result written by the native baker must survive later producer
 // calls, not revert to either an old civic point or an unprojected zero Y.
 row.position.y=12.345;
 row.surfaceSourcePosition={x:placement.x,y:12.345,z:placement.z};
}
assert.deepEqual(build(next,{infrastructure}),next,'Infrastructure guard positions and native footing must be idempotent.');
const moved=structuredClone(infrastructure);moved.guards[0].x-=.25;
const newlyPlaced=build(city,{infrastructure:moved}).objects.find(o=>o.id===moved.guards[0].id);
assert.deepEqual([newlyPlaced.entity.guardPost.x,newlyPlaced.entity.guardPost.z],
 [moved.guards[0].x,moved.guards[0].z],'A real placement change must receive its updated guardPost.');
const turned=structuredClone(infrastructure);turned.guards[2].yaw=180;
assert.equal(build(city,{infrastructure:turned}).objects.find(o=>o.id===turned.guards[2].id).rotation.y,Math.PI,
 'Native rounding tolerance must not suppress a genuine heading change.');
const wrong={...infrastructure,guards:[...infrastructure.guards,infrastructure.guards[0]]};
assert.throws(()=>build(city,{infrastructure:wrong}),/Invalid infrastructure guard placement/);
assert.throws(()=>build(city,{infrastructure:{guards:[{id:'medic',x:0,z:0,yaw:0}]}}),/Invalid infrastructure guard placement/);
console.log('PASS infrastructure guard producer: actual saved city/object serialization unchanged, four approved pockets, native TRS/colliders/entities retained; genuine placement and heading changes still apply. Native clearance remains a separate acceptance gate.');
