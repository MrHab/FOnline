'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {find,height}=require('../src/server/room-surface');
const {createLocationCollision,circleBlockerPenalty}=require('../src/server/location-collision');
const root=path.resolve(__dirname,'..'),catalog=require('../data/kromka/room-surfaces.json');
// Same 256-grid triangle topology, .5 m search lattice, .48 m lower capsule
// sphere and .08 m floor clearance as the saved-scene appearance probe. This
// is a necessary geometry preflight; native complete-capsule and CC movement
// remain mandatory. A legal height step alone misses a closed steep slope.
function denGroundApproach(profile,definition) {
 const radius=.48,lift=.08,n=profile.terrainSegments,cellX=profile.width/n,cellZ=profile.depth/n;
 const sub=(a,b)=>a.map((x,i)=>x-b[i]),dot=(a,b)=>a.reduce((s,x,i)=>s+x*b[i],0),add=(a,b,k)=>a.map((x,i)=>x+b[i]*k);
 function distanceSquared(p,a,b,c) {
  const ab=sub(b,a),ac=sub(c,a),ap=sub(p,a),d1=dot(ab,ap),d2=dot(ac,ap);
  if(d1<=0&&d2<=0)return dot(ap,ap);
  const bp=sub(p,b),d3=dot(ab,bp),d4=dot(ac,bp);if(d3>=0&&d4<=d3)return dot(bp,bp);
  const vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0){const q=sub(p,add(a,ab,d1/(d1-d3)));return dot(q,q);}
  const cp=sub(p,c),d5=dot(ab,cp),d6=dot(ac,cp);if(d6>=0&&d5<=d6)return dot(cp,cp);
  const vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0){const q=sub(p,add(a,ac,d2/(d2-d6)));return dot(q,q);}
  const va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0){const q=sub(p,add(b,sub(c,b),(d4-d3)/((d4-d3)+(d5-d6))));return dot(q,q);}
  const den=1/(va+vb+vc),q=sub(p,add(add(a,ab,vb*den),ac,vc*den));return dot(q,q);
 }
 const vertices=[];
 for(let j=0;j<=n;j++)for(let i=0;i<=n;i++){
  const x=(i/n-.5)*profile.width,z=(j/n-.5)*profile.depth;vertices.push([x,height(profile,x,z)-.05,z]);
 }
 const vertex=(i,j)=>vertices[j*(n+1)+i];
 function ground(x,z) {
  const gx=(x/profile.width+.5)*n,gz=(z/profile.depth+.5)*n,ix=Math.min(n-1,Math.floor(gx)),iz=Math.min(n-1,Math.floor(gz)),u=gx-ix,v=gz-iz;
  const a=vertex(ix,iz)[1],b=vertex(ix+1,iz)[1],c=vertex(ix,iz+1)[1],d=vertex(ix+1,iz+1)[1];
  return u+v<=1?a+(b-a)*u+(c-a)*v:d+(c-d)*(1-u)+(b-d)*(1-v);
 }
 function sphereMargin(x,z,h) {
  const p=[x,h+radius+lift,z];let nearest=Infinity;
  for(let j=Math.max(0,Math.floor((z-radius)/cellZ+n/2)-1);j<=Math.min(n-1,Math.floor((z+radius)/cellZ+n/2)+1);j++)
   for(let i=Math.max(0,Math.floor((x-radius)/cellX+n/2)-1);i<=Math.min(n-1,Math.floor((x+radius)/cellX+n/2)+1);i++){
    const a=vertex(i,j),b=vertex(i+1,j),c=vertex(i,j+1),d=vertex(i+1,j+1);
    nearest=Math.min(nearest,distanceSquared(p,a,c,b),distanceSquared(p,b,c,d));
   }
  return Math.sqrt(nearest)-radius;
 }
 const halfX=profile.width/2-1,halfZ=profile.depth/2-1,nx=Math.round(halfX*4)+1,nz=Math.round(halfZ*4)+1,count=nx*nz;
 const at=i=>[-halfX+i%nx*.5,-halfZ+Math.floor(i/nx)*.5],collision=createLocationCollision({tile:2});
 const blockers=definition.objects.flatMap(o=>collision.locationObjectBlockers(o)),open=new Uint8Array(count),heights=new Float64Array(count);
 let start=-1,startDistance=Infinity;
 for(let i=0;i<count;i++){
  const [x,z]=at(i);heights[i]=ground(x,z);
  open[i]=sphereMargin(x,z,heights[i])>.00001&&blockers.every(b=>circleBlockerPenalty(x,z,radius,b)<=1e-7)?1:0;
  const distance=Math.hypot(x-definition.spawn.x,z-definition.spawn.z);
  if(open[i]&&distance<startDistance){startDistance=distance;start=i;}
 }
 assert(startDistance<=.8,profile.locationId+' spawn is not reachable');
 const parent=new Int32Array(count);parent.fill(-1);parent[start]=start;const queue=[start];
 for(let head=0;head<queue.length;head++){
  const i=queue[head],x=i%nx,z=Math.floor(i/nx);
  for(let dz=-1;dz<=1;dz++)for(let dx=-1;dx<=1;dx++){
   const xx=x+dx,zz=z+dz,next=zz*nx+xx;
   if(!dx&&!dz||xx<0||zz<0||xx>=nx||zz>=nz||!open[next]||parent[next]>=0)continue;
   if(dx&&dz&&(!open[z*nx+xx]||!open[zz*nx+x]))continue;
   if(Math.abs(heights[next]-heights[i])>.35*Math.hypot(dx,dz))continue;
   parent[next]=i;queue.push(next);
  }
 }
 const nests=profile.features.filter(f=>String(f.id||'').startsWith('raid_nest_')).map(feature=>{
  let end=-1,gap=Infinity;
  for(const i of queue){const [x,z]=at(i),distance=Math.hypot(x-feature.x,z-feature.z);if(distance<gap){gap=distance;end=i;}}
  const route=[];for(let i=end;;i=parent[i]){route.push(i);if(i===start)break;}route.reverse();
  let minSphereMargin=Infinity,maxStep=0;
  for(let j=1;j<route.length;j++){
   const a=at(route[j-1]),b=at(route[j]);
   maxStep=Math.max(maxStep,Math.abs(heights[route[j]]-heights[route[j-1]])/(Math.hypot(b[0]-a[0],b[1]-a[1])/.5));
   for(let k=0;k<=10;k++){const t=k/10,x=a[0]+(b[0]-a[0])*t,z=a[1]+(b[1]-a[1])*t;minSphereMargin=Math.min(minSphereMargin,sphereMargin(x,z,ground(x,z)));}
  }
  return {id:feature.id,gap,minSphereMargin,maxStep,pass:gap<=.8&&minSphereMargin>0&&maxStep<=.35};
 });
 return {nests,pass:nests.every(nest=>nest.pass)};
}

