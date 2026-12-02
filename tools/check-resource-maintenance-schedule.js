'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const {ResourceMap,ResourceMaintenanceSchedule}=require('../src/server/resource-maintenance-schedule');
const schedule=new ResourceMaintenanceSchedule(),loc={id:'zone',version:1,seed:1,objects:[]};
const room={resources:new ResourceMap(),map:[],environmentVersion:'v1'};let runs=0,tier=1,world=1;
const maintain=()=>schedule.maintain(room,loc,tier,world,()=>{runs++;return false;});
for(let i=0;i<100;i++)maintain();assert.equal(runs,1);
for(const mutate of [()=>room.resources.set('node',{id:'node',hp:1,maxHp:3}),
  ()=>{room.resources.get('node').hp--;room.resources.touch();},()=>room.resources.delete('node'),
  ()=>room.map=[],()=>loc.version++,()=>loc.objects=[],()=>loc.seed++,()=>room.environmentVersion='v2',()=>tier++,()=>world++]) {
  const before=runs;mutate();maintain();assert.equal(runs,before+1);maintain();assert.equal(runs,before+1);
}
world++;assert.throws(()=>schedule.maintain(room,loc,tier,world,()=>{throw new Error('injected');}));
maintain();assert.equal(runs,12,'Failed maintenance was cached as completed');
const external={resources:new Map()};let externalRuns=0;
for(let i=0;i<3;i++)schedule.maintain(external,loc,1,0,()=>externalRuns++);
assert.equal(externalRuns,3,'Untracked callers lost their live-validation fallback');

const source=fs.readFileSync(require.resolve('../server'),'utf8');
const runtime=vm.createContext({Map,Array,Number,Date,resourceMaintenanceSchedule:schedule,
  RESOURCE_RESPAWN_MS:1000,refreshRoomWorldState:()=>{},
  serverRemoveCarcass:(room,r)=>room.resources.delete(r.id),updateResourceTile:room=>room.resources.touch()});
const at=source.indexOf('\nfunction updateRoomResourceRespawns(');
vm.runInContext(source.slice(at+1,source.indexOf('\n}',at)+2),runtime);
class ObservedMap extends ResourceMap {entries(){this.scans=(this.scans||0)+1;return super.entries();}}
const nodes=new ObservedMap([['healthy',{id:'healthy',hp:2,maxHp:3}],['empty',{id:'empty',hp:0,maxHp:3}],
  ['hide',{id:'hide',hp:1,carcass:true,expiresAt:500}],['invalid',{id:'invalid',hp:1,carcass:true,expiresAt:'invalid'}]]);
const r={resources:nodes};runtime.updateRoomResourceRespawns(r,100);
assert.equal(nodes.get('empty').respawnAt,1100);const scans=nodes.scans;
for(let t=101;t<500;t++)runtime.updateRoomResourceRespawns(r,t);
assert.equal(nodes.scans,scans,'Healthy frames still scanned every resource');
runtime.updateRoomResourceRespawns(r,500);assert(!nodes.has('hide'));assert(nodes.has('invalid'));
runtime.updateRoomResourceRespawns(r,1099);assert.equal(nodes.get('empty').hp,0);
runtime.updateRoomResourceRespawns(r,1100);assert.equal(nodes.get('empty').hp,3);
nodes.get('healthy').hp=0;nodes.touch();runtime.updateRoomResourceRespawns(r,1200);
assert.equal(nodes.get('healthy').respawnAt,2200);
runtime.updateRoomResourceRespawns(r,2200);assert.equal(nodes.get('healthy').hp,3);
console.log('Resource schedule PASS: structural/field/tier/world invalidation, warm no-op maintenance, retry after failure, untracked fallback, exact respawn/carcass deadlines and no healthy-frame resource scans.');
