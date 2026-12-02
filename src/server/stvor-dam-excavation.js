'use strict';
// Remove the obsolete wet apron and a finite dry strip below the downstream
// face. The supported core, approaches, abutments and placed object roots survive.
const source = require('../../data/kromka/stvor-hydrology.json'),plan=source.dam;
const F = Math.fround, cache = new WeakMap();
const active = p => p && ['z_09_13', 'z_10_13'].includes(p.zoneId);
function frame(p) {
  if (cache.has(p)) return cache.get(p);
  const local = q => ({ x: F(F(F(F(F(q.x)-F(p.mapMinX))/F(p.mapSpan))-.5)*F(p.width)),
    z: F(F(.5-F(F(F(q.y)-F(p.mapMinY))/F(p.mapSpan)))*F(p.depth)) });
  const up = plan.upstreamFace.map(local), down = plan.downstreamFace.map(local);
  const value = { up, down, core: [...up, ...down.slice().reverse()], banks: plan.abutmentPolygons.map(row => row.map(local)),channel:source.tailrace.centerline.map(local) };
  cache.set(p,value); return value;
}
function inside(poly,x,z) {
  let hit=false;
  for(let i=0,j=poly.length-1;i<poly.length;j=i++) { const a=poly[j],b=poly[i];
    if((a.z>z)!==(b.z>z)&&x<(b.x-a.x)*(z-a.z)/(b.z-a.z)+a.x)hit=!hit; }
  return hit;
}
function distance(poly,x,z,closed=false) {
  let result=Infinity;for(let i=closed?0:1;i<poly.length;i++){
    const a=poly[(i+poly.length-1)%poly.length],b=poly[i],dx=b.x-a.x,dz=b.z-a.z;
    const t=Math.max(0,Math.min(1,((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz||1)));
    result=Math.min(result,Math.hypot(x-a.x-dx*t,z-a.z-dz*t));
  }return result;
}
const smooth=t=>(t=Math.max(0,Math.min(1,t)),t*t*(3-2*t));
function weight(p,x,z) {
  if(!active(p))return 0;
  const f=frame(p); if(inside(f.core,x,z)||f.banks.some(poly=>inside(poly,x,z)))return 0;
  const nearest=Math.min(distance(f.up,x,z),distance(f.down,x,z));
  // The native shell extends 8 cm beyond the source core. Keep its soil
  // underneath; no dry bank is moved and no source water is enlarged.
  if(nearest<.025||nearest>=8)return 0;
  let amount=1-smooth((nearest-6)/2);
  for(const bank of f.banks) amount*=smooth(distance(bank,x,z,true)/12);
  for(const road of (p.physicalEarthworkRoads===undefined?p.roads:p.physicalEarthworkRoads)||[])if(!road.blocked&&road.type!=='pipeline'&&road.halfWidth>0){
    const points=road.points?.length>1?road.points:[road.a,road.b];
    if(points.some(q=>!q))continue;
    let nearest=Infinity,projection=null;
    for(let i=1;i<points.length;i++){
      const a=points[i-1],b=points[i],dx=b.x-a.x,dz=b.z-a.z,t=Math.max(0,Math.min(1,((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz||1)));
      const q={x:a.x+dx*t,z:a.z+dz*t},d=Math.hypot(x-q.x,z-q.z);if(d<nearest){nearest=d;projection=q;}
    }
    // The crest itself is supported by concrete, not by an exterior soil halo.
    if(projection&&inside(f.core,projection.x,projection.z))continue;
    if(nearest<=road.halfWidth+1e-6)return 0;
    const edge=nearest-road.halfWidth-.65;
    if(edge<=0)return 0;amount*=smooth(edge/4);
  }
  return amount;
}
function dryWeight(p,x,z) {
  const amount=F(weight(p,x,z));if(!amount)return 0;
  const f=frame(p),down=distance(f.down,x,z);
  // Full exposure within four metres; one metre joins the untouched ground.
  // Nearest-face ownership prevents excavating the reservoir's dry shoreline.
  if(down>=5||down>=distance(f.up,x,z))return 0;
  let result=amount*(1-smooth((down-4)/1));
  for(const road of (p.physicalEarthworkRoads===undefined?p.roads:p.physicalEarthworkRoads)||[])if(road.type!=='pipeline'&&road.halfWidth>0){
    const points=road.points?.length>1?road.points:[road.a,road.b];if(points.some(q=>!q))continue;
    const edge=distance(points,x,z)-road.halfWidth-.65;
    if(edge<=0)return 0;if(edge<1)result*=smooth(edge);
  }
  for(const item of p.placements||[])if(!item.remove){
    const d=Math.hypot(x-F(item.x),z-F(item.z));
    if(d<=2)return 0;if(d<3)result*=smooth(d-2);
  }
  for(const footing of p.foundations||[])if(footing.resourceObjectId){
    const dx=Math.max(0,Math.abs(x-F(footing.x))-F(footing.halfX||0));
    const dz=Math.max(0,Math.abs(z-F(footing.z))-F(footing.halfZ||0));
    const d=Math.hypot(dx,dz);if(d<=.75)return 0;if(d<1.75)result*=smooth(d-.75);
  }
  return F(result);
}
function channelWeight(p,x,z,insideWater) {
  if(!insideWater||!active(p))return 0;
  const f=frame(p);if(inside(f.core,x,z)||f.banks.some(poly=>inside(poly,x,z)))return 0;
  let nearest=Infinity,station=Infinity,travelled=0,beforeStart=false;
  for(let i=1;i<f.channel.length;i++){
    const a=f.channel[i-1],b=f.channel[i],dx=b.x-a.x,dz=b.z-a.z,len=Math.hypot(dx,dz);
    if(len<=1e-8)continue;
    const raw=((x-a.x)*dx+(z-a.z)*dz)/(len*len),t=Math.max(0,Math.min(1,raw));
    const d=Math.hypot(x-a.x-dx*t,z-a.z-dz*t);
    if(d<nearest){nearest=d;station=travelled+t*len;beforeStart=i===1&&raw<0;}
    travelled+=len;
  }
  if(beforeStart||station>=42||nearest>=5.8)return 0;
  let result=(1-smooth((station-38)/4))*(1-smooth((nearest-4.8)/1));
  for(const road of (p.physicalEarthworkRoads===undefined?p.roads:p.physicalEarthworkRoads)||[])if(road.type!=='pipeline'&&road.halfWidth>0){
    const points=road.points?.length>1?road.points:[road.a,road.b];if(points.some(q=>!q))continue;
    const edge=distance(points,x,z)-road.halfWidth-.8;
    if(edge<=0)return 0;if(edge<1)result*=smooth(edge);
  }
  for(const item of p.placements||[])if(!item.remove){
    const d=Math.hypot(x-F(item.x),z-F(item.z));if(d<=2)return 0;if(d<3)result*=smooth(d-2);
  }
  for(const footing of p.foundations||[])if(footing.resourceObjectId){
    const dx=Math.max(0,Math.abs(x-F(footing.x))-F(footing.halfX||0)),dz=Math.max(0,Math.abs(z-F(footing.z))-F(footing.halfZ||0));
    const d=Math.hypot(dx,dz);if(d<=.75)return 0;if(d<1.75)result*=smooth(d-.75);
  }
  return F(result);
}
function apply(p,x,z,height,water) {
  if(!active(p))return height;
  if(!water?.inside){
    const amount=dryWeight(p,x,z);if(!amount)return height;
    const metre=F(F(p.gain)/160),crest=F(F(F(plan.crestWorld)-F(p.datum))*F(p.gain));
    const top=F(crest+metre);if(height>top)return height;
    // The sill is the existing concrete foundation datum, not a new water level.
    // Retain 20 cm cover there; the independent ceiling makes reapplication stable.
    const bed=F(F(F(F(plan.lowerSillWorld)-F(p.datum))*F(p.gain))+F(F(.2)*metre));
    const ceiling=F(bed+F(F(top-bed)*F(1-amount)));
    return Math.min(height,ceiling);
  }
  const top=(plan.crestWorld-p.datum)*p.gain+p.gain/160;
  if(height>top)return height; // natural high rock banks are not obsolete fill
  const amount=weight(p,x,z),channel=channelWeight(p,x,z,true);
  let result=height;
  if(amount){const bed=water.height-.55*p.gain/160;result=Math.min(result,bed+(top-bed)*(1-amount));}
  // An existing, wet, finite lined channel is excavated, never a new water domain.
  if(channel){const bed=water.height-4*p.gain/160;result=Math.min(result,bed+(top-bed)*(1-channel));}
  return result; // Both ceilings are independent of prior application.
}
module.exports={active,weight,dryWeight,channelWeight,apply};
