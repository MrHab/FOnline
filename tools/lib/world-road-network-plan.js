'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const digest=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
const shape=r=>({id:r.id,type:r.type,halfWidth:r.halfWidth,a:r.a,b:r.b,points:r.points||null});
function apply(profiles,plan){
 assert.equal(plan.schema,'roa.worldRoadNetworkPlan.v1');const changes=[];
 for(const action of plan.retire){
  const p=profiles.find(p=>p.zoneId===action.zoneId);assert(p);const r=p.roads.find(r=>r.id===action.roadId);
  for(const id of action.replacedBy)assert(p.roads.some(r=>r.id===id&&!r.blocked),'Retirement lost functional alternative');
  if(!r)continue;assert.equal(digest(shape(r)),action.sourceRoadSHA256,'Retired road source changed '+action.zoneId+'/'+r.id);
  assert(!p.corridors.some(c=>c.id===p.zoneId+'_'+r.id),'Retirement may not remove accepted earthwork');
  p.roads=p.roads.filter(q=>q!==r);changes.push({kind:'retire',zoneId:p.zoneId,roadId:r.id});
 }
 for(const action of plan.connect){
  const p=profiles.find(p=>p.zoneId===action.zoneId);assert(p);const r=action.route;
  for(const anchor of action.anchors){const owner=p.roads.find(r=>r.id===anchor.roadId);assert(owner);assert.equal(digest(shape(owner)),anchor.sourceRoadSHA256,'Connection anchor changed');}
  const old=p.roads.find(q=>q.id===r.id);if(old){assert.deepEqual(shape(old),shape(r),'Published network link differs');continue;}
  assert(r.type==='track'&&!r.blocked&&r.points.length>=2&&r.points.every(v=>Number.isFinite(v.x)&&Number.isFinite(v.z)&&Math.abs(v.x)+r.halfWidth<p.width/2&&Math.abs(v.z)+r.halfWidth<p.depth/2));
  p.roads.push(structuredClone(r));changes.push({kind:'connect',zoneId:p.zoneId,roadId:r.id});
 }
 if(plan.legacyAdapter){
  const a=plan.legacyAdapter,p=profiles.find(p=>p.zoneId===a.zoneId);assert(p?.legacyDam&&a.transport==='pedestrian');
  if(!a.roads.every(r=>p.roads.some(q=>q.id===r.id)))assert.equal(digest(p),a.sourceProfileSHA256,'Legacy native source changed');
  for(const route of a.roads){const old=p.roads.find(r=>r.id===route.id);if(old){assert.deepEqual(shape(old),shape(route));continue;}assert(route.type==='track'&&route.halfWidth>=.48&&route.points.length>=2);p.roads.push(structuredClone(route));changes.push({kind:'legacy-connect',zoneId:p.zoneId,roadId:route.id});}
 }
 return changes;
}
module.exports={apply,digest,shape};