if(require.main===module) {
assert.equal(catalog.profiles.length,13);
const railRooms=new Set(['oldDepot','clanDepotBypass','clanOreExchange','coreZone']);
assert.deepEqual(catalog,JSON.parse(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/RoomSurfaces.json'))),'server and client use the same authored geography');
let samples=0,foundations=0,routes=0,denApproaches=0;
for(const p of catalog.profiles) {
 const d=require('../data/locations/'+p.locationId+'.json');
 assert.equal(find(p.locationId),p);assert.equal(p.width,d.map.width);assert.equal(p.depth,d.map.depth);
 let low=Infinity,high=-Infinity;
 for(let z=-p.depth/2;z<=p.depth/2;z+=.5)for(let x=-p.width/2;x<=p.width/2;x+=.5) {
   const h=height(p,x,z);assert(Number.isFinite(h));low=Math.min(low,h);high=Math.max(high,h);samples++;
 }
 if(railRooms.has(p.locationId)){
   assert.equal(p.fixedAuthoredPoses,true,'Rail and car authored elevations must remain fixed');
   assert.equal(p.features.length,0,'A rail bed cuts the floor without generating unrelated hills');
   assert(low<-.43&&low>=-.470001&&high<=.000001,p.locationId+' exposes the native rail bed');
   assert.equal(p.terrainSegments,p.locationId==='coreZone'?512:128);
   assert(p.foundations.some(f=>f.height===-.47),'A native ballast trench is required');
 }else assert(high-low>=1,p.locationId+' retains meaningful relief');
 for(const f of p.foundations) {
   assert(f.halfX>0&&f.halfZ>0&&f.blend>0);assert(Math.abs(height(p,f.x,f.z)-f.height)<.001,p.locationId+'/'+f.id+' foundation centre contacts the ground');
   foundations++;
 }
 for(const route of p.routes) {
   assert(route.points.length>1);for(const a of route.points)assert(Math.abs(a.x)<=p.width/2&&Math.abs(a.z)<=p.depth/2);
   routes++;
 }
 if(p.surfaceStyle==='nest') {
   const doorway=p.foundations.find(f=>f.id.includes('cable_portal_18'));
   assert(height(p,doorway.x,doorway.z+3.6)>height(p,doorway.x,doorway.z)+3,'Ant tunnel continues into an actual earth bank');
 }
 for(const feature of p.features.filter(f=>String(f.id||'').startsWith('raid_nest_'))){
   const natural={...p,features:p.features.filter(f=>f!==feature)};
   const drop=height(natural,feature.x,feature.z)-height(p,feature.x,feature.z);
   assert(drop>=1 && drop<=2.5,p.locationId+'/'+feature.id+' den has a readable physical depression');
   const outside={x:feature.x+feature.halfX*1.05,z:feature.z};
   assert(Math.abs(height(natural,outside.x,outside.z)-height(p,outside.x,outside.z))<.00001,
     p.locationId+'/'+feature.id+' den returns to the surrounding terrain at its lip');
 }
 if(p.features.some(f=>String(f.id||'').startsWith('raid_nest_'))){
  const proof=denGroundApproach(p,d);
  assert(proof.pass,p.locationId+' den capsule/ground approach failed: '+JSON.stringify(proof.nests));
  denApproaches+=proof.nests.length;
 }
}
assert.equal(catalog.profiles.filter(p=>!railRooms.has(p.locationId)).length,9);
console.log(JSON.stringify({status:'PASS',naturalRooms:9,railRooms:4,samples,foundations,routes,denApproaches}));
}
module.exports={denGroundApproach};
