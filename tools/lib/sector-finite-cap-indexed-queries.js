'use strict';
// Complete finite native sole / indexed-soil intersection vertices. On each
// intersection both surfaces are affine, so these extrema cover its interior.
// The caller supplies true semantic sole triangles; this does not classify an
// arbitrary mesh or substitute an AABB for the actual imported geometry.
const assert=require('node:assert/strict');
const cross=(a,b,c)=>(b.x-a.x)*(c.z-a.z)-(b.z-a.z)*(c.x-a.x);
function clip(subject,triangle){let polygon=subject.map(v=>({x:v.x,z:v.z})),sign=Math.sign(cross(...triangle));if(!sign)return[];for(let i=0;i<3&&polygon.length;i++){const a=triangle[i],b=triangle[(i+1)%3],next=[];for(let j=0;j<polygon.length;j++){const p=polygon[j],q=polygon[(j+1)%polygon.length],dp=sign*cross(a,b,p),dq=sign*cross(a,b,q),ip=dp>=0,iq=dq>=0;if(ip)next.push(p);if(ip!==iq){const t=dp/(dp-dq);next.push({x:p.x+(q.x-p.x)*t,z:p.z+(q.z-p.z)*t});}}polygon=next;}return polygon;}
function finiteCapIndexedQueries({profile:p,rootXZ,triangles,indexed}){
 assert(p&&rootXZ&&Array.isArray(triangles)&&triangles.length&&indexed?.vertexXY);const n=p.terrainSegments===256?256:128,queries=[],map=new Map(),pieces=[];
 for(const cap of triangles){assert(cap.vertices?.length===3&&cap.vertices.every(v=>['x','y','z'].every(k=>Number.isFinite(v[k]))));const sole=cap.vertices.map(v=>({x:rootXZ.x+v.x,z:rootXZ.z+v.z,y:v.y})),den=cross(...sole);assert(Math.abs(den)>1e-14,'Vertical/degenerate native sole');const xs=sole.map(v=>v.x),zs=sole.map(v=>v.z),minX=Math.min(...xs),maxX=Math.max(...xs),minZ=Math.min(...zs),maxZ=Math.max(...zs);assert(minX>=-p.width/2&&maxX<=p.width/2&&minZ>=-p.depth/2&&maxZ<=p.depth/2,'Native sole requires explicit neighboring owner composition');const x0=Math.max(0,Math.floor((minX/p.width+.5)*n)-2),x1=Math.min(n-1,Math.floor((maxX/p.width+.5)*n)+2),z0=Math.max(0,Math.floor((minZ/p.depth+.5)*n)-2),z1=Math.min(n-1,Math.floor((maxZ/p.depth+.5)*n)+2);let intersections=0;
  for(let iz=z0;iz<=z1;iz++)for(let ix=x0;ix<=x1;ix++){const a=indexed.vertexXY(p,ix,iz),b=indexed.vertexXY(p,ix+1,iz),c=indexed.vertexXY(p,ix,iz+1),d=indexed.vertexXY(p,ix+1,iz+1);for(const soil of[[a,c,b],[b,c,d]]){const polygon=clip(sole,soil);if(polygon.length<3)continue;let area=0;for(let j=1;j<polygon.length-1;j++)area+=Math.abs(cross(polygon[0],polygon[j],polygon[j+1]));if(area<=1e-16)continue;intersections++;const indices=[];for(const q of polygon){const u=cross(q,sole[1],sole[2])/den,v=cross(sole[0],q,sole[2])/den,w=1-u-v,capOffsetY=u*sole[0].y+v*sole[1].y+w*sole[2].y,key=q.x+'/'+q.z+'/'+capOffsetY;let id=map.get(key);if(id===undefined){id=queries.length;map.set(key,id);queries.push({x:q.x,z:q.z,capOffsetY,capTriangleOrdinal:cap.triangleOrdinal});}indices.push(id);}pieces.push({capTriangleOrdinal:cap.triangleOrdinal,soilCell:{x:ix,z:iz,segments:n},soilTriangle:soil,extrema:indices});}}
  assert(intersections,'Finite native sole has no actual indexed soil intersection');
 }
 return{queries,pieces,scope:'Actual finite native sole triangles clipped against regular Float32 indexed-soil topology. Caller must evaluate raw soil heights and actual whole-assembly rootY in one frame; all extrema mandatory. No contact/native/placement acceptance.',nativeAccepted:false};
}
module.exports={finiteCapIndexedQueries};
