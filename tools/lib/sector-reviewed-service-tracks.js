'use strict';
const assert=require('node:assert/strict');
const {canonical,digest,frame}=require('./sector-authored-road-bypass');
const {serviceTraceAdapter}=require('./world-road-network');
// Only the actual source producer can register a product. A JSON flag, a known
// ID, or a copied row cannot make an arbitrary track survive gate regeneration.
function createReviewedServiceTrackWitness({globalMap,layouts,sourcePoint,clipLine}){
 assert(typeof sourcePoint==='function'&&typeof clipLine==='function');
 const documentsSHA256=digest({infrastructure:globalMap.infrastructure,adapters:layouts.serviceTraceAdapters||[]}),products=new WeakMap();
 function assertDocuments(){assert.equal(digest({infrastructure:globalMap.infrastructure,adapters:layouts.serviceTraceAdapters||[]}),documentsSHA256,'Reviewed service track source documents changed');}
 function register(profile,sourceRoute,adaptedRoute,segmentIndex,road){
  assertDocuments();const originals=globalMap.infrastructure.filter(t=>t.id===sourceRoute.id);assert.equal(originals.length,1);const source=originals[0];assert.equal(source.type,'service_tunnel');
  const warped={...source,points:source.points.map(point=>{let x=point.x;for(let i=0;i<20;i++)x=point.x+(x-sourcePoint(x,point.y).x);return{x,y:point.y};})};
  assert.equal(canonical(sourceRoute),canonical(warped),'Service route did not come from actual canonical inverse20 source transform');
  const adapted=serviceTraceAdapter(warped,layouts);assert(adapted&&adapted.type==='track','Only reviewed exposed single-ground service adapters survive');assert.equal(canonical(adaptedRoute),canonical(adapted));assert(Number.isInteger(segmentIndex)&&segmentIndex>0&&segmentIndex<adapted.points.length);
  const points=clipLine(adapted.points[segmentIndex-1],adapted.points[segmentIndex],profile);assert(points&&Math.hypot(points[1].x-points[0].x,points[1].z-points[0].z)>.1);
  assert.equal(profile.mapSpan,20);const expected={id:adapted.id+'_'+segmentIndex,type:'track',halfWidth:adapted.halfWidthMap/20*profile.width,a:points[0],b:points[1],...(adapted.purpose?{purpose:adapted.purpose}:{})};
  assert.equal(canonical(road),canonical(expected),'Service track product differs from actual clipped source');assert(!products.has(road),'Source product registered twice');products.set(road,{zone:profile.zoneId,frameSHA256:digest(frame(profile)),roadSHA256:digest(road),documentsSHA256});return road;
 }
 function preserves(profile,road){const witness=products.get(road);if(!witness)return false;assertDocuments();assert.equal(witness.zone,profile.zoneId);assert.equal(witness.frameSHA256,digest(frame(profile)));assert.equal(witness.roadSHA256,digest(road),'Reviewed source service track was changed before gate regeneration');return true;}
 return{register,preserves,documentsSHA256};
}
module.exports={createReviewedServiceTrackWitness};
