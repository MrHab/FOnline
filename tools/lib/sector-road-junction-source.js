'use strict';
const assert=require('node:assert/strict');
const {digest,frame,canonicalObject}=require('./sector-authored-road-bypass');
const {isWaterAt}=require('../../src/server/sector-surface');
const {blockedAt}=require('./sector-obstacles');
function selectRoadJunction(profile,definition,field,graph){
 const row=definition.roadJunctionOverride;if(row===undefined){delete profile.roadHub;return;}
 assert.equal(row.schema,'roa.roadJunctionSource.v1');assert.equal(row.zone,profile.zoneId);
 assert.equal(digest(frame(profile)),row.sourceFrameSHA256,'Road junction frame changed');
 assert.equal(digest((definition.objects||[]).map(canonicalObject).sort((a,b)=>a.id.localeCompare(b.id))),row.sourceObjectsSHA256,'Road junction authored objects changed');
 const edges=graph.zones.find(z=>z.id===profile.zoneId)?.edges;assert(edges);assert.equal(digest(edges),row.sourceGraphEdgesSHA256,'Road junction graph intent changed');
 assert(Math.hypot(profile.hub.x-row.arrivalHub.x,profile.hub.z-row.arrivalHub.z)<=1e-7,'Road junction must preserve actual selected arrival');
 const ids=Object.entries(edges).filter(([,e])=>e.open).map(([side])=>'gate_'+side).sort();assert.deepEqual([...row.roadIds].sort(),ids,'Road junction must bind every existing open gate route');
 const target=row.roadHub;assert(target&&Number.isFinite(target.x)&&Number.isFinite(target.z)&&Math.abs(target.x)<profile.width/2-12&&Math.abs(target.z)<profile.depth/2-12,'Road hub must be an interior finite source point');
 assert(!isWaterAt(profile,target.x,target.z,3.1,field)&&!blockedAt(profile,target.x,target.z,3.1),'Road hub source is wet or blocked');
 profile.roadHub={x:target.x,z:target.z};
}
function assertRoadJunctionGates(profile,definition,{routing=false}={}){
 const row=definition.roadJunctionOverride;if(!row)return;
 assert.equal(row.gateContracts.length,profile.gates.length,'Road junction paired gate count changed');
 for(const expected of row.gateContracts){const gate=profile.gates.find(g=>g.side===expected.side);assert(gate&&Math.abs(gate.along-expected.along)<=1e-8&&Math.hypot(gate.boundary.x-expected.boundary.x,gate.boundary.z-expected.boundary.z)<=1e-7,'Road-only junction override cannot move a paired gate');if(routing){const road=profile.roads.find(r=>r.id==='gate_'+expected.side);assert(road&&Math.hypot(road.a.x-profile.roadHub.x,road.a.z-profile.roadHub.z)<=1e-7,'Raw gate route did not use actual reviewed road hub');}}
}
module.exports={selectRoadJunction,assertRoadJunctionGates};
