'use strict';
const fs=require('node:fs');
const {sampler}=require('./lib/saved-road-ground');
const {points:routePoints,project}=require('./lib/road-network-topology');
const {createLocationCollision,circleBlockerPenalty}=require('../src/server/location-collision');
const folder='D:/FOnline-work-runtime/road-network-oct25';
const packets=fs.readFileSync(folder+'/connection-ground.jsonl','utf8').trim().split('\n').map(JSON.parse),geometry=new Map(packets.map(p=>[p.zoneId,sampler(p)]));
const collision=createLocationCollision({tile:2});
function check(zoneId,points,halfWidth){
 const ground=geometry.get(zoneId),def=require('../data/zones/authored/'+zoneId+'.json'),blockers=def.objects.filter(o=>!o.entity).flatMap(collision.locationObjectBlockers),hits=new Set();
 let previous=null,previousPoint=null,maxGrade=0,maxCrossfall=0,missing=0,samples=0;
 for(let i=1;i<points.length;i++){
  const a=points[i-1],b=points[i],run=Math.hypot(b.x-a.x,b.z-a.z),n=Math.ceil(run/.25),normal={x:-(b.z-a.z)/run,z:(b.x-a.x)/run};
  for(let j=i===1?0:1;j<=n;j++){
   const p={x:a.x+(b.x-a.x)*j/n,z:a.z+(b.z-a.z)*j/n},h=ground.height(p.x,p.z);samples++;
   for(const blocker of blockers)if(circleBlockerPenalty(p.x,p.z,halfWidth+.1,blocker)>.00001)hits.add(blocker.objectId);
   if(h===null){missing++;continue;}
   const left=ground.height(p.x+normal.x*halfWidth,p.z+normal.z*halfWidth),right=ground.height(p.x-normal.x*halfWidth,p.z-normal.z*halfWidth);
   if(left===null||right===null)missing++;else maxCrossfall=Math.max(maxCrossfall,Math.abs(left-right)/(2*halfWidth));
   if(previous!==null)maxGrade=Math.max(maxGrade,Math.abs(h-previous)/Math.hypot(p.x-previousPoint.x,p.z-previousPoint.z));
   previous=h;previousPoint=p;
  }
 }
 return {zoneId,points,halfWidth,samples,missing,maxGrade,maxCrossfall,blockers:[...hits]};
}
function atX(route,x){const points=routePoints(route);for(let i=1;i<points.length;i++){const a=points[i-1],b=points[i];if(Math.abs(b.x-a.x)<1e-9||x<Math.min(a.x,b.x)||x>Math.max(a.x,b.x))continue;return{x,z:a.z+(b.z-a.z)*(x-a.x)/(b.x-a.x)};}throw Error('No route at X');}
function candidateRows(){const rows=[];
const zones=JSON.parse(fs.readFileSync(folder+'/isolated-zones.json')),zero=zones.find(p=>p.zoneId==='z_15_02');
for(const x of [-155,-153,-150,-145,-140,-137,-135,-130]){
 const a=atX(zero.roads.find(r=>r.id==='zero_admin_access_1'),x),b=atX(zero.roads.find(r=>r.id==='gate_west'),x);
 rows.push(check('z_15_02',[a,b],2.5));
}
rows.push(check('z_04_12',[{x:16,z:-69},{x:-.0451542939,z:-61.2594285425}],1.2));
return rows;}
if(require.main===module){const rows=candidateRows();fs.writeFileSync(folder+'/connection-candidates.json',JSON.stringify(rows,null,2));console.log(JSON.stringify(rows,null,2));}
function fleetSweep(zoneId,points){
 const def=require('../data/zones/authored/'+zoneId+'.json'),blockers=def.objects.filter(o=>!o.entity).flatMap(collision.locationObjectBlockers),fleet=require('../data/kromka/vehicles.json').vehicles,hits=[];
 function overlap(a,b){const axes=[a.xAxis,a.zAxis,b.xAxis,b.zAxis],dx=b.x-a.x,dz=b.z-a.z;return axes.every(v=>Math.abs(dx*v.x+dz*v.z)<a.halfX*Math.abs(v.x*a.xAxis.x+v.z*a.xAxis.z)+a.halfZ*Math.abs(v.x*a.zAxis.x+v.z*a.zAxis.z)+b.halfX*Math.abs(v.x*b.xAxis.x+v.z*b.xAxis.z)+b.halfZ*Math.abs(v.x*b.zAxis.x+v.z*b.zAxis.z));}
 for(const vehicle of fleet)for(let i=1;i<points.length;i++){
  const a=points[i-1],b=points[i],length=Math.hypot(b.x-a.x,b.z-a.z),forward={x:(b.x-a.x)/length,z:(b.z-a.z)/length},side={x:forward.z,z:-forward.x},n=Math.ceil(length/.25),h=vehicle.hull;
  for(let j=0;j<=n;j++){
   const body={x:a.x+(b.x-a.x)*j/n+side.x*(h.offsetX||0)+forward.x*(h.offsetZ||0),z:a.z+(b.z-a.z)*j/n+side.z*(h.offsetX||0)+forward.z*(h.offsetZ||0),halfX:h.width/2+.075,halfZ:h.length/2+.075,xAxis:side,zAxis:forward};
   for(const blocker of blockers){const angle=blocker.rotationY||0,box={...blocker,xAxis:{x:Math.cos(angle),z:Math.sin(angle)},zAxis:{x:-Math.sin(angle),z:Math.cos(angle)}};
    if(blocker.round?circleBlockerPenalty(body.x,body.z,Math.hypot(body.halfX,body.halfZ),blocker)>0:overlap(body,box))hits.push({vehicle:vehicle.itemId,object:blocker.objectId,station:j/n*length});
   }
  }
 }
 return {passed:hits.length===0,fleet:fleet.map(v=>v.itemId),hits:hits.slice(0,12)};
}
module.exports={check,candidateRows,atX,fleetSweep};
