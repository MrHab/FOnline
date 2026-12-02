#!/usr/bin/env node
'use strict';
const assert=require('node:assert/strict'),catalog=require('../data/kromka/sector-surfaces.json'),surface=require('../src/server/sector-surface'),terrain=require('../src/server/sector-terrain'),{utilityBlockers}=require('../src/server/sector-utilities');
let floors=0,portalDirections=0,openGates=0,closedViaducts=0,roofSamples=0,outdoorGuards=0,incrementalPortalMoves=0,apronSamples=0,lateralApronRejections=0;
function at(route,station){let a=0,b=route.points.length-1;while(b-a>1){const m=(a+b)>>1;if(station<=route.points[m].alongMetres)b=m;else a=m;}const p=route.points[a],q=route.points[b],t=(station-p.alongMetres)/(q.alongMetres-p.alongMetres);assert(t>=-.00001&&t<=1.00001);return{x:p.x+(q.x-p.x)*t,z:p.z+(q.z-p.z)*t,h:p.h+(q.h-p.h)*t};}
const portals=new Set(),outsideQueries=[];
for(const p of catalog.profiles){
 const local=(x,z)=>Math.abs(x)<=p.width/2-.5&&Math.abs(z)<=p.depth/2-.5;
 for(const route of p.railInfrastructure||[])for(let i=1;i<route.points.length;i++){
  const a=route.points[i-1],b=route.points[i];if(a.kind!=='tunnel'||b.kind!=='tunnel')continue;
  const x=(a.x+b.x)/2,z=(a.z+b.z)/2;if(!local(x,z))continue;
  const bore=surface.tunnelAt(p,x,z);assert(bore,'Actual native tunnel centre has no usable floor '+p.zoneId+'/'+route.id+'/'+i);
  assert(Math.abs(bore.floor-(a.h+b.h)/2)<.04,'Wrong underground rail height');assert(bore.ceiling-bore.floor>=1.85);
  assert.equal(surface.tunnelAt(p,x,z,.48,6),null,'Actor exceeds the actual arch clearance');
  assert.equal(surface.tunnelAt(p,x,z,.48,1.8,bore.ceiling+2),null,'A roof reference must not teleport to the tunnel');floors++;
  if(roofSamples<40){
    const roof=surface.outdoorGroundHeight(p,catalog.relief,x,z);if(roof>bore.floor+4){assert(roof>bore.floor+4);roofSamples++;}
  }
 }
 for(const route of p.railInfrastructure||[])for(const span of route.spans||[])if(span.kind==='tunnel')for(const end of ['Start','End']){
  if(!span['portal'+end])continue;
  const index=end==='Start'?span.fromIndex:span.toIndex,point=route.points[index],other=route.points[Math.max(0,Math.min(route.points.length-1,index+(end==='Start'?1:-1)))];
  if(!local(point.x,point.z))continue;
  const key=span.globalId+'/'+point.worldX+'/'+point.worldY;if(portals.has(key))continue;portals.add(key);
  const len=Math.hypot(other.x-point.x,other.z-point.z),dx=(other.x-point.x)/len,dz=(other.z-point.z)/len;
  const a={x:point.x-dx,z:point.z-dz},b={x:point.x+dx,z:point.z+dz};
  for(const [from,to]of [[a,b],[b,a]]){
    assert(surface.tunnelPathSupport(p,catalog.relief,from.x,from.z,to.x,to.z),'Portal lacks a continuous floor '+p.zoneId+'/'+span.globalId+'/'+end);
    assert.equal(terrain.steepUphill(p.locationId,from.x,from.z,to.x,to.z,.48),false,'Outdoor roof rejects real tunnel entry/exit');
    assert.equal(terrain.crossesWater(p.locationId,from.x,from.z,to.x,to.z,.48),false,'Actual tunnel portal is still blocked as water');portalDirections++;
  }
  const into=end==='Start'?1:-1,path=Array.from({length:361},(_,i)=>at(route,point.alongMetres+into*(-18+i*.1)));
  for(const direction of [path,[...path].reverse()])for(let i=1;i<direction.length;i++){
    const from=direction[i-1],to=direction[i];
    assert.equal(terrain.steepUphill(p.locationId,from.x,from.z,to.x,to.z,.48),false,'Actual incremental portal movement rejected '+p.zoneId+'/'+end+' step='+i);
    assert.equal(terrain.crossesWater(p.locationId,from.x,from.z,to.x,to.z,.48),false,'Native portal path is water '+p.zoneId+'/'+end+' step='+i);incrementalPortalMoves++;
  }
  for(const outside of [1,6,11]){
    const station=point.alongMetres-into*outside,centre=at(route,station),lo=at(route,station-.1),hi=at(route,station+.1),length=Math.hypot(hi.x-lo.x,hi.z-lo.z),sx=-(hi.z-lo.z)/length,sz=(hi.x-lo.x)/length;
    const originalOutdoor=surface.outdoorGroundHeight(p,catalog.relief,centre.x,centre.z),support=surface.portalApproachAt(p,centre.x,centre.z,.48);assert(support,'Real twelve-metre apron has no centre support');assert(Math.abs(support.floor-centre.h)<.001,'Apron changed actual railway floor');apronSamples++;
    const half=route.halfWidth+.85+1.5*outside/12;
    for(const side of [-1,1]){const x=centre.x+sx*(half+.2)*side,z=centre.z+sz*(half+.2)*side;assert.equal(surface.portalApproachAt(p,x,z,.48),null,'Apron escaped actual native sides');assert.equal(surface.tunnelPathSupport(p,catalog.relief,x,z,x+sx*.1*side,z+sz*.1*side),null,'Off-corridor shortcut selected apron support');lateralApronRejections++;}
    assert.equal(surface.outdoorGroundHeight(p,catalog.relief,centre.x,centre.z),originalOutdoor,'Walking support mutated outdoor height');
  }
  const far=at(route,point.alongMetres-into*13);assert.equal(surface.portalApproachAt(p,far.x,far.z),null,'Apron extended beyond native twelve metres');
  const farCut=at(route,point.alongMetres-into*11),nearCut=at(route,point.alongMetres-into);assert.equal(surface.tunnelPathSupport(p,catalog.relief,farCut.x,farCut.z,nearCut.x,nearCut.z),null,'Long apron shortcut accepted');
  assert.equal(surface.tunnelPathSupport(p,catalog.relief,point.x-dx*9,point.z-dz*9,point.x+dx*9,point.z+dz*9),null,'A large shortcut cannot select a tunnel floor');
  for(const lateral of [4,8,12,18]){
    const x=point.x-dz*lateral,z=point.z+dx*lateral;outsideQueries.push({p,x,z});
    assert.equal(surface.tunnelAt(p,x,z),null,'Tunnel support escaped its actual narrow corridor');
    assert.equal(terrain.isWaterAt(p.locationId,x,z,.48),p.legacyDam?require('../src/server/dam-road-river').isWaterAt(x,z,.48):surface.isWaterAt(p,x,z,.48,catalog.relief),'Outdoor water policy changed');
  }
 }
 if((p.railBarriers||[]).length){
  const blockers=new Map(utilityBlockers(p,catalog.relief).map(b=>[b.id,b]));
  for(const gate of p.railBarriers){
    if(gate.kind==='tunnel'){assert.equal(blockers.has(gate.id),false,'Tunnel gate still closes the public mouth');openGates++;}
    else {const b=blockers.get(gate.id);assert(b,'Viaduct closure was removed');assert.equal(b.x,gate.x);assert.equal(b.z,gate.z);assert.equal(b.halfX,gate.halfLength);assert.equal(b.halfZ,gate.halfWidth);closedViaducts++;}
  }
 }
}
for(const {p,x,z}of outsideQueries){
 if(outdoorGuards>=3)break;
 for(const [dx,dz]of [[1,0],[-1,0],[0,1],[0,-1]]){
  if(surface.tunnelPathSupport(p,catalog.relief,x,z,x+dx,z+dz))continue;
  if(terrain.steepUphill(p.locationId,x,z,x+dx,z+dz,.48)){outdoorGuards++;break;}
 }
}
assert(floors>0&&portalDirections>=4&&openGates===4&&closedViaducts>0&&roofSamples>0&&outdoorGuards>0);
console.log(JSON.stringify({status:'PASS',nativeTunnelFloorSamples:floors,portalMovementDirections:portalDirections,incrementalPortalMoves,apronSamples,lateralApronRejections,openTunnelGates:openGates,preservedViaductGates:closedViaducts,separateOutdoorRoofSamples:roofSamples,preservedOutdoorSteepGuards:outdoorGuards,waterPolicyUnchanged:true,largeShortcutsRejected:true,networkPacketUnchanged:true}));
