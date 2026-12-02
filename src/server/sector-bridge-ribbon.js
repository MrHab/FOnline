'use strict';
// The top triangles of the rendered Ribbon, in the route's local frame.
// Both ordinary Ribbon and typed dry pavement use explicit stored Float32
// operations so Mono and WebGL construct the same top vertices.
const F=Math.fround,add=(a,b)=>F(F(a)+F(b)),sub=(a,b)=>F(F(a)-F(b)),mul=(a,b)=>F(F(a)*F(b)),div=(a,b)=>F(F(a)/F(b));
const caches=new WeakMap(),size=16;
const pinned=new WeakSet();
function pinBridgeRibbon(route){
 if(!route||!Array.isArray(route.points))return;
 for(const point of route.points)Object.freeze(point);
 Object.freeze(route.points);Object.freeze(route);pinned.add(route);
}
function length(x,z,stored){return F(Math.sqrt(stored?add(mul(x,x),mul(z,z)):F(x*x+z*z)));}
function lerp(a,b,t){return add(a,mul(sub(b,a),t));}
function valid(p){return p&&Number.isFinite(p.x)&&Number.isFinite(p.z)&&Number.isFinite(p.h)&&[p.x,p.z,p.h].every(v=>Number.isFinite(F(v)));}
function build(route){
 const points=route.points,stored=true,width=F(route.halfWidth);
 if(!Array.isArray(points)||points.length<2||points.length>250000||!Number.isFinite(width)||width<=0||!points.every(valid))return null;
 const centers=[],xy=[];
 for(let j=1;j<points.length;j++){
  const a=points[j-1],b=points[j],ax=F(a.x),az=F(a.z),bx=F(b.x),bz=F(b.z),run=length(sub(bx,ax),sub(bz,az),stored),steps=Math.max(1,Math.ceil(div(run,2)));
  if(!Number.isFinite(run)||centers.length+steps>1000000)return null;
  for(let k=j===1?0:1;k<=steps;k++){const t=div(k,steps);centers.push({x:lerp(ax,bx,t),z:lerp(az,bz,t),sourceIndex:j,t});}
 }
 const vertices=[];
 for(let i=0;i<centers.length;i++){
  const a=centers[Math.max(0,i-1)],b=centers[Math.min(i+1,centers.length-1)],dx=sub(b.x,a.x),dz=sub(b.z,a.z),run=length(dx,dz,stored);
  if(!(run>1e-5))return null;
  const nx=mul(-div(dz,run),width),nz=mul(div(dx,run),width),c=centers[i];
  for(const side of[-1,1])vertices.push({x:add(c.x,mul(nx,side)),z:add(c.z,mul(nz,side)),centerIndex:i});
 }
 const triangles=[],cells=new Map();let radiusSafe=true;
 for(let i=0;i<centers.length-1;i++)for(const ids of[[i*2,i*2+1,i*2+2],[i*2+1,i*2+3,i*2+2]]){
  const v=ids.map(id=>vertices[id]),[a,b,c]=v,den=(b.z-c.z)*(a.x-c.x)+(c.x-b.x)*(a.z-c.z);
  if(!Number.isFinite(den)||den>=-1e-14)radiusSafe=false;
  if(!Number.isFinite(den)||Math.abs(den)<=1e-14)continue;
  const entry={ids,den,id:triangles.length,minX:Math.min(...v.map(p=>p.x)),maxX:Math.max(...v.map(p=>p.x)),minZ:Math.min(...v.map(p=>p.z)),maxZ:Math.max(...v.map(p=>p.z))};
  if((Math.floor(entry.maxX/size)-Math.floor(entry.minX/size)+1)*(Math.floor(entry.maxZ/size)-Math.floor(entry.minZ/size)+1)>1000000)return null;
  triangles.push(entry);
  for(let ix=Math.floor(entry.minX/size);ix<=Math.floor(entry.maxX/size);ix++)for(let iz=Math.floor(entry.minZ/size);iz<=Math.floor(entry.maxZ/size);iz++){const key=ix+','+iz;if(!cells.has(key))cells.set(key,[]);cells.get(key).push(entry);}
 }
 // Only actual exterior strip edges. Internal diagonals and cross sections
 // never limit a circle. Self-overlapping strips may conservatively reject a
 // circle at an overlapped exterior edge, never accept uncovered space.
 const edges=[];for(let i=0;i<centers.length-1;i++)edges.push([i*2,(i+1)*2],[i*2+1,(i+1)*2+1]);edges.push([0,1],[vertices.length-2,vertices.length-1]);
 for(const p of points)xy.push(p.x,p.z);
 return{points,stored,width,xy,centers,vertices,triangles,cells,edges,radiusSafe};
}
function geometry(route){
 let entry=caches.get(route),points=route.points;
 if(entry&&pinned.has(route))return entry;
 if(!Array.isArray(points))return null;
 let same=entry&&entry.points===points&&entry.xy.length===points.length*2&&entry.width===F(route.halfWidth)&&entry.stored===true;
 if(same)for(let i=0;i<points.length;i++)if(!valid(points[i])||entry.xy[i*2]!==points[i].x||entry.xy[i*2+1]!==points[i].z){same=false;break;}
 if(!same){entry=build(route);if(entry)caches.set(route,entry);else caches.delete(route);}
 return entry;
}
function distanceSquared(x,z,a,b){const dx=b.x-a.x,dz=b.z-a.z,den=dx*dx+dz*dz,t=den?Math.max(0,Math.min(1,((x-a.x)*dx+(z-a.z)*dz)/den)):0;return(x-a.x-dx*t)**2+(z-a.z-dz*t)**2;}
function sampleBridgeRibbon(route,x,z,radius=0){
 if(!Number.isFinite(x)||!Number.isFinite(z)||!Number.isFinite(radius)||radius<0)return null;
 const g=geometry(route);if(!g||radius>0&&!g.radiusSafe)return null;
 const rows=g.cells.get(Math.floor(x/size)+','+Math.floor(z/size))||[];
 for(const row of rows){
  if(x<row.minX||x>row.maxX||z<row.minZ||z>row.maxZ)continue;
  const [a,b,c]=row.ids.map(id=>g.vertices[id]),u=((b.z-c.z)*(x-c.x)+(c.x-b.x)*(z-c.z))/row.den,v=((c.z-a.z)*(x-c.x)+(a.x-c.x)*(z-c.z))/row.den,w=1-u-v;
  // Numerical tolerance is relative to arithmetic roundoff, not a world-space
  // widening of the deck. Bounding-box rejection above stays exact.
  const eps=32*Number.EPSILON*(1+Math.abs(u)+Math.abs(v));
  if(u < -eps||v < -eps||w < -eps)continue;
  if(radius>0&&g.edges.some(([ia,ib])=>distanceSquared(x,z,g.vertices[ia],g.vertices[ib])<radius*radius))return null;
  const barycentric=[u,v,w],sourceWeights=new Map();let height=0;
  for(let i=0;i<3;i++){
   const center=g.centers[g.vertices[row.ids[i]].centerIndex],a=route.points[center.sourceIndex-1],b=route.points[center.sourceIndex],weight=barycentric[i];
   height+=weight*lerp(F(a.h),F(b.h),center.t);
   for(const[index,t]of[[center.sourceIndex-1,1-center.t],[center.sourceIndex,center.t]])sourceWeights.set(index,(sourceWeights.get(index)||0)+weight*t);
  }
  return{height,triangleIndex:row.id,barycentric,sourceWeights:[...sourceWeights].map(([index,weight])=>({index,weight}))};
 }
 return null;
}
module.exports={sampleBridgeRibbon,bridgeRibbonGeometry:geometry,pinBridgeRibbon};
